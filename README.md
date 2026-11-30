# Playnite Library Achievements

A Windows desktop extension for [Playnite](https://playnite.link/) that brings achievement progress into the game library. It reads Steam achievement data and supported local achievement files, shows achievement details in Playnite, and adds library-wide completion statistics.

## Features

- Achievement list on a game's overview, with icons, unlock state, unlock times, and search.
- Steam achievement progress from local Steam stats caches, with Steam Community fallback when available.
- Non-Steam game linking by Steam app ID, plus local achievement sources used by Goldberg/GSE, OnlineFix, SmartSteamEmu, and Achievement Watcher.
- Playnite notifications for supported local unlock-file sources while a non-Steam game is running.
- Global statistics for unlocked achievements, completion average, perfect games, and games closest to full completion.
- Import and export of achievement history backups.

## Screenshots

![Achievement list showing unlocked icons](docs/images/ach_prev.png)
![Achievement statistics](docs/images/stats_prev.png)

## Requirements

- Windows 10 or 11.
- Playnite Desktop. This extension targets the Playnite 10.66 desktop UI and may need updates if Playnite changes its internal statistics or overview controls.
- Steam for Steam library data and Steam Community fallback. Non-Steam games need a linked Steam app ID and a supported local achievement source.

## Install

1. Open the latest [GitHub Release](../../releases/latest) and download the `.pext` package.
2. In Playnite, open **Add-ons** and install the extension from the downloaded package.
3. Restart Playnite if the extension manager requests it.

To show achievements for a manually added non-Steam game, right-click the game, choose **Achievement settings → Link Steam app ID...**, and enter the app ID from its Steam store URL. Open that game's context menu and choose **Achievements** to view its records.

The **Statistics** page includes separate overview, perfect-games, and closest-to-100% cards. The main Playnite menu also has achievement-history import and export commands.

## Achievement popups

The extension watches supported local files for non-Steam games. Steam-native unlocks are read from Steam data and appear in the extension's game and statistics views; this extension does not currently provide popups for native Steam unlock events. Popup delivery also depends on the game's local achievement source writing one of the supported files.

## Data and network use

- Achievement history and manual app-ID links are stored locally in Playnite's extension-data directory. They are not sent to this project's authors. Use the extension's export command to make a backup.
- The extension reads local Steam stats, Achievement Watcher cache files, and supported emulator/launcher achievement files.
- When metadata is missing, it may request public achievement metadata from Steam Web API endpoints. If Steam's local cache does not provide progress, it may request the current Steam profile's public stats page. Achievement icons are loaded from Steam's community asset CDN.
- The repository and release package do not contain your Playnite library, achievement history, profile data, or game-specific artwork/catalog files.

## Build from source

Builds require 64-bit Windows, Windows PowerShell 5.1/.NET Framework tooling, and the Windows PowerShell, WPF, and .NET Framework reference assemblies available on that machine.

```powershell
pwsh -NoProfile -ExecutionPolicy Bypass -File .\scripts\Build-Release.ps1
```

The script compiles `LibraryAchievements\*.cs` and creates `dist\LibraryAchievements_1_7_3.pext`. It reads the package version from `LibraryAchievements\extension.yaml`. Game artwork and catalogs are deliberately not included; the extension retrieves or caches them when needed.

To publish a release, commit the source, push a version tag matching the manifest (for example `v1.7.3`), and the GitHub Actions workflow will build and attach the `.pext` package.

## Contributing

Please open an issue for bugs or feature requests. For code changes, include the Playnite version, extension version, reproduction steps, and relevant logs with personal information removed. See [CONTRIBUTING.md](CONTRIBUTING.md).

## License and third-party projects

The extension source is licensed under the MIT License; see [LICENSE](LICENSE). Playnite, Achievement Watcher, Steam, and game publishers are separate projects or rights holders. This repository does not bundle their application code. See [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

