using LibraryHtmlExporter.Core;
using Playnite.SDK;
using Playnite.SDK.Models;
using Playnite.SDK.Plugins;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace LibraryHtmlExporter
{
    /// <summary>Everything that reads Playnite's database or talks to other extensions.</summary>
    public class PlayniteLibraryReader
    {
        public static readonly Guid GeforceNowPluginId = Guid.Parse("5f2dfd12-5f13-46fe-bcdd-64eb53ace26a");
        private static readonly Guid steamPluginId = Guid.Parse("cb91dfc9-b977-43bf-8e70-55f46e410fab");
        private static readonly Guid igdbPluginId = Guid.Parse("000001DB-DBD1-46C6-B5D0-B1BA559D10E4");
        // DuplicateHider hides every copy of a game but one, and marks them with this tag.
        private const string duplicateTag = "[DH] Hidden";
        private static readonly Regex steamLink = new Regex(@"store\.steampowered\.com/app/(\d+)", RegexOptions.IgnoreCase);
        private static readonly ILogger logger = LogManager.GetLogger();
        private readonly IPlayniteAPI api;

        public PlayniteLibraryReader(IPlayniteAPI api)
        {
            this.api = api;
        }

        public bool GeforceNowInstalled => api.Addons.Plugins.Any(p => p.Id == GeforceNowPluginId);

        public List<GameEntry> Read(bool includeHidden, bool includeDescriptions)
        {
            var libraries = api.Addons.Plugins.OfType<LibraryPlugin>().GroupBy(p => p.Id).ToDictionary(g => g.Key, g => g.First().Name);
            var duplicateTags = new HashSet<Guid>(api.Database.Tags
                .Where(t => string.Equals(t.Name?.Trim(), duplicateTag, StringComparison.OrdinalIgnoreCase))
                .Select(t => t.Id));
            return api.Database.Games
                .Where(g => (includeHidden || !g.Hidden || g.TagIds?.Any(duplicateTags.Contains) == true) && !string.IsNullOrWhiteSpace(g.Name))
                .Select(g => ToEntry(g, libraries, includeDescriptions))
                .ToList();
        }

        private GameEntry ToEntry(Game game, Dictionary<Guid, string> libraries, bool includeDescription)
        {
            var store = game.Source?.Name;
            if (string.IsNullOrWhiteSpace(store) && !libraries.TryGetValue(game.PluginId, out store))
            {
                store = GameGrouper.NoStore;
            }

            var entry = new GameEntry
            {
                Id = game.Id,
                Name = game.Name,
                Store = store.Trim(),
                Year = game.ReleaseDate?.Year,
                OnGeforceNow = GameGrouper.IsGeforceNow(store) || game.Features?.Any(f => GameGrouper.IsGeforceNow(f.Name)) == true,
                CoverKey = game.CoverImage ?? string.Empty,
                SteamAppId = SteamAppId(game),
                Genres = game.Genres?.Select(g => g.Name).Where(n => !string.IsNullOrWhiteSpace(n))
                    .OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList() ?? new List<string>(),
                Description = includeDescription ? DescriptionText.FromHtml(game.Description) : null,
                Source = game
            };
            entry.StoreUrl = StoreLinks.Find(entry.Store, game.Name, entry.SteamAppId, game.Links?.Select(l => l?.Url));

            if (!string.IsNullOrEmpty(game.CoverImage))
            {
                if (game.CoverImage.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                {
                    entry.CoverUrl = game.CoverImage;
                }
                else
                {
                    entry.CoverFile = api.Database.GetFullFilePath(game.CoverImage);
                }
            }

            return entry;
        }

        private static string SteamAppId(Game game)
        {
            // Larger ids are mods and shortcuts, which have no store images.
            if (game.PluginId == steamPluginId && uint.TryParse(game.GameId, out var id))
            {
                return id.ToString();
            }

            return game.Links?
                .Select(l => steamLink.Match(l?.Url ?? string.Empty))
                .FirstOrDefault(m => m.Success)?.Groups[1].Value;
        }

        /// <summary>Cover URLs offered by the metadata sources installed in Playnite, best first. Lazy: each step may use the network.</summary>
        public IEnumerable<string> FindCoverUrls(GameEntry entry)
        {
            var game = (Game)entry.Source;
            var providers = api.Addons.Plugins.OfType<MetadataPlugin>()
                .Where(p => p.SupportedFields?.Contains(MetadataField.CoverImage) == true)
                .OrderByDescending(p => p.Id == igdbPluginId)
                .ToList();

            foreach (var plugin in providers.Where(p => p.Id == igdbPluginId))
            {
                yield return FromMetadataPlugin(plugin, game);
            }

            var library = api.Addons.Plugins.OfType<LibraryPlugin>().FirstOrDefault(p => p.Id == game.PluginId);
            if (library != null)
            {
                yield return FromLibrary(library, game);
            }

            foreach (var plugin in providers.Where(p => p.Id != igdbPluginId))
            {
                yield return FromMetadataPlugin(plugin, game);
            }
        }

        private static string FromMetadataPlugin(MetadataPlugin plugin, Game game)
        {
            try
            {
                using (var provider = plugin.GetMetadataProvider(new MetadataRequestOptions(game, true)))
                {
                    return provider?.AvailableFields?.Contains(MetadataField.CoverImage) == true
                        ? provider.GetCoverImage(new GetMetadataFieldArgs())?.Path
                        : null;
                }
            }
            catch (Exception e)
            {
                logger.Warn(e, $"Cover lookup failed: {plugin.Name}, {game.Name}");
                return null;
            }
        }

        private static string FromLibrary(LibraryPlugin plugin, Game game)
        {
            try
            {
                using (var downloader = plugin.GetMetadataDownloader())
                {
                    return downloader?.GetMetadata(game)?.CoverImage?.Path;
                }
            }
            catch (Exception e)
            {
                logger.Warn(e, $"Cover lookup failed: {plugin.Name}, {game.Name}");
                return null;
            }
        }
    }
}
