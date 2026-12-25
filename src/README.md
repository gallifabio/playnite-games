# Technical documentation

Developer guide to the Library HTML Exporter extension. For installation and use, see the [main README](../README.md).

- [Overview](#overview)
- [Source layout](#source-layout)
- [Export pipeline](#export-pipeline)
- [Plugin lifecycle and threading](#plugin-lifecycle-and-threading)
- [Reading the library](#reading-the-library)
- [Grouping](#grouping)
- [Cover resolution](#cover-resolution)
- [Store links and descriptions](#store-links-and-descriptions)
- [Output files](#output-files)
- [The page](#the-page)
- [Git publishing](#git-publishing)
- [Settings](#settings)
- [Error handling](#error-handling)
- [Files on disk](#files-on-disk)
- [Building, testing and releasing](#building-testing-and-releasing)
- [Common changes](#common-changes)
- [Known limitations](#known-limitations)

## Overview

The extension is a Playnite `GenericPlugin` written in C# 8 for .NET Framework 4.6.2, the framework Playnite 10 runs on. It references `PlayniteSDK` 6.11.0 and nothing else at run time. JSON, HTTP and imaging use the framework itself, because Playnite loads all extensions in one process and extra dependencies can conflict with other versions of the same assembly.

| | |
|---|---|
| Plugin GUID | `8b0c1f5e-6f0b-4c57-9d1e-2a7f43c6e918` |
| Manifest ID | `LibraryHtmlExporter_Plugin` |

Neither may change: Playnite uses them to find the extension's settings and to recognise updates.

The code has two layers:

- **`Core/`** contains the export logic and does not depend on the Playnite SDK. It works on plain `GameEntry` and `GameGroup` objects, so it can be tested without Playnite.
- **The root folder** contains everything that touches Playnite: plugin class, settings, view and database access.

## Source layout

| File | Responsibility |
|---|---|
| `LibraryHtmlExporterPlugin.cs` | Entry point: menu, events, automatic export, orchestration in `ExportAsync` |
| `PlayniteLibraryReader.cs` | Converts Playnite games to `GameEntry`; asks other extensions for cover URLs |
| `ExporterSettings.cs` | Settings model, view model and validation |
| `ExporterSettingsView.xaml` | WPF settings view |
| `Core/GameEntry.cs` | Data classes `GameEntry` (one game on one store) and `GameGroup` (one card) |
| `Core/GameGrouper.cs` | Merges entries of the same game |
| `Core/CoverResolver.cs` | Finds and caches cover URLs |
| `Core/StoreLinks.cs` | Picks the store page of a game |
| `Core/DescriptionText.cs` | Converts HTML descriptions to short plain text |
| `Core/PageWriter.cs` | Writes the page, the details file and the thumbnails; also defines `ExportException` |
| `Core/GitPublisher.cs` | Commits and pushes the export |
| `template.html` | The page: HTML, CSS and JavaScript, embedded in the assembly as a resource |
| `extension.yaml` | Playnite manifest |

## Export pipeline

`LibraryHtmlExporterPlugin.ExportAsync` runs the same steps for manual and automatic exports:

```mermaid
flowchart TD
    A[Playnite database] -->|PlayniteLibraryReader.Read| B[GameEntry list]
    B -->|GameGrouper.Group| C[GameGroup list]
    C -->|CoverResolver.ResolveAsync| D[Groups with cover URLs]
    D -->|PageWriter.WriteThumbnails| E[Local thumbnails for groups without a URL]
    E -->|PageWriter.WritePage| F[index.html and details file]
    F -->|GitPublisher.Publish, if enabled| G[Commit and push]
```

Before reading the library, `PageWriter.EnsureReplaceable` checks that an existing page in the output folder was created by this extension.

The cover mode decides which steps run:

| `CoverMode` | Online lookup | Local thumbnails |
|---|---|---|
| `OnlineThenLocal` (default) | yes | only for groups without a URL |
| `OnlineOnly` | yes | no |
| `LocalOnly` | no | for every group with a cover |

`WriteThumbnails` is called in every mode, because it also deletes thumbnails that are no longer used.

## Plugin lifecycle and threading

**Automatic export.** Playnite raises `OnLibraryUpdated` after importing games and downloading their metadata. Other extensions, including the GeForce NOW one, handle the same event in no guaranteed order and may still be changing games. The export therefore waits until no `Games.ItemUpdated` event has arrived for 15 seconds (`quietPeriod`), for at most 5 minutes (`maxWait`).

A new library update cancels the pending automatic export and starts the wait again. Closing Playnite cancels any export through the `shutdown` token.

**Manual export.** It runs inside `Dialogs.ActivateGlobalProgress`, which shows a progress window that can be cancelled.

**Concurrency rules**

- `exportLock` allows one export at a time.
- `ExportAsync` works on a copy of the settings, so editing them during an export is safe.
- Automatic exports run on a background thread. Notifications go through `MainView.UIDispatcher`.
- Awaits use `ConfigureAwait(false)`: the manual export blocks on the task with `GetResult()`.

## Reading the library

`PlayniteLibraryReader` creates one `GameEntry` per game that has a name and, unless the setting says otherwise, is not hidden. Hidden games with the `[DH] Hidden` tag are always read: they are the other copies of a game, hidden by the DuplicateHider extension, and without them the page would miss their stores.

- **Store:** the game's source name; if missing, the name of its library plugin; otherwise `GameGrouper.NoStore`.
- **Steam ID:** `GameId` for games of the Steam library when it fits in 32 bits (larger values are mods and shortcuts), otherwise the first Steam store link of the game.
- **GeForce NOW:** set when the source or a feature of the game contains "GeForce NOW". The page shows it only if the plugin with ID `5f2dfd12-5f13-46fe-bcdd-64eb53ace26a` is loaded (`GeforceNowInstalled`), so stale data from a removed plugin is ignored.

## Grouping

`GameGrouper.Group` merges entries in two steps:

1. **By normalized title.** `NormalizeName` removes trademark symbols, accents, punctuation and spaces, lowercases the text and turns `&` into `and`. `+` is kept. Titles made only of symbols are left as they are.
2. **By year.** Within a title, dated entries are sorted by year. A new group starts when an entry is more than `MaxYearGap` years after the *first* entry of the current group, so distances cannot add up along a chain. Entries without a year join the oldest group.

For each group:

- The release year is the lowest one.
- "GeForce NOW" and "no store" are dropped from the store list when a real store is present.
- Title, genres and description come from the first entry that has them, with Steam entries first.

Every ordering is deterministic. This matters: an unchanged library must produce an identical page, or each export would create a commit.

## Cover resolution

Playnite downloads images into its database and does not keep their URL, so `CoverResolver` looks for one again. For each entry of a group, in order, until a URL is found:

1. The game's own cover, when Playnite stores a URL instead of a file. An HTTPS URL is used as it is, without a request. For an HTTP one, only its HTTPS version is tried, with the same cache as below. If that does not work, the entry has no cover: a warning is logged at each export and the other sources are not queried.
2. The cache.
3. Steam's CDN, `library_600x900.jpg`, if a Steam ID is known.
4. `PlayniteLibraryReader.FindCoverUrls`: the IGDB plugin, then the game's library plugin, then the other metadata plugins that offer covers.

The other candidates are normalized by `Optimize` (HTTPS, and a smaller size for IGDB images) and accepted only if the server answers with an image. The candidate list is lazy, so a source is queried only if the previous ones failed.

**Cache.** `covers.json` maps a game ID to:

| Field | Meaning |
|---|---|
| `CoverKey` | Playnite's cover path when the lookup was made. If the user changes the cover, the key differs and the lookup is repeated |
| `Url` | The URL, or `null` for "searched and not found" |
| `CheckedUtc` | When the lookup was made. "Not found" results are retried after 14 days |

**Rechecking.** With `RecheckCovers` enabled, each cached URL is requested again. Working links are kept; broken ones and "not found" results are looked up again.

**Network failures.** Timeouts, HTTP 5xx and 429 are not proof that a cover is missing, so they are never cached and a known URL is kept. After 5 failures in a row the resolver considers itself offline and uses only the cache for the rest of the export. Errors on the HTTPS version of an HTTP cover do not count, because a server without HTTPS fails in the same way.

**Limits.** At most 4 groups are resolved in parallel, and only one metadata extension is queried at a time because extensions are not guaranteed to be thread safe. The cache is saved every 100 groups and when the export ends or is cancelled.

## Store links and descriptions

**`StoreLinks.Find`** matches the store name against a table. Each row has a pattern for the store name, a pattern for valid product pages and a fallback URL. Steam links are built from the Steam ID. Other stores use the first game link that matches the product page pattern, then the fallback. The fallback is a search for the title, except for Amazon (Prime Gaming), Battle.net (Blizzard) and EA (Origin), where it is a general page of the store. Unknown stores return `null` and the page shows their name without a link.

**`DescriptionText.FromHtml`** removes scripts, styles and tags, turns block elements into lines and list items into bullets, and decodes entities. Text longer than 1200 characters is cut at the end of a sentence or line if possible, otherwise at a word.

## Output files

```
<output folder>/
├── index.html                    page, styles, script and the data needed by the grid
├── library-details-<hash>.js     genres, descriptions and store links
└── covers/                       thumbnails, only if needed
    └── <game id>-<hash of the cover key>.jpg
```

### Grid data

`index.html` contains a JSON object in `<script type="application/json" id="data">`. Names are short because they repeat for every game.

| Key | Type | Meaning |
|---|---|---|
| `gfn` | bool | GeForce NOW plugin available: show filter and badges |
| `games[].n` | string | Title |
| `games[].s` | string[] | Stores |
| `games[].y` | number, optional | Release year |
| `games[].g` | bool, optional | Available on GeForce NOW |
| `games[].c` | string, optional | Cover: a URL or a path relative to the page |

### Details

`library-details-<hash>.js` assigns an object to `window.libraryDetails`. Its keys are `title|year`, with nothing after the bar when the year is unknown.

| Key | Type | Meaning |
|---|---|---|
| `l` | (string \| null)[] | Store URLs, in the same order as `s` |
| `g` | string[] | Genres |
| `d` | string, optional | Description as plain text |

It is a script rather than JSON because browsers do not allow a page opened from disk to `fetch` a local file. Keys are used instead of positions so that a cached page never shows the details of the wrong game.

The name contains a hash of the content, so a new version can never be mistaken for a cached one. A query string is not enough: the GitHub Pages cache ignores it. The hash also means that an unchanged library changes no file, which a random name would not guarantee.

After writing a new page, `WritePage` keeps two details files: the current one and the one used by the previous page, which browsers and the CDN may still serve for about 10 minutes. Older ones are deleted. Version 1.4.0 used the fixed name `library-details.js`; it is cleaned up in the same way.

### Template placeholders

| Placeholder | Value |
|---|---|
| `{{HASH}}` | Hash of template, data and details. If the existing page has the same one, it is not rewritten |
| `{{DETAILS}}` | Name of the current details file |
| `{{DATE}}` | Export date |
| `{{DATA}}` | Grid data. Replaced last, so that titles containing a placeholder are left alone |

### Rules to keep

- **Marker.** The page and the details files contain `PageWriter.Marker`. It is how the extension recognises its own files; without it, the next export refuses to overwrite the page and leaves the details files alone.
- **Escaping.** `<` is written as `\u003c` in all JSON, so a title cannot close the script element.
- **Thumbnail names.** Only files that match the generated name pattern are ever deleted. Anything else in `covers` belongs to the user.

## The page

`template.html` is self-contained vanilla JavaScript: no framework, no build step, no external requests other than covers and the details file.

- **Rendering.** Cards are created 120 at a time as the user scrolls, driven by an `IntersectionObserver` on `#more`. Covers use `loading="lazy"`.
- **Filtering.** `apply()` is the only place that computes `view`, the filtered and sorted list. Call it after changing any filter.
- **Letters.** Anchors are `#letter-A` … `#letter-Z` and `#letter-0-9`. A target card may not exist yet, so `reach()` creates the missing cards before the browser follows the anchor. The bar is hidden when sorting by year.
- **Suggestions.** Results already in `view` are ranked: title starts with the text, a word starts with it, it appears elsewhere, only the separate words match.
- **Game card.** A native `<dialog>`. `loadDetails()` adds the details script on first use; after a failure, the next card opened tries again.
- **Covers.** The default cover is always drawn underneath, so it is visible while an image loads and when it fails.
- **Theme.** Follows `prefers-color-scheme` unless `localStorage['playnite-library-theme']` is `light` or `dark`. A small script in `<head>` applies it before the first paint.

Library data must reach the DOM only through `textContent`, `append` or attributes, never `innerHTML`. Store links are used only if they start with `http://` or `https://`.

## Git publishing

`GitPublisher` runs the `git` executable, so authentication is whatever the user has already configured. It works in a private clone in the extension's data folder and never touches the user's own working copies.

1. Create the clone if it is missing or points to another URL.
2. Choose the branch: the configured one, otherwise the remote's default, otherwise `main`.
3. If the branch exists remotely, fetch only its latest commit and reset the clone to it. Otherwise start again with an empty branch.
4. Check that the target files can be replaced, then copy the export.
5. Stage only the extension's own files. If nothing changed, stop.
6. Commit and push. It never forces: a rejected push is reported and the next export starts from the new remote state.

Each command has a 5-minute limit and is stopped if the export is cancelled. `GIT_TERMINAL_PROMPT=0` makes git fail instead of waiting for a password, and `LC_ALL=C` keeps its error messages in English.

`ValidateTarget` checks the URL, branch and folder when the settings are saved. It rejects values that git could read as options, folders outside the repository, and HTTPS URLs with anything before an `@`: a token there cannot be told apart from a user name.

## Settings

`ExporterSettings` holds the values and `ExporterSettingsViewModel` implements Playnite's `ISettings`. Values are stored as JSON by the SDK. Properties missing from an existing file keep their initial value, so new settings need a sensible default but no migration.

`BeginEdit` keeps a copy that `CancelEdit` restores. `Copy` lists every property by hand, so remember to add new ones to it.

## Error handling

- Throw `ExportException` for expected failures. Its message is shown to the user, so write it for them.
- Manual exports show errors in a dialog. Automatic exports always end with a Playnite notification: the result, which opens the page when clicked, or the error, which opens the settings. Each one replaces the previous one; `Notify` removes it first because Playnite ignores a notification whose ID is already listed.
- Failures are written to Playnite's extension log, `extensions.log`, together with the steps of an automatic export (update received, started, completed or cancelled) and the result of manual ones. If "Library updated" is missing, Playnite did not raise the event: at startup it updates the library only as often as its own settings say.
- A failing metadata extension is logged and skipped; it never stops the export.
- A cover file that is damaged, locked or not accessible is logged and skipped, and the page shows the default cover. Failing to write a thumbnail to the output folder still stops the export.

## Files on disk

Besides the output folder, the extension writes only to its data folder, `ExtensionsData\8b0c1f5e-6f0b-4c57-9d1e-2a7f43c6e918`. It is in `%APPDATA%\Playnite` for a normal installation and in the Playnite folder for a portable one.

| Path | Content | Safe to delete |
|---|---|---|
| `config.json` | Settings | Resets the settings |
| `covers.json` | Cover cache | Yes; the next export is slow |
| `repo\` | Private Git clone | Yes; it is created again |

## Building, testing and releasing

### Requirements

- .NET SDK 8 or later. The .NET Framework reference assemblies come from NuGet, so Visual Studio is not needed.
- Windows and `git` for the tests.
- Docker, optional, for the container build.

`nuget.config` restricts restores to nuget.org.

### Package

```powershell
dotnet build src -c Release -t:Pext
```

The `Pext` target builds the project and zips the assembly, manifest and icon into `dist/LibraryHtmlExporter_<version>.pext`. It fails if the versions in `extension.yaml` and the project file differ. The same target runs in the Linux container used by the `Dockerfile`, thanks to `EnableWindowsTargeting`.

### Debugging in Playnite

1. Run `dotnet build src -c Debug`.
2. In Playnite, open the settings, **For developers**, and add `src\bin\Debug` to the external extensions.
3. Restart Playnite and attach a debugger to its process.

The project sets `DebugType` to `none` to keep the package small. Add `-p:DebugType=full` to the build command to get symbols.

### Tests

The tests are a console program without a test framework; the exit code is 1 if any test fails.

```powershell
dotnet build tests/LibraryHtmlExporter.Tests.csproj -c Release
tests\bin\Release\LibraryHtmlExporter.Tests.exe
```

| Option | Effect |
|---|---|
| `--online` | Also checks real Steam covers and writes a sample page |
| `--keep <folder>` | Keeps the generated files, including `demo\index.html` (with `--online`) and `settings.png`, a picture of the settings view. Use a short path: Git object names can exceed the Windows path limit |

Git tests use local repositories only. Playnite interfaces are replaced by a small `RealProxy` stand-in, so Playnite is not required. The parts that need a running Playnite are not covered: most of `PlayniteLibraryReader`, menus and dialogs. Check those by hand. The automatic export is tested with a fake API and a shorter quiet period.

### Continuous integration

`.github/workflows/build.yml` runs on pushes to `main`, pull requests, version tags and on demand:

1. **test** on Windows, because the tests need .NET Framework and WPF.
2. **package** on Linux with Docker; the `.pext` is attached to the run.
3. **release**, only for tags: publishes a GitHub release with the package.

### Releasing

1. Set the same version in `extension.yaml` and `LibraryHtmlExporter.csproj`.
2. Commit and push to `main`.
3. Tag the commit with the version preceded by `v` and push the tag:

```powershell
git tag -a v1.5.0 -m "Library HTML Exporter 1.5.0"
git push origin v1.5.0
```

The pipeline stops if the tag does not match the manifest.

## Common changes

**Add a setting.** Add the property to `ExporterSettings` with a default, add it to `Copy`, validate it in `Validate` if needed, and add a control to the XAML view.

**Add a store.** Add a row to the table in `StoreLinks.cs` and an icon to `ICONS` in `template.html` (24×24 path from Simple Icons). Without an icon, the page shows the store name.

**Add a field to the page.** Fill it in `PlayniteLibraryReader.ToEntry`, carry it through `GameGrouper.ToGroup`, and write it in `PageWriter`. Put it in `PageGame` if the grid needs it, or in `PageDetail` if only the game card does, to keep the page light.

**Change the page.** Edit `template.html` only. To see the result, run the tests with `--online --keep <folder>` and open `demo\index.html`. Any change to the template updates the published page at the next export, even if the library is the same.

## Known limitations

- The extension and the page are in English only.
- Editions with different names are not merged.
- Changing a game's links in Playnite does not refresh its cached cover; changing the cover does.
- A wrong Steam link gives a wrong cover, because the Steam ID is used first.
- Descriptions and genres are in the language in which Playnite downloaded them. They cannot be read live from IGDB: its API rejects requests from browsers and needs secret credentials.
