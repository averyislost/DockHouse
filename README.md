# DockHouse

Your music library, your CDs, and your iPod, all in one place. DockHouse is a free, open-source music player for Windows, with a layout that feels familiar, and easy to use. 

**Early version (0.8).** It currently does nearly everything planned for the full release, but it has not gone through large-scale user testing. 

![The Music view: Cover Flow above the songs of the chosen album](screenshots/cover-flow.png)

## Features of DockHouse

- **Library**: add your personal music folders (nothing is moved or copied into the application). DockHouse reads MP3, AAC/M4A, ALAC, FLAC, WAV, AIFF, Ogg, Opus and WMA. DockHouse will keep watching the folders you add for any changes. DockHouse has been built to support large music libraries.
- **Views**: Cover Flow and pages for Artists, Albums, Genres and Recently Added, in light or dark mode, with a choice of accent colors.
- **Playback**: gapless or crossfade, Up Next, shuffle and repeat, volume levelling, a 10-band equalizer, a sleep timer, a mini player and a full-screen nautical-inspired porthole visualizer. Works with media keys and Windows' own media controls.
- **Lyrics**: shown beside Up Next, with the line being sung highlighted when the lyrics have times. DockHouse uses the lyrics in your music files, or looks them up on [LRCLIB](https://lrclib.net) and saves them into the files. You can edit them, and they go to your iPod with the next sync.
- **Playlists**: standard, and smart playlists with your own rules. You can also describe a playlist in plain text ("an hour of jazz and folk, 4 stars or more") and DockHouse makes the rules. Works best if your library has "Genre" filled out in song details. Playlists can also be opened from and saved to playlist files (M3U).
- **Get Info**: edit the details and cover of one song or hundreds at once, with undo capability.
- **Library Checkup** finds missing covers, missing lyrics, gaps in albums and duplicates for bulk editing, and can look up missing details and covers on MusicBrainz for you to review. It can also move featured artists into song names, so your artist lists stay tidy. Eases large library cleanup. 
- **CDs**: play or import CDs as FLAC, ALAC, AAC or MP3. Names and covers are looked up, and songs are checked against the CUETools Database for accuracy. 
- **iPod**: sync your whole library or only what you choose, with a preview before anything changes. Play counts and ratings sync back and forth, songs the iPod can't play are converted, and music can be copied back to the PC.
  - **Library too big for your iPod?** DockHouse fills it for you: half with your most played songs, and half with a random mix that changes with every sync.
  - **Repairs while syncing**: songs and covers that went missing from the iPod are sent again, and cover pictures no song uses are cleared out.
  - **Looking after the iPod**: rename it, set up a freshly restored one, or erase it and start over.
- **Podcasts and audiobooks**, have their own section in the application. Podcasts have a browser feature with search functionality. Both are capable of syncing with iPods. 

## Screenshots

The artists, albums and covers in these pictures are made up.

| Albums, in dark mode | Syncing an iPod |
|---|---|
| ![The Albums page in dark mode, with Up Next at the side](screenshots/albums-dark.png) | ![The sync page of an iPod classic](screenshots/ipod-sync.png) |

| The porthole visualizer | Describing a playlist |
|---|---|
| ![A ship's porthole with a sea that moves to the music](screenshots/porthole.png) | ![A playlist described in words, turned into rules](screenshots/describe-a-playlist.png) |

The mini player:

![The mini player: playback buttons, volume and the song that is playing](screenshots/mini-player.png)

## Currently supported iPods

iPod syncing in DockHouse is ported from [iOpenPod](https://github.com/TheRealSavi/iOpenPod) and builds on its developers' extensive work. In DockHouse, it has been successfully tested on the iPod classic 6th and 7th generation only. It is switched on for every other iPod DockHouse recognises except the 1st and 2nd generation, but **other iPods are untested**, and the iPod nano 5th to 7th generation carries the most risk because syncing it is more complex.

DockHouse backs up the iPod's song list before every sync. That backup holds no music, but it does hold the list of music on the iPod and its playlists.

## Installing it

You need 64-bit Windows 10 (version 1809) or later.

1. Download **DockHouse-Setup-x.y.z.exe** from [the latest release](https://github.com/averyislost/DockHouse/releases/latest) and run it. Everything DockHouse needs is included.
2. Windows may say it protected your PC, because the installer isn't signed yet. Choose **More info**, then **Run anyway**. To check that you have the real file, compare the result of `Get-FileHash .\DockHouse-Setup-x.y.z.exe` in PowerShell with `SHA256SUMS.txt` on the release page.

To update, run the newer installer. Your library and settings are kept. They are also kept when you uninstall DockHouse, unless you choose to delete them.

## Building it yourself

1. Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (free, from Microsoft; choose Windows x64). You don't need Visual Studio.
2. Download this project (**Code ▸ Download ZIP**) and unzip it somewhere permanent.
3. Double-click `build.cmd`. It downloads a few packages, builds the app, adds a desktop shortcut and starts DockHouse.

**ffmpeg comes with the installer, but not with the source code.** If you build DockHouse yourself, importing CDs and converting songs for the iPod need it; everything else works without it. To make it, see `tools/ffmpeg/build-ffmpeg.sh` and `build-ffmpeg.cmd` (needs [MSYS2](https://www.msys2.org)), then run `build.cmd` again.

If the build fails, `build-log.txt` opens by itself. To update, replace the files and run `build.cmd` again: your library and settings are kept.

## Your data and privacy

Your library and settings stay on your PC, in your own Windows user folder. There is no account and no tracking. DockHouse goes online to look up a CD you put in, when you look up album details, a cover, an artist photo, lyrics or a podcast, and to check and download the shows you subscribe to. Once a week it asks GitHub whether there is a newer version (**Help ▸ Check for Updates Every Week** turns this off). [NOTICE.md](NOTICE.md) lists every service and what is sent.

## Known limits

- If you build DockHouse yourself instead of using the installer, Windows' volume pop-up may call it "Unknown app".
- Many MP3 files have a small gap at the start and end, so a tiny pause can remain between them. AAC, ALAC and FLAC play truly gapless.

## For developers

| Project | Role |
|---|---|
| `src/DockHouse.Core` | Library, scanning, tags, search and sorting, smart playlists, conversion |
| `src/DockHouse.Playback` | Sound output, gapless playback, equalizer, visualizer data |
| `src/DockHouse.Cd` | Reading audio CDs |
| `src/DockHouse.IPod` | Reading and writing iPod databases (ported from iOpenPod) |
| `src/DockHouse.Presentation` | Everything the screens do, without the drawing |
| `src/DockHouse.App` | The WPF app |
| `tests/DockHouse.SelfTest` | The checks: `dotnet run --project tests/DockHouse.SelfTest -- --ipod` needs no media files |

## What's next

- Importing ratings, play counts and playlists from MediaMonkey and iTunes
- Looking up missing or messy song details

## Support DockHouse

DockHouse is free for everyone, and it will stay that way. Every feature is included, with nothing locked and no ads. If you enjoy it and would like to help, you can [leave a tip on Ko-fi](https://ko-fi.com/averyislost). Donations are completely optional and don't unlock anything.

## Licence and credits

DockHouse is free software under the [GNU GPL, version 3 or later](LICENSE), with no warranty. Its iPod support is ported from [iOpenPod](https://github.com/TheRealSavi/iOpenPod). Album and artist information comes from [MusicBrainz](https://musicbrainz.org) ([support them](https://metabrainz.org/donate)). All credits are in [NOTICE.md](NOTICE.md).

DockHouse is not affiliated with or endorsed by Apple. iPod and iTunes are trademarks of Apple Inc.
