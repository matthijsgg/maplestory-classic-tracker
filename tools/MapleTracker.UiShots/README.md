# MapleTracker.UiShots

Builds MapleTracker's main window and the one-time sharing question off-screen, with made-up data, and saves them as PNG
files. For looking at UI changes without the game, a real data folder or a server. Windows only (WPF).

```powershell
dotnet run --project tools/MapleTracker.UiShots -- "$env:TEMP\ui-shots"
```

The folder is optional (default `%TEMP%\mapletracker-ui-shots`). It prints the path of each picture and exits; a run takes
about 15 seconds. Windows are shown far off every screen and never take the focus.

## What it draws

| Picture | What |
|---|---|
| `sharing-unavailable-*` | Sharing tab with no host (every Release build until the server is live) |
| `drop-rates-card-no-totals` | Drop rates without everyone's totals |
| `sharing-off-*` | Sharing tab, live and off: everyone's totals, the preview, left-out stretches, the class; `-details` with "What is sent" open |
| `maps-*`, `drop-rates-card` | Maps tab with "Everyone at level 40–44 as Fighter …" and the drop rates' Everyone column |
| `*-tooltip` | Those lines' tooltips, drawn with the theme's tooltip look (a real tooltip can't be put in a picture) |
| `characters-card` | Settings → Your characters: "Testchar" (Fighter) and "Altchar" (job not read) |
| `sharing-question` | The one-time question |
| `sharing-on-*` | Sharing on, with an upload waiting |

`*-window` is what the player sees at the window's first size (860 × 640, no title bar); `*-page` is the whole page, also
what is scrolled out of view.

## How

- `FakeWorld.cs` makes everything `SettingsHost` needs: invented characters, two sessions with drop stretches and map lines (two
  stretches on a map the game data doesn't know), and `PoolSharing`/`SharedTotals` with a `PoolClient` on a fake network
  (`InternalsVisibleTo` in Core and App) that answers the totals' GETs. Nothing is sent anywhere.
- `MAPLETRACKER_DATA_DIR` is set to a fresh temp folder, deleted at the end; every other folder is passed in. The player's
  settings, sessions and caches are never read.
- `Program.cs` opens the tabs as a click would, calls `ShowLive` as the app does every second, and draws elements with a
  `VisualBrush` into a `RenderTargetBitmap`.

To draw another screen: add data to `FakeWorld`, then a few lines to `RenderAll` (`Open`, `SelectTab`, `SavePage`, `FindCard`).
