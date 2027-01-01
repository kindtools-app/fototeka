# Kindtools Fototeka

A free Windows app to **browse, sort and back up your photos, offline**. Fototeka shows all your photo folders as one
timeline, finds photos by what is in them, cleans up duplicates, puts your trips on a map and copies new photos from
your phone.

Free, no ads, no account, no tracking. Your photos never leave your computer. By [Kindtools](https://kindtools-app.github.io) ·
[Support on Ko-fi](https://ko-fi.com/kindtools) · [Report a problem](https://github.com/kindtools-app/fototeka/issues)

| Photos | AI search |
|---|---|
| ![All photos by year and month](docs/1-photos.png) | ![Searching for "beach" with the built-in AI](docs/2-ai-search.png) |

| Duplicates | Map |
|---|---|
| ![Duplicates by folder, with a main folder whose photos stay](docs/4-duplicates.png) | ![Photos on a map, by GPS](docs/5-map.png) |

| Folders | Albums |
|---|---|
| ![Folder tree with one folder shown](docs/3-folders.png) | ![Albums, one of them takes in new photos by itself](docs/6-albums.png) |

The pictures in these screenshots are from [Pexels](https://www.pexels.com).

## Features

- **One timeline for all your folders.** Add folders in Settings (with their subfolders); photos and videos are grouped
  by year, month and day (EXIF date, or the file date). Tiles keep the photos' proportions or form a square grid.
  Each month (or year) has a header with a circle that selects all its photos; Ctrl+A selects everything shown.
  In the calendar, Ctrl+click or Shift+click shows several months or years at once (e.g. January 2014 and March 2020).
  A folder tree beside the calendar shows one folder or several at once.
- **AI search, offline.** Type what is in the photo ("mountains", "birthday cake", "sunset over water"), in any of the
  app's languages. The CLIP model (about 225 MB) is downloaded once, when you turn AI search on, from this repository's
  [models-1](https://github.com/kindtools-app/fototeka/releases/tag/models-1) release and checked against its SHA-256;
  then it indexes the photos in the background while the computer is idle, offline. Nothing is sent anywhere.
- **Duplicates and similar photos.** Exact copies, and series of near-identical shots. Removing goes to the Recycle Bin.
  **By folder** removes copies from the folders you pick; in a main folder, if you choose one, all photos stay.
- **Map and activity.** Photos with GPS on a map with a heatmap; a calendar of how many photos you took on each day.
- **Preview.** Full-screen viewer with photo info, rotation, motion photos and videos (HEIC, HEVC and phone videos work without extra codecs).
- **Slideshow.** Play the current view, favorites, an album or the selected photos in full screen, in order or shuffled,
  every 5, 10 or 15 seconds, with smooth cross-fades; videos can play in it too. Space pauses, ← → skip, ↑ ↓ change the video volume, Esc ends.
- **Favorites and albums.** ♥ favorites, a tab with albums of the photos you pick (nothing is copied, and an album finds its
  photos again after they are moved or renamed), and albums ✦ that take in new matching photos by themselves. A whole
  album can be copied to a folder with its name.
- **Back up your phone.** Fototeka notices a connected phone or camera and copies new photos into a folder you choose
  (copy or move), with a reminder if you haven't backed up for a while.
- **Languages:** English, Polish, German, French, Spanish and Italian. The Windows display language is used by default;
  Settings → Language switches immediately.
- **Updates** (exe): at every start and once a day an anonymous request to the GitHub releases API. A newer version shows a notice;
  nothing is downloaded until you click **Install and restart** in Settings → Updates, which downloads the release's exe,
  checks its SHA-256 against `SHA256SUMS.txt` and GitHub's digest, replaces the exe and restarts. You can turn the check
  off. The Microsoft Store version asks the Microsoft Store instead, just as often, and only opens its page there; the Store
  installs the update. In both, a golden bell on ⚙ shows that a new version is available. Details:
  [PRIVACY.md](PRIVACY.md).

Works on Windows 10 (1809+) and Windows 11, x64. Needs the WebView2 Runtime, which Windows normally has.

## Download

- **Microsoft Store:** [Kindtools Fototeka](https://apps.microsoft.com/detail/9PFL0DP0GBS6) (updates automatically).
- **GitHub:** `Fototeka.exe` from [Releases](https://github.com/kindtools-app/fototeka/releases). One file, no
  installation. Each release has `SHA256SUMS.txt` and a build attestation:
  `gh attestation verify Fototeka.exe --repo kindtools-app/fototeka`.

## Where your data lives

Fototeka never changes your photos unless you ask it to (rotate, move, delete to the Recycle Bin). Its own data
(settings, favorites, thumbnails, the AI index, map tiles, the log `fototeka.log`) is kept in:

- the `Dane` folder next to `Fototeka.exe`, when that folder can be written (portable use);
- otherwise `%LOCALAPPDATA%\Fototeka`;
- in the Microsoft Store version, the app's own data folder managed by Windows;
- `FOTOTEKA_DATA=<folder>` overrides all of the above (a separate test profile).

The only internet connections are the map tiles from OpenStreetMap, the one-time AI model download and the update
check. See [PRIVACY.md](PRIVACY.md).

## Building

.NET 10 SDK on Windows. The AI model files (`models/*.onnx`, ~225 MB) are not in git: the app downloads them at
run time (`AiModel.cs`). The tests that need them run only when they are in `models/`
(`gh release download models-1 --repo kindtools-app/fototeka --dir models`).

```powershell
git clone --recurse-submodules https://github.com/kindtools-app/fototeka
cd fototeka
dotnet test tests/Fototeka.Tests
cd src/Fototeka
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o ../../dist
```

The UI is a local web page (`src/Fototeka/wwwroot`) in a WebView2 window, served by a small server inside the app on
`127.0.0.1` only. Shared Kindtools code (update check and self-update) is in the
[kindtools-common](https://github.com/kindtools-app/kindtools-common) submodule. The Store package is built with
`packaging/build-msix.ps1`.

## License

The source is available to read and learn from under the [PolyForm Strict License 1.0.0](LICENSE), with an additional
permission to use the official builds for any purpose. Third-party components and their licenses:
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

© 2026 Kindtools
