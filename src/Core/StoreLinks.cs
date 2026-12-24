using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace LibraryHtmlExporter.Core
{
    /// <summary>Finds the page of a game on the store where it is owned.</summary>
    public static class StoreLinks
    {
        private class Store
        {
            public Regex Name;
            public Regex Page;
            /// <summary>Used when the game has no link to its page. {0} is the title.</summary>
            public string Fallback;
        }

        private static Store Define(string name, string page, string fallback) => new Store
        {
            Name = new Regex(name, RegexOptions.IgnoreCase),
            Page = new Regex(page, RegexOptions.IgnoreCase),
            Fallback = fallback
        };

        private static readonly Store[] stores =
        {
            Define("steam", @"^https?://store\.steampowered\.com/app/\d+", "https://store.steampowered.com/search/?term={0}"),
            Define("epic", @"^https?://(store\.epicgames\.com|(www\.)?epicgames\.com/store)/.+", "https://store.epicgames.com/browse?q={0}"),
            Define(@"\bgog\b", @"^https?://(www\.)?gog\.com/([a-z]{2}(-[a-z]+)?/)?game/.+", "https://www.gog.com/en/games?query={0}"),
            Define("ubisoft|uplay", @"^https?://(store\.ubi(soft)?\.com|www\.ubisoft\.com)/.+", "https://store.ubisoft.com/search?q={0}"),
            Define("xbox|microsoft", @"^https?://(www\.xbox\.com/.*games/store|(www|apps)\.microsoft\.com)/.+", "https://www.xbox.com/search?q={0}"),
            Define("amazon|prime gaming", @"^https?://(gaming|luna)\.amazon\.com/.+", "https://gaming.amazon.com/home"),
            Define(@"battle\.?net|blizzard", @"^https?://([a-z]+\.)?shop\.battle\.net/.+", "https://shop.battle.net/"),
            Define(@"\bea\b|origin", @"^https?://www\.ea\.com/.*games/.+", "https://www.ea.com/games"),
            Define(@"itch\.?io", @"^https?://[a-z0-9-]+\.itch\.io/.+", "https://itch.io/search?q={0}")
        };

        /// <summary>Returns null for a store that is not known.</summary>
        public static string Find(string storeName, string title, string steamAppId, IEnumerable<string> links)
        {
            var store = stores.FirstOrDefault(s => s.Name.IsMatch(storeName ?? string.Empty));
            if (store == null)
            {
                return null;
            }

            if (store == stores[0] && !string.IsNullOrEmpty(steamAppId))
            {
                return $"https://store.steampowered.com/app/{steamAppId}/";
            }

            return links?.FirstOrDefault(l => l != null && store.Page.IsMatch(l))
                ?? string.Format(store.Fallback, Uri.EscapeDataString(Regex.Replace(title, "[™®©]", string.Empty).Trim()));
        }
    }
}
