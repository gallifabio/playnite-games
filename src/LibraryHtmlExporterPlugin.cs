using LibraryHtmlExporter.Core;
using Playnite.SDK;
using Playnite.SDK.Events;
using Playnite.SDK.Models;
using Playnite.SDK.Plugins;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;

namespace LibraryHtmlExporter
{
    public class LibraryHtmlExporterPlugin : GenericPlugin
    {
        private const string Title = "Library HTML Exporter";
        private const string NotificationId = "LibraryHtmlExporter_Result";
        private static readonly ILogger logger = LogManager.GetLogger();

        // Other extensions (GeForce NOW included) react to the same event in no fixed order:
        // wait until the database has been quiet for a while.
        private readonly TimeSpan quietPeriod = TimeSpan.FromSeconds(15);
        private static readonly TimeSpan maxWait = TimeSpan.FromMinutes(5);

        private readonly ExporterSettingsViewModel settings;
        private readonly SemaphoreSlim exportLock = new SemaphoreSlim(1);
        private readonly CancellationTokenSource shutdown = new CancellationTokenSource();
        private CancellationTokenSource pendingAuto;
        private long lastChangeTicks;

        public override Guid Id { get; } = Guid.Parse("8b0c1f5e-6f0b-4c57-9d1e-2a7f43c6e918");

        public LibraryHtmlExporterPlugin(IPlayniteAPI api) : base(api)
        {
            settings = new ExporterSettingsViewModel(this);
            Properties = new GenericPluginProperties { HasSettings = true };
        }

        public override ISettings GetSettings(bool firstRunSettings) => settings;

        public override UserControl GetSettingsView(bool firstRunSettings) => new ExporterSettingsView();

        public override void OnApplicationStarted(OnApplicationStartedEventArgs args)
        {
            PlayniteApi.Database.Games.ItemUpdated += OnGamesChanged;
        }

        public override void OnApplicationStopped(OnApplicationStoppedEventArgs args)
        {
            PlayniteApi.Database.Games.ItemUpdated -= OnGamesChanged;
            shutdown.Cancel();
        }

        private void OnGamesChanged(object sender, ItemUpdatedEventArgs<Game> e) =>
            Interlocked.Exchange(ref lastChangeTicks, DateTime.UtcNow.Ticks);

        public override void OnLibraryUpdated(OnLibraryUpdatedEventArgs args)
        {
            if (!settings.Settings.AutoExport)
            {
                logger.Info("Library updated: automatic export is off");
                return;
            }

            logger.Info($"Library updated: automatic export starts when the database has been quiet for {quietPeriod.TotalSeconds:0} seconds");

            pendingAuto?.Cancel();
            pendingAuto = CancellationTokenSource.CreateLinkedTokenSource(shutdown.Token);
            var token = pendingAuto.Token;
            Interlocked.Exchange(ref lastChangeTicks, DateTime.UtcNow.Ticks);
            Task.Run(() => AutoExportAsync(token));
        }

        private async Task AutoExportAsync(CancellationToken token)
        {
            try
            {
                var started = DateTime.UtcNow;
                TimeSpan remaining;
                while ((remaining = new DateTime(Interlocked.Read(ref lastChangeTicks), DateTimeKind.Utc) + quietPeriod - DateTime.UtcNow) > TimeSpan.Zero
                    && DateTime.UtcNow - started < maxWait)
                {
                    await Task.Delay(remaining, token).ConfigureAwait(false);
                }

                logger.Info("Automatic export started");
                var message = await ExportAsync(null, token).ConfigureAwait(false);
                logger.Info("Automatic export completed: " + message);
                Notify(message, NotificationType.Info, OpenPage);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                logger.Info("Automatic export cancelled: Playnite is closing or the library was updated again");
            }
            catch (Exception e)
            {
                logger.Error(e, "Automatic export failed");
                Notify(e.Message, NotificationType.Error, () => OpenSettingsView());
            }
        }

        /// <summary>Shows the result of the last automatic export. The time tells it apart from the previous one.</summary>
        private void Notify(string message, NotificationType type, Action onClick)
        {
            var text = $"{Title} ({DateTime.Now:HH:mm}): {message}";
            PlayniteApi.MainView.UIDispatcher.Invoke(() =>
            {
                // Playnite ignores a new notification while one with the same id is still listed.
                PlayniteApi.Notifications.Remove(NotificationId);
                PlayniteApi.Notifications.Add(new NotificationMessage(NotificationId, text, type, onClick));
            });
        }

