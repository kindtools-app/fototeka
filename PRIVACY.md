# Kindtools Fototeka – Privacy Policy

Last updated: 22 December 2026

Kindtools Fototeka is a photo viewer for Windows by Kindtools. It does not collect, store or send any personal data
to Kindtools or anyone else. There are no accounts, no cloud, no ads, no analytics and no telemetry.

## What stays on your computer

Fototeka reads the photos and videos in the folders you add, and on the phones, memory cards and cameras you
connect for a backup. To show them quickly it keeps, on your computer only:

- **the list of your folders and settings** (language, view options, backup setups for your devices, reminder);
- **a catalogue of your photos**: file paths, dates, camera model, size, and GPS position when the photo has one;
- **thumbnails** and **map tiles** already shown, so they don't have to be made or loaded again;
- **an AI search index**: for each photo a list of numbers describing what is in it, computed on your computer by a
  model on your computer. Your photos and your search words are never sent anywhere;
- **favourites, albums, duplicate checks** and a list of files already copied from each device;
- **a log file** (`fototeka.log`) with technical messages, used only to diagnose problems. It may contain folder and
  file names and the names of your devices. It is never sent anywhere.

All of this is kept in one folder:

- the version from GitHub (exe): a `Dane` folder next to `Fototeka.exe`, or `%LOCALAPPDATA%\Fototeka` when the
  program's folder can't be written;
- the Microsoft Store version: the app's own data folder managed by Windows. Uninstalling the app removes it.

Fototeka changes your files only when you ask it to: rotating a photo, moving or copying files, sending files to the
Recycle Bin, and copying (or, when you choose **Move**, moving) photos from a connected device.

**The backup reminder**, when it is on, adds a task to the Windows Task Scheduler for your user account. Once a day
the task starts Fototeka briefly to check whether a device's last backup is older than the number of days you set.
You can turn it off in the Devices window.

## Internet connections: the map, the AI model and the update check

The **Map** view shows a map. Its background tiles are downloaded from OpenStreetMap
(`tile.openstreetmap.org`) when you open the map. Like any web request, OpenStreetMap sees your IP address and which
map tiles are requested, which shows the area you are looking at, often the places where your photos were taken.
Your photos and their exact positions are not sent. Tiles already loaded are reused from your computer. OpenStreetMap's
handling of this is described in its privacy policy: <https://osmfoundation.org/wiki/Privacy_Policy>.

**AI model download.** The AI search needs a model (about 225 MB) that is not part of the app. Fototeka downloads it
only when you agree (the first time you turn on AI search, or in **Settings → AI search**), once, from the app's own
release on GitHub (`github.com/kindtools-app/fototeka/releases/download/models-1/`), as anonymous requests: GitHub sees
your IP address and the app's name and version, nothing else. Each file is checked against the SHA-256 written in the
app before it is used. You can delete the model in Settings.

**Update check.** The version downloaded from GitHub (exe) checks for a newer version **at every start and
once a day** while it stays open. Each time it sends one anonymous request to the GitHub API
(`api.github.com/repos/kindtools-app/fototeka/releases/latest`) and reads the version number of the latest release. The request contains nothing about you or your photos; like any web request,
GitHub sees your IP address and the app's name and version (for example `Fototeka/1.0.0`). GitHub's handling of this
is described in the
[GitHub Privacy Statement](https://docs.github.com/site-policy/privacy-policies/github-general-privacy-statement).

If a newer version exists, the app shows a notice. Nothing is downloaded or installed until you click **Install and
restart** in Settings. Then the app downloads the new exe and its checksum file (`SHA256SUMS.txt`) from the app's own
release on GitHub, again as anonymous requests, checks that the exe is exactly the published file (SHA-256) before
replacing itself, and restarts. You can turn the check off in **Settings → Updates → Check for updates automatically**.

The Microsoft Store version asks the Microsoft Store on your PC (a Windows function) whether there is a newer version:
at every start and once a day while the app stays open. Fototeka sends nothing about you or your photos;
Microsoft handles this request like any other from the Store
([Microsoft Privacy Statement](https://privacy.microsoft.com/privacystatement)). If there is one, the app shows a bell on
the Settings button; **Yes, open the Store** opens Fototeka's page in the Store. The same switch turns this check off.

The app's window is drawn by Microsoft Edge WebView2, a part of Windows. Fototeka shows only its own page from your
computer in it and does not let it open other web addresses. WebView2's own diagnostic data, if any, is handled
under your Windows privacy settings and Microsoft's privacy statement.

## Links

Links in the app (Ko-fi, the Kindtools website) open in your web browser. What those sites collect is covered by their
own privacy policies.

## Children

The app collects no data from anyone, including children.

## Changes and contact

Changes to this policy are published with new versions of the app and on GitHub. Questions:
<https://github.com/kindtools-app/fototeka/issues>.
