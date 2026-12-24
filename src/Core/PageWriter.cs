using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Media.Imaging;

namespace LibraryHtmlExporter.Core
{
    /// <summary>Writes index.html and the local thumbnails.</summary>
    public static class PageWriter
    {
        public const string PageName = "index.html";
        public const string CoversFolder = "covers";
        public const string Marker = "Playnite Library HTML Exporter";
        private const int ThumbnailWidth = 300;
        private static readonly Regex thumbnailName = new Regex(@"^[0-9a-f]{32}-[0-9a-f]{8}\.jpg$");
        // The name without a hash was used by version 1.4.0.
        private static readonly Regex detailsName = new Regex(@"library-details(-[0-9a-f]{12})?\.js");
        private static readonly UTF8Encoding utf8 = new UTF8Encoding(false);

        [DataContract]
        private class PageData
        {
            [DataMember(Name = "gfn", Order = 0)] public bool Gfn;
            [DataMember(Name = "games", Order = 1)] public List<PageGame> Games;
        }

        [DataContract]
        private class PageGame
        {
            [DataMember(Name = "n", Order = 0)] public string Name;
            [DataMember(Name = "s", Order = 1)] public List<string> Stores;
            [DataMember(Name = "y", Order = 2, EmitDefaultValue = false)] public int? Year;
            [DataMember(Name = "g", Order = 3, EmitDefaultValue = false)] public bool Gfn;
            [DataMember(Name = "c", Order = 4, EmitDefaultValue = false)] public string Cover;
        }

        [DataContract]
        private class PageDetail
        {
            [DataMember(Name = "l", Order = 0)] public List<string> Links;
            [DataMember(Name = "g", Order = 1)] public List<string> Genres;
            [DataMember(Name = "d", Order = 2, EmitDefaultValue = false)] public string Description;
        }

        /// <summary>Refuses to overwrite a page that this extension did not create.</summary>
        public static void EnsureReplaceable(string folder)
        {
            var page = Path.Combine(folder, PageName);
            if (File.Exists(page) && !File.ReadAllText(page).Contains(Marker))
            {
                throw new ExportException($"{page} esiste già e non è stato creato da questa estensione. Scegli un'altra cartella.");
            }
        }

        /// <summary>Returns false when the page was already up to date.</summary>
        public static bool WritePage(string folder, IList<GameGroup> groups, bool gfnAvailable, DateTime now)
        {
            var data = new PageData
            {
                Gfn = gfnAvailable,
                Games = groups.Select(g => new PageGame
                {
                    Name = g.Name,
                    Stores = g.Stores,
                    Year = g.Year,
                    Gfn = gfnAvailable && g.OnGeforceNow,
                    Cover = g.Cover
                }).ToList()
            };

            // Keyed by title and year, so that a cached page never shows the details of another game.
            var details = new Dictionary<string, PageDetail>();
            foreach (var g in groups)
            {
                details[g.Name + "|" + g.Year] = new PageDetail { Links = g.StoreUrls, Genres = g.Genres, Description = g.Description };
            }

            var json = ToJson(data);
            var script = $"/* {Marker} */\nwindow.libraryDetails = {ToJson(details)};\n";
            // The hash is in the name because the GitHub Pages cache ignores query strings.
            // It is a hash and not a random value so that an unchanged library changes no file.
            // A script, not JSON: pages opened from disk cannot fetch.
            var detailsHash = Hash(script).Substring(0, 12);
            var detailsFile = $"library-details-{detailsHash}.js";
            var detailsPath = Path.Combine(folder, detailsFile);
            var detailsChanged = !File.Exists(detailsPath) || File.ReadAllText(detailsPath) != script;
            if (detailsChanged)
            {
                Write(detailsPath, script);
            }

            var template = LoadTemplate();
            var hash = Hash(template + json + detailsHash);
            var path = Path.Combine(folder, PageName);
            var previous = File.Exists(path) ? File.ReadAllText(path) : string.Empty;
            if (previous.Contains($"content=\"{hash}\""))
            {
                return detailsChanged;
            }

            // JSON goes last: a title containing a placeholder must stay as it is.
            var html = template
                .Replace("{{HASH}}", hash)
                .Replace("{{DETAILS}}", detailsFile)
                .Replace("{{DATE}}", now.ToString("yyyy-MM-dd"))
                .Replace("{{DATA}}", json);
            Write(path, html);

            // Browsers may show the previous page for some minutes: keep the file it needs, drop older ones.
            var previousDetails = detailsName.Match(previous).Value;
            foreach (var old in DetailsFiles(folder).Where(f => Path.GetFileName(f) != detailsFile && Path.GetFileName(f) != previousDetails))
            {
                File.Delete(old);
            }

            return true;
        }

