using LibraryHtmlExporter;
using LibraryHtmlExporter.Core;
using Playnite.SDK;
using Playnite.SDK.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.Remoting.Messaging;
using System.Runtime.Remoting.Proxies;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

/// <summary>Console tests: "tests.exe [--online] [--keep folder]". Exit code 1 on failure.</summary>
internal static class Program
{
    private static int failures;

    private static void Check(bool ok, string name)
    {
        Console.WriteLine((ok ? "ok    " : "FAIL  ") + name);
        if (!ok) failures++;
    }

    private static bool Throws<T>(Action action) where T : Exception
    {
        try { action(); return false; } catch (T) { return true; }
    }

    private static GameEntry E(string name, string store, int? year, bool gfn = false, string steam = null) =>
        new GameEntry { Id = Guid.NewGuid(), Name = name, Store = store, Year = year, OnGeforceNow = gfn, SteamAppId = steam, CoverKey = name };

    [STAThread]
    private static int Main(string[] args)
    {
        var keep = Array.IndexOf(args, "--keep");
        var root = keep >= 0 ? Path.GetFullPath(args[keep + 1]) : Path.Combine(Path.GetTempPath(), "lhe-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            Grouping();
            Validation();
            Details();
            Covers(root);
            Page(root);
            Thumbnails(root);
            GitPublishing(root);
            SettingsView(root);
            HiddenGames();
            AutomaticExport(root);
            if (args.Contains("--online")) Online(root);
        }
        finally
        {
            if (keep < 0) DeleteTree(root);
        }

        Console.WriteLine(failures == 0 ? "All tests passed." : failures + " test(s) failed.");
        return failures == 0 ? 0 : 1;
    }

