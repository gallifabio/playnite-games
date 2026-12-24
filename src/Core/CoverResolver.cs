using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace LibraryHtmlExporter.Core
{
    [DataContract]
    public class CoverCacheItem
    {
        [DataMember] public string CoverKey { get; set; }
        /// <summary>Null means "searched and not found".</summary>
        [DataMember] public string Url { get; set; }
        [DataMember] public DateTime CheckedUtc { get; set; }
    }

    /// <summary>Finds a public URL for each cover, remembering results between exports.</summary>
    public class CoverResolver
    {
        private const int MaxConsecutiveFailures = 5;
        private static readonly TimeSpan NotFoundLifetime = TimeSpan.FromDays(14);
        private static readonly Regex igdbSize = new Regex(@"(images\.igdb\.com/igdb/image/upload/)t_[^/]+/", RegexOptions.IgnoreCase);

        private readonly string cachePath;
        private readonly Func<GameEntry, IEnumerable<string>> providerLookup;
        private readonly bool recheck;
        private readonly Func<string, CancellationToken, Task<bool>> isImage;
        private readonly Action<string> warn;
        private readonly Dictionary<string, CoverCacheItem> cache;
        private readonly object cacheLock = new object();
        private readonly SemaphoreSlim providerLock = new SemaphoreSlim(1);
        private int consecutiveFailures;

        public CoverResolver(
            string cachePath,
            Func<GameEntry, IEnumerable<string>> providerLookup,
            bool recheck = false,
            Func<string, CancellationToken, Task<bool>> isImage = null,
            Action<string> warn = null)
        {
            this.cachePath = cachePath;
            this.providerLookup = providerLookup;
            this.recheck = recheck;
            this.isImage = isImage ?? IsImageAsync;
            this.warn = warn;
            cache = LoadCache(cachePath);
        }

        private bool Offline => Volatile.Read(ref consecutiveFailures) >= MaxConsecutiveFailures;

        /// <summary>Sets Cover on every group for which a URL is found.</summary>
        public async Task ResolveAsync(IList<GameGroup> groups, Action<int> progress, CancellationToken token)
        {
            var done = 0;
            using (var gate = new SemaphoreSlim(4))
            {
                try
                {
                    await Task.WhenAll(groups.Select(async group =>
                    {
                        await gate.WaitAsync(token).ConfigureAwait(false);
                        try
                        {
                            group.Cover = await ResolveGroupAsync(group, token).ConfigureAwait(false);
                            var count = Interlocked.Increment(ref done);
                            progress?.Invoke(count);
                            if (count % 100 == 0)
                            {
                                SaveCache();
                            }
                        }
                        finally
                        {
                            gate.Release();
                        }
                    })).ConfigureAwait(false);
                }
                finally
                {
                    // A cancelled first export must not lose the lookups already made.
                    SaveCache();
                }
            }
        }

        private async Task<string> ResolveGroupAsync(GameGroup group, CancellationToken token)
        {
            foreach (var entry in group.Entries)
            {
                token.ThrowIfCancellationRequested();
                var url = await ResolveEntryAsync(entry, token).ConfigureAwait(false);
                if (url != null)
                {
                    return url;
                }

                if (IsHttp(entry.CoverUrl))
                {
                    warn?.Invoke($"HTTP cover ignored, no working HTTPS version found: {entry.Name}, {entry.CoverUrl}");
                }
            }

            return null;
        }

        private async Task<string> ResolveEntryAsync(GameEntry entry, CancellationToken token)
        {
            if (IsHttp(entry.CoverUrl) && entry.CoverUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                return entry.CoverUrl;
            }

            var key = entry.Id.ToString();
            CoverCacheItem cached;
            lock (cacheLock)
            {
                cache.TryGetValue(key, out cached);
            }

            var known = cached != null && cached.CoverKey == entry.CoverKey ? cached : null;
            if (known != null && (!recheck || Offline))
            {
                if (known.Url != null)
                {
                    return known.Url;
                }

                if (DateTime.UtcNow - known.CheckedUtc < NotFoundLifetime)
                {
                    return null;
                }
            }

            if (Offline)
            {
                return null;
            }

            var failed = false;
            string url = null;
            try
            {
                // A link that still works is kept: only broken ones need a new search.
                url = known?.Url != null && await isImage(known.Url, token).ConfigureAwait(false)
                    ? known.Url
                    : await LookupAsync(entry, token).ConfigureAwait(false);
                Interlocked.Exchange(ref consecutiveFailures, 0);
            }
            catch (Exception e) when (!token.IsCancellationRequested && (e is HttpRequestException || e is OperationCanceledException))
            {
                // No answer does not prove that the link is broken.
                failed = true;
                url = known?.Url;
                // A server without HTTPS gives an error too: it does not mean that we are offline.
                if (!IsHttp(entry.CoverUrl))
                {
                    Interlocked.Increment(ref consecutiveFailures);
                }
            }

            if (!failed)
            {
                lock (cacheLock)
                {
                    cache[key] = new CoverCacheItem { CoverKey = entry.CoverKey, Url = url, CheckedUtc = DateTime.UtcNow };
                }
            }

            return url;
        }

        private async Task<string> LookupAsync(GameEntry entry, CancellationToken token)
        {
            // The user chose this cover: use its HTTPS version or none, not another image.
            if (IsHttp(entry.CoverUrl))
            {
                var secure = Optimize(entry.CoverUrl);
                return await isImage(secure, token).ConfigureAwait(false) ? secure : null;
            }

            if (!string.IsNullOrEmpty(entry.SteamAppId))
            {
                var steam = $"https://cdn.cloudflare.steamstatic.com/steam/apps/{entry.SteamAppId}/library_600x900.jpg";
                if (await isImage(steam, token).ConfigureAwait(false))
                {
                    return steam;
                }
            }

            // Metadata extensions are not guaranteed to be thread safe: one query at a time.
            await providerLock.WaitAsync(token).ConfigureAwait(false);
            try
            {
                foreach (var candidate in providerLookup(entry))
                {
                    token.ThrowIfCancellationRequested();
                    if (!IsHttp(candidate))
                    {
                        continue;
                    }

                    var url = Optimize(candidate);
                    if (await isImage(url, token).ConfigureAwait(false))
                    {
                        return url;
                    }
                }
            }
            finally
            {
                providerLock.Release();
            }

            return null;
        }

        public static string Optimize(string url)
        {
            // Pages served over HTTPS (GitHub Pages) cannot rely on plain HTTP images.
            if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            {
                url = "https://" + url.Substring(7);
            }

            return igdbSize.Replace(url, "$1t_cover_big_2x/");
        }

        private static bool IsHttp(string url) =>
            Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

        private static readonly HttpClient http = CreateClient();

        private static HttpClient CreateClient()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
            return client;
        }

        private static async Task<bool> IsImageAsync(string url, CancellationToken token)
        {
            using (var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false))
            {
                if ((int)response.StatusCode >= 500 || (int)response.StatusCode == 429)
                {
                    throw new HttpRequestException($"HTTP {(int)response.StatusCode}: {url}");
                }

                return response.IsSuccessStatusCode &&
                    response.Content.Headers.ContentType?.MediaType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) == true;
            }
        }

        private static DataContractJsonSerializer CacheSerializer() =>
            new DataContractJsonSerializer(typeof(Dictionary<string, CoverCacheItem>), new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true });

        private static Dictionary<string, CoverCacheItem> LoadCache(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    using (var stream = File.OpenRead(path))
                    {
                        return (Dictionary<string, CoverCacheItem>)CacheSerializer().ReadObject(stream) ?? new Dictionary<string, CoverCacheItem>();
                    }
                }
            }
            catch (Exception e) when (e is IOException || e is SerializationException || e is UnauthorizedAccessException)
            {
                // The cache can always be rebuilt.
            }

            return new Dictionary<string, CoverCacheItem>();
        }

        private void SaveCache()
        {
            lock (cacheLock)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(cachePath));
                var temp = cachePath + ".tmp";
                using (var stream = File.Create(temp))
                {
                    CacheSerializer().WriteObject(stream, cache);
                }

                File.Copy(temp, cachePath, true);
                File.Delete(temp);
            }
        }
    }
}