        /// <summary>Details files written by this extension: the current one and the previous one.</summary>
        public static List<string> DetailsFiles(string folder) =>
            Directory.GetFiles(folder, "library-details*.js")
                .Where(f => detailsName.Match(Path.GetFileName(f)).Value == Path.GetFileName(f) && File.ReadAllText(f).Contains(Marker))
                .ToList();

        private static string ToJson(object value)
        {
            using (var stream = new MemoryStream())
            {
                new DataContractJsonSerializer(value.GetType(), new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true })
                    .WriteObject(stream, value);
                // "<" is escaped so that no title can close the script element.
                return Encoding.UTF8.GetString(stream.ToArray()).Replace("<", "\\u003c");
            }
        }

        private static void Write(string path, string text)
        {
            var temp = path + ".tmp";
            File.WriteAllText(temp, text, utf8);
            File.Copy(temp, path, true);
            File.Delete(temp);
        }

        /// <summary>Creates thumbnails for groups without a URL and removes the ones no longer used.</summary>
        public static void WriteThumbnails(string folder, IEnumerable<GameGroup> groups, bool allowed, CancellationToken token, Action<string> warn = null)
        {
            var covers = Path.Combine(folder, CoversFolder);
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var group in allowed ? groups.Where(g => g.Cover == null) : Enumerable.Empty<GameGroup>())
            {
                foreach (var entry in group.Entries.Where(e => e.CoverFile != null && File.Exists(e.CoverFile)))
                {
                    token.ThrowIfCancellationRequested();
                    var name = $"{entry.Id:N}-{Hash(entry.CoverKey ?? string.Empty).Substring(0, 8)}.jpg";
                    var target = Path.Combine(covers, name);
                    if (!File.Exists(target))
                    {
                        var thumbnail = TryCreateThumbnail(entry.CoverFile, out var error);
                        if (thumbnail == null)
                        {
                            warn?.Invoke($"Cover file skipped: {entry.Name}, {entry.CoverFile}: {error}");
                            continue;
                        }

                        // Outside the try: a failure to write the export must reach the user.
                        Directory.CreateDirectory(covers);
                        File.WriteAllBytes(target, thumbnail);
                    }

                    used.Add(name);
                    group.Cover = CoversFolder + "/" + name;
                    break;
                }
            }

            foreach (var file in ThumbnailFiles(folder).Where(f => !used.Contains(Path.GetFileName(f))))
            {
                File.Delete(file);
            }
        }

        /// <summary>Only files named by this class: anything else in the folder belongs to the user.</summary>
        public static List<string> ThumbnailFiles(string folder)
        {
            var covers = Path.Combine(folder, CoversFolder);
            return Directory.Exists(covers)
                ? Directory.GetFiles(covers, "*.jpg").Where(f => thumbnailName.IsMatch(Path.GetFileName(f))).ToList()
                : new List<string>();
        }

        /// <summary>Returns null and the reason when the image cannot be read.</summary>
        private static byte[] TryCreateThumbnail(string source, out string error)
        {
            error = null;
            try
            {
                var image = new BitmapImage();
                using (var stream = File.OpenRead(source))
                {
                    image.BeginInit();
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                    image.DecodePixelWidth = ThumbnailWidth;
                    image.StreamSource = stream;
                    image.EndInit();
                    image.Freeze();
                }

                var encoder = new JpegBitmapEncoder { QualityLevel = 80 };
                encoder.Frames.Add(BitmapFrame.Create(image));
                using (var memory = new MemoryStream())
                {
                    encoder.Save(memory);
                    return memory.ToArray();
                }
            }
            catch (Exception e) when (e is NotSupportedException || e is FileFormatException || e is ArgumentException ||
                e is OverflowException || e is System.Runtime.InteropServices.COMException ||
                e is IOException || e is UnauthorizedAccessException)
            {
                // Damaged, locked or protected file: the page shows the default cover instead.
                error = e.Message;
                return null;
            }
        }

        private static string LoadTemplate()
        {
            using (var stream = typeof(PageWriter).Assembly.GetManifestResourceStream("template.html"))
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                return reader.ReadToEnd();
            }
        }

        private static string Hash(string text)
        {
            using (var sha = SHA256.Create())
            {
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-", "").ToLowerInvariant();
            }
        }
    }

    /// <summary>An expected failure whose message is shown to the user.</summary>
    public class ExportException : Exception
    {
        public ExportException(string message) : base(message)
        {
        }
    }
}
