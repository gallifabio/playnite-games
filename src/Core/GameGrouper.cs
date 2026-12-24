using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace LibraryHtmlExporter.Core
{
    public static class GameGrouper
    {
        public const string GeforceNowName = "NVIDIA GeForce NOW";
        public const string NoStore = "Senza store";

        public static List<GameGroup> Group(IEnumerable<GameEntry> entries, int maxYearGap)
        {
            var result = new List<GameGroup>();
            foreach (var sameName in entries.GroupBy(e => NormalizeName(e.Name)))
            {
                // Same title, distant years: remakes and reboots (Doom 1993 / 2016) stay separate.
                var clusters = new List<List<GameEntry>>();
                foreach (var entry in sameName.Where(e => e.Year.HasValue).OrderBy(e => e.Year))
                {
                    var last = clusters.LastOrDefault();
                    if (last == null || entry.Year - last[0].Year > maxYearGap)
                    {
                        clusters.Add(last = new List<GameEntry>());
                    }

                    last.Add(entry);
                }

                var undated = sameName.Where(e => !e.Year.HasValue).ToList();
                if (undated.Count > 0)
                {
                    if (clusters.Count == 0)
                    {
                        clusters.Add(new List<GameEntry>());
                    }

                    clusters[0].AddRange(undated);
                }

                result.AddRange(clusters.Select(ToGroup));
            }

            return result
                .OrderBy(g => g.Name, StringComparer.Create(CultureInfo.InvariantCulture, true))
                .ThenBy(g => g.Year ?? int.MaxValue)
                .ThenBy(g => g.Entries[0].Id)
                .ToList();
        }

        private static GameGroup ToGroup(List<GameEntry> entries)
        {
            // Deterministic order, so that an unchanged library gives an identical page.
            var ordered = entries
                .OrderBy(e => string.IsNullOrEmpty(e.SteamAppId))
                .ThenBy(e => e.Store, StringComparer.OrdinalIgnoreCase)
                .ThenBy(e => e.Id)
                .ToList();
            var stores = ordered.Select(e => e.Store)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
                .ToList();

            // GeForce NOW is a streaming service, and "no store" is not informative next to a real one.
            var realStores = stores.Where(s => !IsGeforceNow(s) && s != NoStore).ToList();
            var shown = realStores.Count > 0 ? realStores : stores;
            return new GameGroup
            {
                Name = ordered[0].Name.Trim(),
                Stores = shown,
                StoreUrls = shown.Select(s => ordered.First(e => string.Equals(e.Store, s, StringComparison.OrdinalIgnoreCase)).StoreUrl).ToList(),
                Genres = ordered.Select(e => e.Genres).FirstOrDefault(g => g.Count > 0) ?? new List<string>(),
                Description = ordered.Select(e => e.Description).FirstOrDefault(d => d != null),
                Year = entries.Min(e => e.Year),
                OnGeforceNow = entries.Any(e => e.OnGeforceNow),
                Entries = ordered
            };
        }

        public static bool IsGeforceNow(string name) =>
            name != null && name.IndexOf("GeForce NOW", StringComparison.OrdinalIgnoreCase) >= 0;

        public static string NormalizeName(string name)
        {
            var sb = new StringBuilder();
            var cleaned = (name ?? string.Empty)
                .Replace("™", "").Replace("®", "").Replace("©", "")
                .Replace("&", " and ");
            foreach (var c in cleaned.Normalize(NormalizationForm.FormKD))
            {
                if (char.IsLetterOrDigit(c) || c == '+')
                {
                    sb.Append(char.ToLowerInvariant(c));
                }
            }

            // Names made only of symbols must not all collapse together.
            return sb.Length > 0 ? sb.ToString() : cleaned.Trim();
        }
    }
}