        public override IEnumerable<MainMenuItem> GetMainMenuItems(GetMainMenuItemsArgs args)
        {
            yield return new MainMenuItem
            {
                MenuSection = "@" + Title,
                Description = "Esporta ora",
                Action = _ => ManualExport()
            };
            yield return new MainMenuItem
            {
                MenuSection = "@" + Title,
                Description = "Apri la pagina esportata",
                Action = _ => OpenPage()
            };
            yield return new MainMenuItem
            {
                MenuSection = "@" + Title,
                Description = "Impostazioni",
                Action = _ => OpenSettingsView()
            };
        }

        private void ManualExport()
        {
            if (string.IsNullOrEmpty(settings.Settings.OutputFolder))
            {
                OpenSettingsView();
                return;
            }

            string message = null;
            var result = PlayniteApi.Dialogs.ActivateGlobalProgress(progress =>
            {
                using (var linked = CancellationTokenSource.CreateLinkedTokenSource(progress.CancelToken, shutdown.Token))
                {
                    message = ExportAsync(progress, linked.Token).GetAwaiter().GetResult();
                }
            }, new GlobalProgressOptions("Esportazione della libreria…", true) { IsIndeterminate = false });

            if (result.Error != null && !(result.Error is OperationCanceledException))
            {
                logger.Error(result.Error, "Manual export failed");
                PlayniteApi.Dialogs.ShowErrorMessage(result.Error.Message, Title);
            }
            else if (message != null)
            {
                logger.Info("Manual export completed: " + message);
                PlayniteApi.Dialogs.ShowMessage(message, Title);
            }
        }

        private void OpenPage()
        {
            var folder = settings.Settings.OutputFolder;
            var page = string.IsNullOrEmpty(folder) ? null : Path.Combine(folder, PageWriter.PageName);
            if (page != null && File.Exists(page))
            {
                Process.Start(page);
            }
            else
            {
                PlayniteApi.Dialogs.ShowMessage("La pagina non è ancora stata esportata.", Title);
            }
        }

        public async Task<string> ExportAsync(GlobalProgressActionArgs progress, CancellationToken token)
        {
            await exportLock.WaitAsync(token).ConfigureAwait(false);
            try
            {
                // The user may edit the settings while an export is running.
                var options = ExporterSettingsViewModel.Copy(settings.Settings);
                if (string.IsNullOrEmpty(options.OutputFolder))
                {
                    throw new ExportException("Indica la cartella di esportazione nelle impostazioni.");
                }

                Directory.CreateDirectory(options.OutputFolder);
                PageWriter.EnsureReplaceable(options.OutputFolder);

                var reader = new PlayniteLibraryReader(PlayniteApi);
                var groups = GameGrouper.Group(reader.Read(options.IncludeHidden, options.IncludeDescriptions), options.MaxYearGap);
                if (progress != null)
                {
                    progress.ProgressMaxValue = groups.Count;
                }

                if (options.CoverMode != CoverMode.LocalOnly)
                {
                    var resolver = new CoverResolver(Path.Combine(GetPluginUserDataPath(), "covers.json"), reader.FindCoverUrls, options.RecheckCovers, warn: message => logger.Warn(message));
                    await resolver.ResolveAsync(groups, count =>
                    {
                        if (progress != null)
                        {
                            progress.CurrentProgressValue = count;
                            progress.Text = $"Ricerca delle copertine: {count} di {groups.Count}";
                        }
                    }, token).ConfigureAwait(false);
                }

                PageWriter.WriteThumbnails(options.OutputFolder, groups, options.CoverMode != CoverMode.OnlineOnly, token, message => logger.Warn(message));
                var changed = PageWriter.WritePage(options.OutputFolder, groups, reader.GeforceNowInstalled, DateTime.Now);
                var message = changed ? $"Esportati {groups.Count} titoli." : $"Pagina già aggiornata ({groups.Count} titoli).";

                if (options.GitEnabled)
                {
                    if (progress != null)
                    {
                        progress.Text = "Pubblicazione su GitHub…";
                    }

                    var publisher = new GitPublisher(Path.Combine(GetPluginUserDataPath(), "repo"), options.GitUrl, options.GitBranch, options.GitSubfolder);
                    message += publisher.Publish(options.OutputFolder, groups.Count, token)
                        ? " Commit e push completati."
                        : " Il repository era già aggiornato.";
                }

                return message;
            }
            finally
            {
                exportLock.Release();
            }
        }
    }
}
