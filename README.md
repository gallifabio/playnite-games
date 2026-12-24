# Library HTML Exporter for Playnite

Exports your [Playnite](https://playnite.link) library to a responsive web page that you can open from disk or publish on GitHub Pages. Handy for checking on your phone whether you already own a game before buying it again.

**[Live example](https://gallifabio.github.io/playnite-games/)** · **[Download the latest release](https://github.com/gallifabio/playnite-games/releases/latest)**

## Features

- Cover grid for desktop, tablet and phone, with title, release year, stores and GeForce NOW availability.
- The same game owned on several stores is shown once, with all its stores.
- Search with suggestions that match any part of the title, filters by store and GeForce NOW, sorting, and an A–Z bar.
- Click a cover to see genres, description and links to the game on each store.
- Light and dark themes: the page follows the device until you choose one with the button.
- Covers are linked from Steam, IGDB and other sources instead of being copied, so the export stays small.
- Manual export, or automatic export after each library update.
- Optional commit and push to a Git repository after each export.

The extension settings, its messages and the exported page are currently in Italian. This guide gives the Italian labels where you need them.

## Installation

Requires Playnite 10 on Windows.

1. Download the `.pext` file from the [latest release](https://github.com/gallifabio/playnite-games/releases/latest).
2. Open it, or drag it onto the Playnite window.
3. Restart Playnite.

To update, install the newer `.pext` the same way. Your settings are kept.

## Usage

1. Open **Extensions → Library HTML Exporter → Impostazioni** (Settings) from the Playnite main menu.
2. Choose the export folder and save.
3. Run **Extensions → Library HTML Exporter → Esporta ora** (Export now).
4. Open the result with **Apri la pagina esportata** (Open the exported page).

The first export can take a while because it looks up a cover for every game. Results are cached, so later exports are much faster.

### Settings

| Setting | Italian label | Default | Notes |
|---|---|---|---|
| Export folder | Cartella di esportazione | empty | Required |
| When to export | Quando esportare | manual | Automatic mode runs after a library update, once the database has been quiet for 15 seconds, so that other extensions can finish. The result is shown in the Playnite notifications, even when nothing has changed |
| Covers | Copertine | online links, local thumbnail if missing | Can also use only links or only local thumbnails |
| Check cover links | Ricontrolla i link delle copertine… | off | Checks every link at each export and replaces the broken ones. Slower |
| Hidden games | Includi i giochi nascosti | off | |
| Descriptions | Esporta le descrizioni dei giochi | on | Saved in a separate file that is downloaded only when a card is opened |
| Year difference | Unisci i titoli uguali… | 3 | Games with the same title are merged only if their release years are this close |
| Commit and push | Esegui commit e push… | off | See below |

## Publishing on GitHub Pages

You need `git` in the system `PATH`, with your name, email and credentials already configured. The extension cannot answer password prompts. Check with:

```powershell
git config --global user.name
git config --global user.email
ssh -T git@github.com
```

The name and email appear in the public history. GitHub offers a [noreply address](https://docs.github.com/en/account-and-profile/setting-up-and-managing-your-personal-account-on-github/managing-email-preferences/setting-your-commit-email-address) if you prefer not to show yours.

1. In the extension settings, enable **Esegui commit e push dopo ogni esportazione** and enter the repository URL (HTTPS or SSH), without user name, password or token.
2. Set the branch. If the repository also contains other files, use a separate branch such as `gh-pages`; the extension creates it if needed. If left empty, the default branch is used.
3. Leave the folder empty to publish in the root of the branch, or enter one, for example `docs`.
4. Export once.
5. On GitHub, open **Settings → Pages**, choose **Deploy from a branch**, and select the same branch and folder.

A commit is created only when something has changed. The extension never force-pushes, and it stops instead of overwriting an `index.html` that it did not create.

> [!NOTE]
> On a public repository, anyone can see the list of your games.

## Good to know

- **Merging.** Titles are compared ignoring case, accents, punctuation and symbols. Different editions, such as "Control" and "Control Ultimate Edition", stay separate.
- **GeForce NOW.** Availability comes from the "NVIDIA GeForce NOW" feature set by the [NVIDIA GeForce NOW Enabler](https://github.com/darklinkpower/PlaynitePlugin-NVIDIAGeForceNowEnabler) extension. Without that extension, the badge and filter are not shown.
- **Covers.** Playnite does not keep the original address of its images, so the extension searches for one. The result can differ from the cover you chose in Playnite. To always use yours, select "Solo miniature locali" (local thumbnails only). If the cover is saved in Playnite as an `http://` link, its `https://` version is used when it works; otherwise the page shows the default cover.
- **Store links.** They come from the links saved in Playnite. When the right one is missing, the icon opens a search on that store, or a general page of the store for those without a search link: Amazon (Prime Gaming), Battle.net (Blizzard) and EA (Origin).
- **Moving the page.** Copy `index.html` together with the `library-details-….js` files and, if present, the `covers` folder.

## Development

Technical documentation: **[src/README.md](src/README.md)**.

Build the package in a Linux container (output in `dist/`):

```powershell
docker build --output dist .
```

Build and run the tests (Windows only):

```powershell
dotnet build tests/LibraryHtmlExporter.Tests.csproj -c Release
tests\bin\Release\LibraryHtmlExporter.Tests.exe
```

## Credits

Store icons from [Simple Icons](https://simpleicons.org) (CC0). All trademarks belong to their respective owners. This project is not affiliated with Playnite, NVIDIA or any store.

## License

[MIT](LICENSE). The license covers the code of this project, not game covers, descriptions or store trademarks.
