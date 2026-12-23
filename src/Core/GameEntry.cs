using System;
using System.Collections.Generic;

namespace LibraryHtmlExporter.Core
{
    /// <summary>One Playnite database entry (one game on one store).</summary>
    public class GameEntry
    {
        public Guid Id;
        public string Name;
        public string Store;
        public int? Year;
        public bool OnGeforceNow;
        /// <summary>Identifies the current cover: changes when the user changes the cover in Playnite.</summary>
        public string CoverKey;
        /// <summary>Full path of the cover file stored by Playnite, or null.</summary>
        public string CoverFile;
        /// <summary>Cover URL when Playnite itself stores a link instead of a file.</summary>
        public string CoverUrl;
        public string SteamAppId;
        /// <summary>Original Playnite object, used only to query metadata providers.</summary>
        public object Source;
    }

    /// <summary>One card of the page: the same title across one or more stores.</summary>
    public class GameGroup
    {
        public string Name;
        public List<string> Stores = new List<string>();
        public int? Year;
        public bool OnGeforceNow;
        public string Cover;
        public List<GameEntry> Entries = new List<GameEntry>();
    }
}
