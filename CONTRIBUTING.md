# Contributing

## Bug reports

Include:

- Playnite and extension versions.
- Whether the title is a Steam or non-Steam game.
- Steps to reproduce and the expected result.
- Relevant Playnite/extension logs, with usernames, profile IDs, file paths, and other personal details removed.

Do not attach Playnite databases, achievement-history exports, Steam cache files, or emulator save files. A small redacted example is safer and usually sufficient.

## Changes

- Keep changes focused on the extension; do not add Playnite or Achievement Watcher source snapshots.
- Do not commit generated `.dll`/`.pext` files, local catalogs, artwork, game saves, or personal data.
- Build a release package with `scripts/Build-Release.ps1` before proposing a release.
- Update `CHANGELOG.md` for user-visible changes.

