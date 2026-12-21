# CloudSave

*[Leer en español](README.md)*

**Your game saves, on all your PCs.** CloudSave keeps your game saves in your own Google Drive and
in sync across all your computers, on Windows, Linux or macOS. Play on one computer, close the game, open it
on another and carry on where you left off.

![CloudSave library with several synced games](docs/img/en/library.png)

🌐 [Website](https://musbeldeveloper.github.io/CloudSave/) ·
⬇️ [Download](https://github.com/MusbelDeveloper/CloudSave/releases/latest) ·
🔒 [Privacy](https://musbeldeveloper.github.io/CloudSave/privacidad.html)

CloudSave is available in English, Spanish and Japanese. It uses your system's language; you can change it in
Settings → “Language”.

## What it does

- **Copies your saves to Google Drive**, into a `CloudSave` folder in your own account. There are no
  servers in between: your saves go from your PC to your Drive.
- **Keeps them the same on all your PCs.** If you play on your desktop and then on your laptop, the
  laptop downloads the newest save.
- **Works across Windows, Linux and macOS**, including Windows games you play on Linux with Proton or Wine.
- **Finds your emulators' saves**, from Super Nintendo to PS4, and syncs each game separately, even if
  the emulator keeps everything in the same folder.
- **A backlog with achievements**: hours played, hours left and RetroAchievements for your main game,
  which won't let you move on until you beat it.
- **Works with any game**: all it needs is the folder where the game keeps its saves. It's most useful
  for games without cloud saves, from GOG or other stores, emulators or modded games.
- **Keeps backups**: the last 5 versions of each game in Drive, and a copy on your PC before anything
  is overwritten.
- **Can run on its own in the background**: it uploads your saves when you close the game, without
  opening CloudSave.

## Install

Download the latest version from [Releases](https://github.com/MusbelDeveloper/CloudSave/releases/latest).
Nothing else needs to be installed.

**Windows 10 or 11 (64-bit):** download `CloudSave-…-Setup.exe` and open it. It doesn't need
administrator rights. If Windows shows “Windows protected your PC”, click “More info” →
“Run anyway”; it appears because the installer isn't signed yet.

**Linux (x86-64):** download `CloudSave-…-x86_64.AppImage`, make it executable and open it:

```sh
chmod +x CloudSave-*.AppImage
./CloudSave-*.AppImage
```

You can also do it from your file manager (Properties → Allow executing as a program). To have it in
your applications menu, you can use [Gear Lever](https://flathub.org/apps/it.mijorus.gearlever).

**macOS 11 or later:** download `CloudSave-…-macos-arm64.zip` (Apple Silicon) or
`CloudSave-…-macos-x64.zip` (Intel), unzip it and move `CloudSave.app` to Applications. macOS will block it the
first time, because it isn't signed by Apple: after trying to open it, go to System Settings → “Privacy &
Security” → “Open Anyway” (on macOS 14 or earlier, right-click → “Open” works too). For a brand-new release,
it may take a little longer to appear than the others.

## Getting started

1. **Connect Google Drive.** Click “Connect Drive” and choose your account in the browser. If the
   browser doesn't open, CloudSave shows a notice with “Open again” and “Copy link”.
2. **Add a game.** Click “Add game” and type its name: CloudSave suggests games with their cover and,
   for most of them, **finds the folder where it keeps its saves on its own** (also for Windows games
   on Linux with Proton). Check it; if it isn't found, see
   [how to find it](#where-does-my-game-keep-its-saves).

   ![Adding a game: CloudSave suggests names with their cover](docs/img/en/add-game.png)

3. **Sync.** Click “Sync all” or each game's sync button.

### On your other PCs

Install CloudSave and connect it **to the same Google account**. The library will show “You have
games in Google Drive that are not on this PC”, with a button for each game. Click one, check the save
folder and save: CloudSave downloads its saves.

If the other PC runs the same system, CloudSave suggests the folder it uses there. If not (for example,
the same game on Windows and on Linux with Proton), choose this computer's folder: it can be different
on each PC.

## How it syncs

Every time you sync, CloudSave compares your saves with the latest copy in Drive:

- **They only changed on this PC:** it uploads them.
- **They only changed in the cloud** (you played on another PC): it downloads them.
- **They changed in both places:** it asks you which ones to keep. It never decides for you.

Whichever you choose, the other one isn't lost. Before overwriting your saves, CloudSave keeps a copy
of the ones on your PC. And Drive keeps the last 5 versions of each game.

Each game's menu (right click) also has:

- **“Previous versions…”:** the copies kept in Drive, with their date and the PC that uploaded them.
  When you restore one it becomes the newest, so your other PCs get it too.
- **“Restore from the cloud…”:** replaces this PC's saves with the latest copy in Drive.
- **“Upload now (force)”:** uploads this PC's saves even if Drive has something newer.

The copies CloudSave keeps on your PC before overwriting anything are in Settings → “Open local
backups”. They are `.zip` files: to get one back, unzip it into the save folder with the game closed.

### In the background

With **Settings → “Sync in the background”**, CloudSave keeps working with its window closed and
starts on its own when you log in:

- It uploads your saves a minute after they stop changing, usually when you close the game.
- Every 15 minutes it checks for new saves from your other PCs.
- If there's a conflict it does nothing: you'll see it marked in the library so you can decide.

### Emulators (Super Nintendo to PS4)

Click **“Emulators”** in the library: CloudSave looks on your PC for the saves of RetroArch, PCSX2,
DuckStation, Dolphin, PPSSPP, RPCS3, Vita3K, shadPS4, Citra, Cemu and Ryujinx, with their covers, and
lets you tick the games you want to keep in the cloud. **Each game syncs separately**, even if the
emulator keeps everything in the same folder: CloudSave only touches that game's files (the game's
“Game files” field, e.g. `Mcd001.ps2` or `Super Metroid (USA).*`) and never deletes other games' files.

**Update CloudSave on all your PCs first.** Version 0.4.0 and earlier can't tell apart games that share
a folder: if you download an emulator game on one of those PCs, they would replace the whole folder and
remove the other games' saves (a copy would be kept in “Open local backups”).

**Manual sync.** For memory cards (PCSX2, DuckStation…) CloudSave suggests “Sync manually”, because the
emulator rewrites them while you play. The background service leaves them alone: when the card's date
changes, the game is marked “Changes not synced” and you click “Sync” when you finish your session. You
can choose this mode for any game (Edit → “Sync”).

**Your own configuration.** In Settings → Emulators, “Edit my configuration” creates `emulators.json`
in your settings folder. It's added to CloudSave's: you can add emulators, change their folders, remove
them (`"disabled": true`) or use only yours (`"useDefaults": false`). You can keep it in your own
repository and point to it with the `CLOUDSAVE_Emulators__ConfigFile` environment variable. CloudSave
checks it when loading it (full paths only, no `..`, size limits); if it has an error, it tells you and
carries on with its own.

```jsonc
{
  "version": 1,
  "emulators": [
    {
      "id": "pcsx2",              // same id: replaces CloudSave's
      "name": "PCSX2 (my folder)",
      "platform": "ps2",
      "paths": { "linux": ["~/Games/PCSX2/memcards"], "windows": ["D:/PCSX2/memcards"] },
      "layout": "files",
      "include": ["*.ps2"],
      "manualByDefault": true
    }
  ],
  "titles": { "SLUS-21386": "Tales of the Abyss" }
}
```

You can see CloudSave's full configuration, with every field commented, in Settings → Emulators →
“View CloudSave's configuration”.

## Backlog

The **“Backlog”** page turns your to-play list into a game:

- **The first game is your main game** and the rest stay **locked** until you beat it. Once started,
  the main game can't be moved or removed.
- **Hours played and hours left.** Use the timer (“Start playing”) or, with the game's serial (e.g.
  `SLUS-21386`), CloudSave reads the hours PCSX2 and DuckStation keep track of. The length comes from
  IGDB, or you set your own.
- **RetroAchievements** for your main game: enter your username and web API key in Settings →
  RetroAchievements. When RetroAchievements says you've beaten it, CloudSave marks it as beaten and
  unlocks the next one. The key is stored only on your PC, readable only by you.
- **Levels and XP**: 1000 XP per beaten game, plus 10 XP for each hour you played it and your achievement points.

The backlog is saved in `backlog.json`, in your settings folder (or wherever
`CLOUDSAVE_Backlog__File` says).

## Look and feel

CloudSave has an early-2000s street style: bright colours, thick sticker-like outlines, graffiti
lettering and animations (pages slide in, covers twist when you hover them, warnings that need you
bounce).

- **Day and night in one click:** the “Night mode” / “Day mode” button in the sidebar switches the theme
  straight away. Until you use it, CloudSave follows your system theme; you can also choose it in
  Settings → “Appearance”.
- **Memory card:** at the bottom of the sidebar there's a card with a little screen that shows, every
  8 seconds, how many saves are synced, your main backlog game with its hours, and a clock. Click the
  screen or press **A** (next) or **B** (previous) to change screens. The light turns green and blinks
  when everything is synced.

## Where does my game keep its saves?

Every game keeps its saves somewhere different. When you add a game, CloudSave looks up its folder in
the [Ludusavi manifest](https://github.com/mtkennerly/ludusavi-manifest), built from
[PCGamingWiki](https://www.pcgamingwiki.com/) data: if the folder already exists on your PC it fills it
in, and if not it tells you where it usually is. If the game isn't listed, look it up on PCGamingWiki
and check the **“Save game data location”** section.

The most common places:

| System | Usual folders |
|---|---|
| Windows | `%USERPROFILE%\Saved Games\…`, `%USERPROFILE%\Documents\My Games\…`, `%APPDATA%\…`, `%LOCALAPPDATA%\…`, `%USERPROFILE%\AppData\LocalLow\…` |
| Linux (native games) | `~/.local/share/…`, `~/.config/…`, `~/.config/unity3d/…` |
| Linux (Steam with Proton) | `~/.local/share/Steam/steamapps/compatdata/<AppID>/pfx/drive_c/users/steamuser/…` and, inside it, the same path as on Windows (`AppData/Roaming`, `Documents`, …) |

- Steam's `<AppID>` is the number in the game's store page address.
- With Steam installed as a Flatpak, the path starts with `~/.var/app/com.valvesoftware.Steam/.local/share/Steam`.
- You can type `~` for your home folder and variables such as `%APPDATA%`.

**Choose that game's folder, not a general one.** When downloading, CloudSave replaces everything in
that folder with the copy from the cloud. That's why it doesn't let you choose folders such as your
home folder, Documents or a whole Wine prefix.

## Tips

- **Close the game before syncing.** If you sync with the game open, it may save halfway through the
  copy or overwrite the save you just downloaded.
- **Don't play the same game on two PCs at once.** You'd get a conflict and would have to choose one of
  the two saves.
- **If the game already has cloud saves** (Steam Cloud, for example), you don't need to add it to
  CloudSave. If you use both at once, they may each try to restore a different save.

## Privacy

- CloudSave can only see the files it creates itself in your Drive. It can't see the rest of your files.
- Your saves only go to your Google account. Nobody else gets them, not even CloudSave's author.
- Your Google session is stored on your PC and only your user can read it.
- When it opens, CloudSave checks GitHub for a new version and tells you. It only downloads and
  installs it if you confirm (on Mac it opens the download page), and you can turn the notice off in
  Settings → “New versions”.
- To find save folders, it downloads Ludusavi's public list from GitHub (at most once a week). The
  lookup happens on your PC: the game's name is not sent.
- Only if you enter your RetroAchievements account, CloudSave sends it your username, your web API key
  and the game's number to read your achievements. The key is stored on your PC and only your user can
  read it.
- To revoke its access: Settings → “Sign out”, or from
  [your Google account's permissions](https://myaccount.google.com/permissions).

More details in the [privacy policy](https://musbeldeveloper.github.io/CloudSave/privacidad.html) (in Spanish).
How releases are built and signed: [Code signing policy](https://musbeldeveloper.github.io/CloudSave/firma.html).

## Troubleshooting

**The browser doesn't open when connecting Drive.** Use “Copy link” in the notice and paste it into
your browser.

**“The save folder belongs to another system”.** That game was added with a Windows path and you're on
Linux, or the other way round. Edit the game and choose its folder on this PC.

**“It is a general folder, not a game's”.** You chose a folder that holds much more than saves. Choose
the game's own subfolder.

**No covers or suggestions.** They come from [IGDB](https://www.igdb.com/). If IGDB doesn't answer,
you can type the name yourself and syncing works the same.

**The AppImage doesn't open on Linux.** Try opening it from a terminal to see the error. If it says
FUSE is missing, open it with `./CloudSave-*.AppImage --appimage-extract-and-run`.

**See what the background service is doing.** On Linux: `journalctl --user -u cloudsave -f`.
On Windows: `%LOCALAPPDATA%\CloudSave\worker.log`.

Something else? [Open an issue](https://github.com/MusbelDeveloper/CloudSave/issues).

## Uninstall

1. In Settings, turn off “Sync in the background”.
2. **Windows:** Settings → Apps → CloudSave → Uninstall.
   **Linux:** delete the `.AppImage` file.
   **macOS:** delete `CloudSave.app` from Applications.
3. If you also want to delete your data from this PC:

   | | Linux | Windows | macOS |
   |---|---|---|---|
   | Settings and session | `~/.config/CloudSave` | `%APPDATA%\CloudSave` | `~/Library/Application Support/CloudSave` |
   | Game list and local backups | `~/.local/share/CloudSave` | `%LOCALAPPDATA%\CloudSave` | `~/Library/Application Support/CloudSave` |
   | Covers | `~/.cache/CloudSave` | `%LOCALAPPDATA%\CloudSave\cache` | `~/.cache/CloudSave` |

Your saves in Google Drive stay in the `CloudSave` folder until you delete it.

## For developers

How to build it, the code structure and how to publish a release (in Spanish): [DESARROLLO.md](DESARROLLO.md).

## License

CloudSave is free software under the [MIT](LICENSE) license: you can use, copy, modify and distribute
it, also in other projects, as long as you keep the copyright notice and the license.

The bundled fonts have their own free licences, next to them in `src/CloudSave.Desktop/Assets/Fonts`:
Permanent Marker (Apache 2.0), Bungee and VT323 (SIL OFL 1.1). The icons are adapted from
[Lucide](https://lucide.dev) (ISC).
