using Playnite.SDK;
using Playnite.SDK.Data;
using System;
using System.Collections.Generic;
using System.IO;

namespace LibraryHtmlExporter
{
    public enum CoverMode
    {
        OnlineThenLocal = 0,
        OnlineOnly = 1,
        LocalOnly = 2
    }

    public class ExporterSettings : ObservableObject
    {
        private string outputFolder = string.Empty;
        private bool autoExport = false;
        private bool includeHidden = false;
        private bool includeDescriptions = true;
        private CoverMode coverMode = CoverMode.OnlineThenLocal;
        private bool recheckCovers = false;
        private int maxYearGap = 3;
        private bool gitEnabled = false;
        private string gitUrl = string.Empty;
        private string gitBranch = string.Empty;
        private string gitSubfolder = string.Empty;

        public string OutputFolder { get => outputFolder; set => SetValue(ref outputFolder, value); }
        public bool AutoExport { get => autoExport; set => SetValue(ref autoExport, value); }

        [DontSerialize]
        public bool ManualExport { get => !AutoExport; set => AutoExport = !value; }

        public bool IncludeHidden { get => includeHidden; set => SetValue(ref includeHidden, value); }
        public bool IncludeDescriptions { get => includeDescriptions; set => SetValue(ref includeDescriptions, value); }
        public CoverMode CoverMode { get => coverMode; set => SetValue(ref coverMode, value); }
        public bool RecheckCovers { get => recheckCovers; set => SetValue(ref recheckCovers, value); }
        public int MaxYearGap { get => maxYearGap; set => SetValue(ref maxYearGap, value); }
        public bool GitEnabled { get => gitEnabled; set => SetValue(ref gitEnabled, value); }
        public string GitUrl { get => gitUrl; set => SetValue(ref gitUrl, value); }
        public string GitBranch { get => gitBranch; set => SetValue(ref gitBranch, value); }
        public string GitSubfolder { get => gitSubfolder; set => SetValue(ref gitSubfolder, value); }
    }

    public class ExporterSettingsViewModel : ObservableObject, ISettings
    {
        private readonly LibraryHtmlExporterPlugin plugin;
        private ExporterSettings settings;
        private ExporterSettings backup;

        public ExporterSettings Settings { get => settings; set => SetValue(ref settings, value); }

        public Dictionary<CoverMode, string> CoverModes { get; } = new Dictionary<CoverMode, string>
        {
            { CoverMode.OnlineThenLocal, "Link online, miniatura locale se manca (consigliato)" },
            { CoverMode.OnlineOnly, "Solo link online" },
            { CoverMode.LocalOnly, "Solo miniature locali delle copertine di Playnite" }
        };

        public RelayCommand<object> BrowseCommand { get; }

        public ExporterSettingsViewModel(LibraryHtmlExporterPlugin plugin)
        {
            this.plugin = plugin;
            Settings = plugin.LoadPluginSettings<ExporterSettings>() ?? new ExporterSettings();
            BrowseCommand = new RelayCommand<object>(_ =>
            {
                var folder = plugin.PlayniteApi.Dialogs.SelectFolder();
                if (!string.IsNullOrEmpty(folder))
                {
                    Settings.OutputFolder = folder;
                }
            });
        }

        public void BeginEdit() => backup = Copy(Settings);

        public void CancelEdit() => Settings = backup;

        public void EndEdit() => plugin.SavePluginSettings(Settings);

        public bool VerifySettings(out List<string> errors)
        {
            Settings.OutputFolder = (Settings.OutputFolder ?? string.Empty).Trim();
            Settings.GitUrl = (Settings.GitUrl ?? string.Empty).Trim();
            Settings.GitBranch = (Settings.GitBranch ?? string.Empty).Trim();
            Settings.GitSubfolder = (Settings.GitSubfolder ?? string.Empty).Trim().Trim('/', '\\');
            errors = Validate(Settings);
            return errors.Count == 0;
        }

        public static List<string> Validate(ExporterSettings s)
        {
            var errors = new List<string>();
            if (s.OutputFolder.Length == 0)
            {
                if (s.AutoExport || s.GitEnabled)
                {
                    errors.Add("Indica la cartella di esportazione.");
                }
            }
            else if (s.OutputFolder.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || !Path.IsPathRooted(s.OutputFolder))
            {
                errors.Add("La cartella di esportazione deve essere un percorso completo valido.");
            }

            if (s.MaxYearGap < 0 || s.MaxYearGap > 100)
            {
                errors.Add("La differenza massima di anni deve essere tra 0 e 100.");
            }

            if (s.GitEnabled)
            {
                errors.AddRange(Core.GitPublisher.ValidateTarget(s.GitUrl, s.GitBranch, s.GitSubfolder));
            }

            return errors;
        }

        public static ExporterSettings Copy(ExporterSettings s) => new ExporterSettings
        {
            OutputFolder = s.OutputFolder,
            AutoExport = s.AutoExport,
            IncludeHidden = s.IncludeHidden,
            IncludeDescriptions = s.IncludeDescriptions,
            CoverMode = s.CoverMode,
            RecheckCovers = s.RecheckCovers,
            MaxYearGap = s.MaxYearGap,
            GitEnabled = s.GitEnabled,
            GitUrl = s.GitUrl,
            GitBranch = s.GitBranch,
            GitSubfolder = s.GitSubfolder
        };
    }
}