    private static void DeleteTree(string path)
    {
        foreach (var f in Directory.GetFiles(path, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(path, true);
    }

    private static void Grouping()
    {
        var g = GameGrouper.Group(new[]
        {
            E("The Witcher® 3: Wild Hunt", "Steam", 2015), E("The Witcher 3 - Wild Hunt", "GOG", 2016, true),
            E("Doom", "GOG", 1993), E("DOOM", "Steam", 2016), E("Pokémon", "A", null), E("Pokemon", "A", 2000),
            E("Control", "Epic", 2019), E("Control", GameGrouper.GeforceNowName, null, true), E("???", "A", null), E("!!!", "A", null)
        }, 3);
        var w = g.Single(x => x.Name.StartsWith("The Witcher"));
        Check(w.Stores.SequenceEqual(new[] { "GOG", "Steam" }) && w.Year == 2015 && w.OnGeforceNow, "same title on two stores is merged");
        Check(g.Count(x => x.Name.ToLower() == "doom") == 2, "remakes with distant years stay separate");
        Check(g.Count(x => x.Name.StartsWith("Pok")) == 1, "accents and missing year do not split");
        var c = g.Single(x => x.Name == "Control");
        Check(c.Stores.SequenceEqual(new[] { "Epic" }) && c.OnGeforceNow, "GeForce NOW is a flag, not a store");
        Check(g.Any(x => x.Name == "???") && g.Any(x => x.Name == "!!!"), "symbol-only names stay separate");
    }

    private static void Validation()
    {
        Func<string, string, string, bool> ok = (u, b, s) => GitPublisher.ValidateTarget(u, b, s).Count == 0;
        Check(ok("https://github.com/u/r.git", "", "") && ok("git@github.com:u/r.git", "gh-pages", "docs/games"), "valid repositories accepted");
        Check(!ok("--upload-pack=x", "", "") && !ok("https://u:tok@github.com/u/r", "", "") && !ok("", "", ""), "bad URLs refused");
        Check(!ok("https://ghp_token@github.com/u/r", "", "") && ok("ssh://git@github.com/u/r.git", "", ""), "a token without a user name is refused");
        Check(!ok("https://github.com/u/r", "-x", "") && !ok("https://github.com/u/r", "", "../x") && !ok("https://github.com/u/r", "", ".git"), "bad branch and folder refused");
        Check(CoverResolver.Optimize("http://images.igdb.com/igdb/image/upload/t_1080p/a.jpg") == "https://images.igdb.com/igdb/image/upload/t_cover_big_2x/a.jpg", "IGDB image size reduced");
    }

    private static void Details()
    {
        Func<string, string[], string> url = (store, links) => StoreLinks.Find(store, "Tom & Co™", store.StartsWith("Steam") ? "620" : null, links);
        var all = new[] { "https://www.gog.com/forum/x", "https://www.gog.com/en/game/toem", "https://store.epicgames.com/en-US/p/zoeti-3ccef9", "https://www.xbox.com/en-us/games/store/toem/9N7ZCLLR01B3", "javascript:alert(1)" };
        Check(url("Steam", all) == "https://store.steampowered.com/app/620/" && url("GOG", all) == all[1] && url("Epic", all) == all[2] && url("Xbox", all) == all[3], "store pages come from the game links");
        Check(url("Epic", null) == "https://store.epicgames.com/browse?q=Tom%20%26%20Co", "missing store page falls back to a search");
        Check(url("Shop", all) == null && url("No store", all) == null, "unknown stores have no link");

        Check(DescriptionText.FromHtml("<p>One &amp; <b>two</b></p><script>x()</script><ul><li>A</li><li>B</li></ul><br/>End") == "One & two\n• A\n• B\nEnd", "description becomes multiline text");
        Check(DescriptionText.FromHtml("<p> </p>") == null, "empty description is ignored");
        var cut = DescriptionText.FromHtml(string.Concat(Enumerable.Repeat("A whole sentence. ", 200)));
        Check(cut.Length <= DescriptionText.MaxLength + 2 && cut.EndsWith("sentence.\n…"), "long description is cut at a sentence");

        var a = E("Hades", "Steam", 2020, steam: "1145360"); a.StoreUrl = "s";
        var b = E("Hades", "Epic", 2020); b.StoreUrl = "e"; b.Description = "text"; b.Genres.Add("Action");
        var g = GameGrouper.Group(new[] { a, b }, 3).Single();
        Check(g.Stores.SequenceEqual(new[] { "Epic", "Steam" }) && g.StoreUrls.SequenceEqual(new[] { "e", "s" }) && g.Description == "text" && g.Genres.Single() == "Action", "merged game keeps every store link and the details");
    }

    private static void Covers(string root)
    {
        var path = Path.Combine(root, "cache", "covers.json");
        int calls = 0;
        Func<GameEntry, IEnumerable<string>> lookup = e => { calls++; return new[] { null, "C:\\x.jpg", e.Name == "None" ? null : "https://img/" + e.Name }; };
        Func<string, CancellationToken, Task<bool>> image = (u, t) => Task.FromResult(!u.Contains("steamstatic"));
        Func<List<GameGroup>> groups = () => new[] { "A", "None" }.Select((n, i) => new GameGroup { Name = n, Entries = { new GameEntry { Id = new Guid(i + 1, 0, 0, new byte[8]), Name = n, CoverKey = "k", SteamAppId = "1" } } }).ToList();

        var first = groups();
        new CoverResolver(path, lookup, false, image).ResolveAsync(first, null, CancellationToken.None).Wait();
        Check(first[0].Cover == "https://img/A" && first[1].Cover == null && calls == 2, "provider used when Steam has no cover");
        var second = groups();
        new CoverResolver(path, lookup, false, image).ResolveAsync(second, null, CancellationToken.None).Wait();
        Check(second[0].Cover == "https://img/A" && calls == 2, "results are cached between exports");
        var third = groups();
        third[0].Entries[0].CoverKey = "changed";
        new CoverResolver(path, lookup, false, image).ResolveAsync(third, null, CancellationToken.None).Wait();
        Check(calls == 3, "a changed cover is looked up again");

        calls = 0;
        Func<string, Func<string, bool>, GameGroup> recheck = (newUrl, alive) =>
        {
            var gs = groups().Take(1).ToList();
            gs[0].Entries[0].CoverKey = "changed";
            new CoverResolver(path, e => { calls++; return new[] { newUrl }; }, true, (u, t) => Task.FromResult(alive(u))).ResolveAsync(gs, null, CancellationToken.None).Wait();
            return gs[0];
        };
        Check(recheck("https://img/new", u => true).Cover == "https://img/A" && calls == 0, "recheck keeps a working link");
        Check(recheck("https://img/new", u => u.EndsWith("/new")).Cover == "https://img/new" && calls == 1, "recheck replaces a broken link");
        Check(recheck("https://img/x", u => throw new HttpRequestException()).Cover == "https://img/new", "recheck keeps the link when the network fails");
        Check(recheck(null, u => false).Cover == null, "recheck drops a broken link without replacement");

        var offline = Path.Combine(root, "cache", "offline.json");
        var fourth = groups();
        new CoverResolver(offline, lookup, false, (u, t) => throw new HttpRequestException()).ResolveAsync(fourth, null, CancellationToken.None).Wait();
        Check(fourth.All(x => x.Cover == null) && !File.ReadAllText(offline).Contains("CoverKey"), "network errors are not cached");

        var httpCache = Path.Combine(root, "cache", "http.json");
        var warnings = new List<string>();
        var requests = new List<string>();
        Func<string, Func<string, bool>, string> own = (cover, alive) =>
        {
            warnings.Clear();
            requests.Clear();
            var gs = groups().Take(1).ToList();
            gs[0].Entries[0].CoverUrl = gs[0].Entries[0].CoverKey = cover;
            new CoverResolver(httpCache, lookup, false, (u, t) => { requests.Add(u); return Task.FromResult(alive(u)); }, warnings.Add).ResolveAsync(gs, null, CancellationToken.None).Wait();
            return gs[0].Cover;
        };
        calls = 0;
        Check(own("https://own/a", u => false) == "https://own/a" && requests.Count == 0, "an HTTPS cover is used as it is");
        Check(own("http://own/b", u => true) == "https://own/b" && requests.Single() == "https://own/b" && warnings.Count == 0, "an HTTP cover is replaced by its HTTPS version");
        Check(own("http://own/b", u => false) == "https://own/b" && requests.Count == 0, "the HTTPS version is cached");
        Check(own("http://own/c", u => false) == null && warnings.Single().Contains("http://own/c") && calls == 0, "an HTTP cover without HTTPS is logged and left out");
        Check(own("http://own/c", u => true) == null && requests.Count == 0 && warnings.Count == 1, "a missing HTTPS version is cached and still logged");
        Check(own("http://own/d", u => throw new HttpRequestException()) == null && warnings.Count == 1 && !File.ReadAllText(httpCache).Contains("own\\/d"), "an HTTPS connection error is logged and not cached");

        // Servers without HTTPS must not make the resolver believe it is offline.
        var many = Enumerable.Range(1, 8).Select(i => new GameGroup { Name = "H" + i, Entries = { new GameEntry { Id = new Guid(i, 1, 0, new byte[8]), Name = "H" + i, CoverUrl = "http://plain/" + i, CoverKey = "http://plain/" + i } } }).ToList();
        many.Add(new GameGroup { Name = "Z", Entries = { new GameEntry { Id = new Guid(9, 1, 0, new byte[8]), Name = "Z", CoverKey = "z" } } });
        new CoverResolver(Path.Combine(root, "cache", "many.json"), lookup, false, (u, t) => u.Contains("plain") ? throw new HttpRequestException() : Task.FromResult(true)).ResolveAsync(many, null, CancellationToken.None).Wait();
        Check(many.Take(8).All(x => x.Cover == null) && many[8].Cover == "https://img/Z", "servers without HTTPS do not stop the other lookups");
    }

    private static void Page(string root)
    {
        var dir = Directory.CreateDirectory(Path.Combine(root, "page")).FullName;
        var groups = GameGrouper.Group(new[] { E("</script><script>alert(1)</script> {{DATE}}", "Steam", 2001) }, 3);
        Check(PageWriter.WritePage(dir, groups, true, new DateTime(2026, 1, 2)), "page written");
        var html = File.ReadAllText(Path.Combine(dir, "index.html"));
        Check(!html.Contains("<script>alert") && html.Contains("{{DATE}}\""), "titles cannot inject markup or placeholders");
        Check(!PageWriter.WritePage(dir, groups, true, new DateTime(2026, 5, 5)), "unchanged library leaves the page alone");
        Func<string[]> details = () => PageWriter.DetailsFiles(dir).Select(Path.GetFileName).ToArray();
        Func<string> current = () => details().Single(f => File.ReadAllText(Path.Combine(dir, "index.html")).Contains("'" + f + "'"));
        var first = current();
        groups[0].Description = "second";
        Check(PageWriter.WritePage(dir, groups, true, new DateTime(2026, 5, 5)) && File.ReadAllText(Path.Combine(dir, current())).Contains("second") && File.ReadAllText(Path.Combine(dir, "index.html")) != html, "changed details update file and page");
        var second = current();
        Check(second != first && details().Length == 2, "new details get a new name and the previous file stays");
        groups[0].Description = "third";
        PageWriter.WritePage(dir, groups, true, new DateTime(2026, 5, 6));
        Check(details().Length == 2 && details().Contains(second) && !details().Contains(first), "older details are removed");
        Check(!PageWriter.WritePage(dir, groups, true, new DateTime(2026, 5, 7)) && details().Length == 2, "an unchanged export touches no details file");
        File.Delete(Path.Combine(dir, current()));
        Check(PageWriter.WritePage(dir, groups, true, new DateTime(2026, 5, 7)) && details().Length == 2, "a deleted details file is restored");
        Check(PageWriter.WritePage(dir, groups, false, new DateTime(2026, 5, 5)), "changed data rewrites the page");
        File.WriteAllText(Path.Combine(dir, "index.html"), "my site");
        Check(Throws<ExportException>(() => PageWriter.EnsureReplaceable(dir)), "someone else's index.html is not overwritten");
        File.Delete(Path.Combine(dir, "index.html"));
        var foreign = Path.Combine(dir, "library-details.js");
        File.WriteAllText(foreign, "mine");
        PageWriter.WritePage(dir, groups, true, new DateTime(2026, 5, 8));
        Check(File.ReadAllText(foreign) == "mine", "someone else's file with a similar name is left alone");
        // Upgrade from 1.4.0, whose details file had a fixed name.
        File.WriteAllText(foreign, "/* " + PageWriter.Marker + " */");
        File.WriteAllText(Path.Combine(dir, "index.html"), PageWriter.Marker + " 'library-details.js?v=0123456789ab'");
        PageWriter.WritePage(dir, groups, true, new DateTime(2026, 5, 8));
        Check(File.Exists(foreign), "upgrade keeps the file of the 1.4.0 page");
        groups[0].Description = "fourth";
        PageWriter.WritePage(dir, groups, true, new DateTime(2026, 5, 9));
        Check(!File.Exists(foreign) && details().Length == 2, "the 1.4.0 file goes at the next change");
    }

    private static string MakeImage(string path, int w, int h)
    {
        var pixels = new byte[w * h * 3];
        for (var i = 0; i < pixels.Length; i++) pixels[i] = (byte)(i / 97);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(BitmapSource.Create(w, h, 96, 96, PixelFormats.Rgb24, null, pixels, w * 3)));
        using (var s = File.Create(path)) enc.Save(s);
        return path;
    }

    private static void Thumbnails(string root)
    {
        var dir = Directory.CreateDirectory(Path.Combine(root, "thumbs")).FullName;
        var entry = E("Local", "GOG", 2000);
        entry.CoverFile = MakeImage(Path.Combine(root, "cover.png"), 1200, 1800);
        var broken = E("Broken", "GOG", 2000);
        broken.CoverFile = Path.Combine(root, "broken.png");
        File.WriteAllText(broken.CoverFile, "not an image");
        var locked = E("Locked", "GOG", 2000);
        locked.CoverFile = MakeImage(Path.Combine(root, "locked.png"), 30, 45);
        var groups = GameGrouper.Group(new[] { entry, broken, locked }, 3);
        var warnings = new List<string>();
        using (File.Open(locked.CoverFile, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            PageWriter.WriteThumbnails(dir, groups, true, CancellationToken.None, warnings.Add);
        }

        var local = groups.Single(g => g.Name == "Local");
        var file = Path.Combine(dir, local.Cover ?? "missing");
        Check(File.Exists(file) && BitmapFrame.Create(new Uri(file), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).PixelWidth == 300, "thumbnail created at 300 px");
        Check(groups.Single(g => g.Name == "Broken").Cover == null, "unreadable image is skipped");
        Check(groups.Single(g => g.Name == "Locked").Cover == null && warnings.Count == 2 && warnings.Any(w => w.Contains("locked.png")) && warnings.Any(w => w.Contains("broken.png")), "locked file is skipped and both are logged");
        File.WriteAllText(Path.Combine(dir, "covers", "mine.jpg"), "x");
        PageWriter.WriteThumbnails(dir, new List<GameGroup>(), true, CancellationToken.None);
        Check(!File.Exists(file) && File.Exists(Path.Combine(dir, "covers", "mine.jpg")), "only own stale thumbnails are removed");
    }

    private static string Git(string dir, string arguments)
    {
        using (var p = Process.Start(new ProcessStartInfo("git", arguments) { WorkingDirectory = dir, UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true }))
        {
            var o = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            return o.Trim();
        }
    }

    private static void GitPublishing(string root)
    {
        // Commits need an identity, which build machines lack.
        foreach (var who in new[] { "AUTHOR", "COMMITTER" })
        {
            Environment.SetEnvironmentVariable($"GIT_{who}_NAME", "Test");
            Environment.SetEnvironmentVariable($"GIT_{who}_EMAIL", "test@example.invalid");
        }

        // The space in the path also exercises argument quoting.
        var remote = Directory.CreateDirectory(Path.Combine(root, "remote repo.git")).FullName;
        Git(remote, "init --bare --quiet -b main");
        var export = Directory.CreateDirectory(Path.Combine(root, "export")).FullName;
        var groups = GameGrouper.Group(new[] { E("One", "Steam", 2001) }, 3);
        PageWriter.WritePage(export, groups, true, DateTime.Now);
        Func<string, string, GitPublisher> make = (b, s) => new GitPublisher(Path.Combine(root, "clone"), remote, b, s);

        Check(make("", "").Publish(export, 1, CancellationToken.None), "first push to an empty repository");
        Func<string, string> tidy = s => System.Text.RegularExpressions.Regex.Replace(s, "-[0-9a-f]{12}", "-#");
        Check(tidy(Git(remote, "ls-tree -r --name-only main")) == "index.html\nlibrary-details-#.js", "page is on the default branch");
        Check(!make("", "").Publish(export, 1, CancellationToken.None), "no commit without changes");

        var other = Path.Combine(root, "other");
        Git(root, $"clone --quiet \"{remote}\" other");
        File.WriteAllText(Path.Combine(other, "README.md"), "x");
        Git(other, "add ."); Git(other, "commit --quiet -m other"); Git(other, "push --quiet origin main");
        Directory.CreateDirectory(Path.Combine(export, "covers"));
        File.WriteAllText(Path.Combine(export, "covers", new string('a', 32) + "-" + new string('b', 8) + ".jpg"), "x");
        Check(make("", "").Publish(export, 1, CancellationToken.None), "push after someone else's commit");
        var tree = Git(remote, "ls-tree -r --name-only main");
        Check(tree.Contains("README.md") && tree.Contains("covers/"), "other files are preserved");
        Check(Git(remote, "rev-list --count main") == "3", "history is preserved");

        Directory.Delete(Path.Combine(export, "covers"), true);
        make("", "").Publish(export, 1, CancellationToken.None);
        Check(!Git(remote, "ls-tree -r --name-only main").Contains("covers/"), "removed thumbnails leave the repository");
        Check(make("gh-pages", "docs/games").Publish(export, 1, CancellationToken.None) &&
            tidy(Git(remote, "ls-tree -r --name-only gh-pages")) == "docs/games/index.html\ndocs/games/library-details-#.js", "new branch and subfolder");
        foreach (var text in new[] { "b", "c" })
        {
            groups[0].Description = text;
            PageWriter.WritePage(export, groups, true, DateTime.Now);
            make("gh-pages", "docs/games").Publish(export, 1, CancellationToken.None);
        }

        var published = Git(remote, "ls-tree -r --name-only gh-pages").Split('\n');
        Check(published.Length == 3 && PageWriter.DetailsFiles(export).All(f => published.Contains("docs/games/" + Path.GetFileName(f))), "repository keeps only the current and previous details");
        Check(Throws<ExportException>(() => new GitPublisher(Path.Combine(root, "clone2"), Path.Combine(root, "nowhere"), "", "").Publish(export, 1, CancellationToken.None)), "git failure is reported");
    }

    /// <summary>Stand-in for any Playnite interface: answers only what the test provides.</summary>
    private class Fake<T> : RealProxy
    {
        private readonly Dictionary<string, object> values;
        private Fake(Dictionary<string, object> values) : base(typeof(T)) { this.values = values; }
        public static T Create(Dictionary<string, object> values = null) => (T)new Fake<T>(values ?? new Dictionary<string, object>()).GetTransparentProxy();
        public override IMessage Invoke(IMessage msg)
        {
            var call = (IMethodCallMessage)msg;
            values.TryGetValue(call.MethodName, out var value);
            if (value is Func<object[], object> method) value = method(call.Args);
            return new ReturnMessage(value, null, 0, call.LogicalCallContext, call);
        }
    }

    private static void SettingsView(string root)
    {
        var data = Directory.CreateDirectory(Path.Combine(root, "data")).FullName;
        var api = Fake<IPlayniteAPI>.Create(new Dictionary<string, object>
        {
            ["get_Paths"] = Fake<IPlaynitePathsAPI>.Create(new Dictionary<string, object> { ["get_ExtensionsDataPath"] = data })
        });
        LibraryHtmlExporterPlugin plugin = null;
        try { plugin = new LibraryHtmlExporterPlugin(api); }
        catch (Exception e) { Console.WriteLine(e); }
        Check(plugin != null, "plugin can be created");
        if (plugin == null) return;

        var vm = (ExporterSettingsViewModel)plugin.GetSettings(false);
        vm.BeginEdit();
        vm.Settings.OutputFolder = @"D:\Games\page";
        vm.Settings.AutoExport = true;
        vm.Settings.GitEnabled = true;
        vm.Settings.GitUrl = "https://github.com/user/games.git";
        Check(vm.VerifySettings(out _), "settings verify");

        var view = plugin.GetSettingsView(false);
        view.DataContext = vm;
        view.Background = Brushes.White;
        var window = new Window { Content = view, Width = 780, Height = 720, ShowInTaskbar = false, ShowActivated = false, WindowStyle = WindowStyle.None, Left = -5000 };
        window.Show();
        window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        var bitmap = new RenderTargetBitmap(780, 720, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(view);
        window.Close();
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bitmap));
        using (var s = File.Create(Path.Combine(root, "settings.png"))) enc.Save(s);
        Check(vm.Settings.AutoExport, "view keeps the automatic mode");
        vm.CancelEdit();
        Check(!vm.Settings.AutoExport && vm.Settings.OutputFolder == "", "cancel restores the settings");
    }

    private static T Collection<T, TItem>(List<TItem> items) where T : class =>
        Fake<T>.Create(new Dictionary<string, object> { ["GetEnumerator"] = new Func<object[], object>(_ => items.GetEnumerator()) });

    private static void HiddenGames()
    {
        var duplicate = new Tag("[DH] Hidden");
        var other = new Tag("Indie");
        var games = new List<Game>
        {
            new Game("Visible"),
            new Game("Duplicate") { Hidden = true, TagIds = new List<Guid> { other.Id, duplicate.Id } },
            new Game("Private") { Hidden = true },
            new Game("Private tagged") { Hidden = true, TagIds = new List<Guid> { other.Id } }
        };
        var api = Fake<IPlayniteAPI>.Create(new Dictionary<string, object>
        {
            ["get_Addons"] = Fake<IAddons>.Create(new Dictionary<string, object> { ["get_Plugins"] = new List<Playnite.SDK.Plugins.Plugin>() }),
            ["get_Database"] = Fake<IGameDatabaseAPI>.Create(new Dictionary<string, object>
            {
                ["get_Games"] = Collection<IItemCollection<Game>, Game>(games),
                ["get_Tags"] = Collection<IItemCollection<Tag>, Tag>(new List<Tag> { other, duplicate })
            })
        });
        Func<bool, string> names = hidden => string.Join(",", new PlayniteLibraryReader(api).Read(hidden, false).Select(e => e.Name));
        Check(names(false) == "Visible,Duplicate", "copies hidden by DuplicateHider are exported, other hidden games are not");
        Check(names(true) == "Visible,Duplicate,Private,Private tagged", "every hidden game is exported on request");
    }

    private static void AutomaticExport(string root)
    {
        var data = Directory.CreateDirectory(Path.Combine(root, "auto-data")).FullName;
        var output = Path.Combine(root, "auto");
        var games = new List<Game> { new Game("Portal 2") };
        // Like Playnite, ignores a notification whose id is already listed.
        var shown = new List<NotificationMessage>();
        var added = 0;
        var api = Fake<IPlayniteAPI>.Create(new Dictionary<string, object>
        {
            ["get_Paths"] = Fake<IPlaynitePathsAPI>.Create(new Dictionary<string, object> { ["get_ExtensionsDataPath"] = data }),
            ["get_Addons"] = Fake<IAddons>.Create(new Dictionary<string, object> { ["get_Plugins"] = new List<Playnite.SDK.Plugins.Plugin>() }),
            ["get_MainView"] = Fake<IMainViewAPI>.Create(new Dictionary<string, object> { ["get_UIDispatcher"] = System.Windows.Threading.Dispatcher.CurrentDispatcher }),
            ["get_Database"] = Fake<IGameDatabaseAPI>.Create(new Dictionary<string, object>
            {
                ["get_Games"] = Collection<IItemCollection<Game>, Game>(games),
                ["get_Tags"] = Collection<IItemCollection<Tag>, Tag>(new List<Tag>())
            }),
            ["get_Notifications"] = Fake<INotificationsAPI>.Create(new Dictionary<string, object>
            {
                ["Remove"] = new Func<object[], object>(a => { shown.RemoveAll(n => n.Id == (string)a[0]); return null; }),
                ["Add"] = new Func<object[], object>(a =>
                {
                    var message = (NotificationMessage)a[0];
                    if (shown.All(n => n.Id != message.Id)) { shown.Add(message); added++; }
                    return null;
                })
            })
        });
        var plugin = new LibraryHtmlExporterPlugin(api);
        typeof(LibraryHtmlExporterPlugin).GetField("quietPeriod", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            .SetValue(plugin, TimeSpan.FromMilliseconds(200));
        var settings = ((ExporterSettingsViewModel)plugin.GetSettings(false)).Settings;
        settings.OutputFolder = output;
        settings.CoverMode = CoverMode.LocalOnly;

        Func<int, NotificationMessage> update = seconds =>
        {
            var before = added;
            plugin.OnLibraryUpdated(null);
            for (var watch = Stopwatch.StartNew(); added == before && watch.Elapsed.TotalSeconds < seconds; Thread.Sleep(20))
            {
                System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            }

            return added > before ? shown.Single() : null;
        };

        Check(update(1) == null && !Directory.Exists(output), "no automatic export in manual mode");
        settings.AutoExport = true;
        var first = update(20);
        Check(first?.Type == NotificationType.Info && first.Text.Contains("Page exported (titles: 1)") && File.Exists(Path.Combine(output, "index.html")), "automatic export is notified");
        var second = update(20);
        Check(second?.Type == NotificationType.Info && second.Text.Contains("already up to date"), "an export without changes is notified too");
        File.WriteAllText(Path.Combine(output, "index.html"), "mine");
        Check(update(20)?.Type == NotificationType.Error, "a failed export replaces the notification with the error");
        File.Delete(Path.Combine(output, "index.html"));
        Check(update(20)?.Type == NotificationType.Info, "the next success replaces the error");
    }

    private static void Online(string root)
    {
        var games = new List<GameEntry>();
        Action<string, int?, string, string[]> add = (n, y, steam, stores) =>
        {
            foreach (var s in stores) games.Add(E(n, s, y, steam != null && y > 2010, s == "Steam" ? steam : null));
        };
        add("Portal 2", 2011, "620", new[] { "Steam" });
        add("The Witcher 3: Wild Hunt", 2015, "292030", new[] { "Steam", "GOG", "Epic" });
        add("Hades", 2020, "1145360", new[] { "Steam", "Epic" });
        add("Control Ultimate Edition", 2020, "870780", new[] { "Steam", "Epic" });
        add("Cyberpunk 2077", 2020, "1091500", new[] { "GOG", "Steam" });
        add("Stardew Valley", 2016, "413150", new[] { "Steam", "Xbox" });
        add("Half-Life 2", 2004, "220", new[] { "Steam" });
        add("Disco Elysium", 2019, "632470", new[] { "Steam", "Epic", "GOG" });
        add("Alan Wake 2", 2023, null, new[] { "Epic" });
        add("A very long title without a cover: definitive collector edition", null, null, new[] { "No store" });
        for (var i = 1; i <= 300; i++) add("Test game " + i, 1985 + i % 40, null, new[] { i % 3 == 0 ? "GOG" : "Epic" });
        var groups = GameGrouper.Group(games, 3);
        new CoverResolver(Path.Combine(root, "cache", "online.json"), e => new string[0]).ResolveAsync(groups, null, CancellationToken.None).Wait();
        Check(groups.Count(g => g.Cover != null) == 8, "Steam covers found online");
        var dir = Directory.CreateDirectory(Path.Combine(root, "demo")).FullName;
        PageWriter.WritePage(dir, groups, true, DateTime.Now);
    }
}
