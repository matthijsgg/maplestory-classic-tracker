# maplestory-classic-tracker

A read-only overlay for MapleStory Classic World. It tracks EXP rate, time to level, mesos, drops and profit.
Unofficial and not affiliated with Nexon. **Work in progress:** see [Status](#status).

## What it never does

- It never reads or writes game memory or files, never opens the game's process, and never injects anything.
- It never sends keystrokes, clicks or window messages to the game. The game window is only *looked at*.
- It never uploads anything. The only network code in use is `src/MapleTracker.Core/Network/GatedHttpClient.cs`.
  It can only send GET requests over HTTPS to hosts in `AllowedHosts.cs`: `maplestory.io` (game data, see
  [Data sources](#data-sources); can be switched off), `cozy.markets` (Free Market prices, only with your own API
  key) and `api.github.com`, only to ask
  which is this project's newest release ([Updates](#updates)). Only when you choose to update does it download that
  release's own files from `github.com` (which sends them on from `release-assets.githubusercontent.com` or
  `objects.githubusercontent.com`), and nothing else from GitHub.

Two tests enforce this on every build:
- `NetworkIsolationTests` fails if any other file uses networking APIs, or if any file but `PoolClient.cs` can send
  anything. `PoolClient.cs` is for opt-in sharing with other players, and for downloading everyone's totals once a day
  (a GET of two files, no opt-in needed). Neither is live: it has no server to talk to, so nothing can be sent or
  fetched ([docs/shared-data/APP-CLIENT.md](docs/shared-data/APP-CLIENT.md)).
- `NoGameInteractionTests` fails if any file uses input, process, memory, hook or window-message APIs
  (`SendInput`, `PostMessage`, `OpenProcess`, `ReadProcessMemory`, `SetWindowsHookEx`, …).

What it does: while the game window is in front, it copies the few small areas it reads (status bar, pickup log,
minimap name, inventory mesos) from the screen, like a screenshot tool, about 10 times a second. It only reads
the text in an area when it changed, and at least once a second. Everything is read on this PC: text with
Windows' built-in OCR, the status-bar digits with its own glyph reader. `ChangeCheckIntervalMs` (100) and
`ReadIntervalMs` (1000) in settings.json change these; exit the tracker before editing it.

**Use at your own risk.** Nexon's rules forbid unauthorized third-party software, and Nexon does not say how its
anti-cheat treats tools that only read the screen.

## Running it

Requires Windows 10/11, the .NET 10 SDK, and the game in **windowed** mode. An overlay cannot draw over
exclusive fullscreen.

**1366×768 reads best.** The game's 1920×1080 mode draws the same 1366×768 picture and stretches it to fill the
window, which blurs all text. The tracker brings what it copies back to 1366×768 before reading. It checks on the
status bar whether the stretch can be undone exactly; then it reads the game's own pixels, also in other window shapes
such as 1920×1200 (not yet confirmed in live play). Otherwise it averages the window down, and the pickup log reads less
well (about 3 in 4 lines a 1366×768 window gives).

**The game's UI Size setting.** "Default" (above) and "Ideal" are both read; "Ideal" isn't stretched, so it reads like
1366×768 (recognised on drawn pictures only, not yet confirmed on a real one). Turn **"Filter Applied"** off: it sharpens the
picture and turns light text plain white, which can't be undone. When the filter keeps the tracker from reading, the panels say
so. Settings → Game window shows which setting the tracker sees.

```
dotnet run --project src/MapleTracker.App
```

To build the installer for another Windows PC (needs [vpk](https://velopack.io), Velopack's packer:
`dotnet tool install -g vpk --version 1.2.161`):

```
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

This makes `publish\Releases\MapleTracker-win-Setup.exe` (the installer), `MapleTracker-win-Portable.zip` (the same
program without installing) and the update files, and `publish\MapleTracker\` (the program itself; runs without .NET
installed). Add `-Version 0.1.4` to stamp a version; without it the build is a development build (0.0.0), which never
looks for updates.

## Installing

Download **[MapleTracker-win-Setup.exe](https://github.com/matthijsgg/maplestory-classic-tracker/releases/latest/download/MapleTracker-win-Setup.exe)**
(always the newest version) and run it. It installs MapleTracker for your Windows account in
`%LOCALAPPDATA%\MapleTracker`, with no admin rights, and adds it to the Start menu and the desktop. Uninstall it from
Windows' *Installed apps*. Rather not install? Every release also has `MapleTracker-win-Portable.zip`: unzip it
anywhere and run `MapleTracker.exe`.

Windows SmartScreen may say "Windows protected your PC" the first time, because the installer isn't code-signed yet:
click *More info* → *Run anyway*. The installer is made with [Velopack](https://velopack.io), an open-source installer
for .NET programs.

## Updates

A release asks GitHub which is the newest release 15 seconds after it starts and every 12 hours while it runs. When a
newer one is out, it asks (without taking the focus from the game):

- **Update now**: downloads the update, closes MapleTracker and opens the new version a few seconds later. The session
  is saved to History first, as on any exit.
- **When I close MapleTracker**: downloads it now and installs it when you exit; the next start is the new version.
- **Not now** (asks again next start) or **Skip this version** (asks again when a newer one is out).

Nothing is downloaded until you choose to update, and then only that release's files on GitHub, through the same
network gate as everything else. The download is usually a small *delta* (only what changed since your version); when
you skipped versions, it's the full package (about 80 MB). [Velopack](https://velopack.io), the installer, checks each
package's size and SHA-256 against the release's list before it installs anything; if the download fails or is
cancelled, nothing changes. Settings and data are in the data folder, not next to the program, so they are kept.

Only an installed copy updates itself. A copy from before the installer (a single `MapleTracker.exe`) or a development
build says a new version is out and opens its release page: run `MapleTracker-win-Setup.exe` from there once, and delete
the old exe. Your settings and data carry over.

Main window → *Settings* → *Updates* shows the version, switches automatic checks off, and has *Check now*. Draft and
pre-releases are never offered.

**Releasing:** push a tag `v0.1.4`. The release workflow downloads the previous release, builds this one with that
version (`build.ps1 -Version 0.1.4 -DeltaFromGitHub`) and attaches the installer, the portable zip and the update
files (`.nupkg`, `releases.win.json`, `RELEASES`) to the release. The update files include a *delta* from the previous
version, the small download for installed copies. Tags must be plain versions (`v1.2.3`).

- The **main window** opens at start. Its header shows whether the game is being read. The first pages on the left
  show what is tracked and update live: **Overview** (everything the tray menu does, a dashboard: EXP/h with its
  trend arrow and line, the level bar and time to next level, profit/h, then mesos/h, level/h, cost per EXP, the
  share of time active and what deaths cost, this session's maps, goals and timers), **Maps** (a tier list of your maps, and drop rates per monster), **History** (a bar chart
  per day or session; the game data's monsters are at the bottom of Maps) and **Goals**, and **Party** once somebody was seen in your party. **Prices** holds your own prices
  and Cozy Markets' Free Market prices; **Settings** holds everything else in sections (Display, Timers, Hotkeys,
  Game window, Game data, Updates, Troubleshooting), with buttons at the top to jump to each. Changes apply when you
  press *Save*, unless they say they apply at once. *Privacy & your data* is in the footer, and when a new version is
  out the header shows *Update to vX*. Every page scrolls with the wheel, the scroll bar or by swiping.
  **Closing it exits MapleTracker**: minimize it to keep tracking.
- While MapleTracker runs, a tray icon (orange "M") is there too. Right-click it for everything below;
  double-click it to bring back the main window.
- **Show stats as** (tray menu or main window → *Settings* → *Display*): *panels over the game*, a *stats window* (a normal window,
  e.g. for a second screen, that stays visible when the game is not in front), or *both*. *Show these stats*
  picks which sections (EXP, Mesos, Drops, Profit, Timers, Kills, Map) appear, in both the panels and the window.
- **Reset session** (**Ctrl+Shift+F9**, the Overview page, the tray menu, or the stats window) saves
  the session to `sessions.jsonl` and starts a new one. With the hotkey, a tray notification confirms it.
  The running session is also saved every 5 minutes, so a crash or shutdown loses little: it is added (marked
  `recovered`) the next time MapleTracker starts. Each session line has what was gained on each map.
- **Auto-pause** (on by default; the Overview, *Settings* → *Display*, the tray menu, or a hotkey): when nothing happens in the game for
  3 minutes (no EXP, pickup or map change; HP/MP regen doesn't count), play time, the /h rates and running timers
  stop, back to the last thing that happened, and the EXP panel says "Idle, paused". The next kill, pickup or map
  change starts them again. The minutes (1–30) and whether timers pause are in *Settings* → *Display*. Off, AFK time
  counts as play time; time with the game not in front never counts.
- **Your level** is read from the status bar (the orange boxes next to "LV.") while the game is in front, and
  sessions are saved with it. If it can't be read, type it in *Settings* → *Display*: MapleTracker then adds one at
  every level-up it sees, and if the EXP needed for your level doesn't match what it saw before (you levelled while
  it wasn't running), it asks you to check it. From level 55 it also asks when the level read is neither the one it
  knew nor the next: some digits aren't confirmed yet, and there EXP depends on the level.
- **Your job** ("Fighter") is read from the status bar, the line above your character's name, at the start and when another
  character logs in. It counts once it is read the same twice, each time with the same name under it in the same picture, so
  switching characters mid-session never gives one the other's job. After that the line is only compared by its picture every
  30 seconds and read again when it changes (a job advancement), or at most every 30 minutes to be sure. Text that is no
  job's name is never guessed. Shown per character in Settings → Display → *Your characters*, kept in `characters.json`.
  The name under it is never read for this, only recognised by its picture.
  *Keep each map's stats per level* (on by default) gives a map a separate line for each level played there; off, one line per map per session.
- **From about level 57** (when a level needs 1M EXP or more) the game's EXP bar shows only a percentage. EXP is then that
  percentage of what your level needs (NiaDB's EXP table), refined by the EXP messages in between, and marked "≈"
  everywhere, also in the saved sessions. It needs your level: while that isn't certain you see % of a level per hour and
  a note to set or check it. Missed kills and unread party bonuses can't be told from such a bar, so they aren't estimated.
  A drop, or a jump of more than 1%, counts once the next change (or the level boxes) confirms it.
- **Timers** count EXP, kills, mesos, items and profit only while they run, e.g. one per training spot or buff.
  There are none at first: add up to five, rename or remove them in main window → *Timers*. Start, pause and
  reset them on the Overview page, in the stats window, the tray menu, or with hotkeys. Resetting the session doesn't reset them.
- **Mesos picked up** come from the "You have gained mesos" messages. A message missed now and then is filled in
  when you open the inventory: if the meso count rose a little more than the messages since the last look add up to,
  the rest counts as picked up (the Mesos panel shows it as "Missed lines"). A big rise (an NPC sale, a quest reward)
  is never counted as loot.
- **Kills**: every "You received EXP (+N)" message in the pickup log is one kill that gave you EXP. The kill count
  and kills/h are your own kills; in a party your party's kills (which give you EXP too) are counted apart.
  Messages that faded before they were read are filled in from the status bar, which is exact (shown as "~N
  missed"), using the EXP of your last kills on that map; big jumps no message explains (quests, events) are not
  counted. Kills are listed over all maps, never split by map: one line per EXP amount ("5× 10 EXP", "4× 4 EXP");
  once the game data knows the map's monsters (the map is read from the minimap) one line per monster ("45× Horny
  Mushroom"), solo and party kills together. Mobs are named solo by the exact EXP per kill (an EXP event multiplier
  is detected).
- **Kills in a party**: your kill gives a white "You received EXP (+23)" and a party member's kill a yellow one,
  usually smaller ("+15": your share without any damage of yours). Each comes with a yellow "Bonus EXP for PARTY
  (+2)" line under it, and the bar gains both. Only the white ones are your kills: the Kills panel's count and
  kills/h (and the timers) are yours, with "Party kills 120 · 300/h" underneath for your party's, and the party bonus
  so far ("Party bonus +169 · 4.5% of EXP"). Missed messages are shared out between you and the party as the lines
  read were. The tracker tells shared kills from solo ones by the yellow lines, the party panel (under or beside the minimap; no other member
  with a lit HP bar: solo), the bonus on the bar, and whether the amounts repeat the map's solo amounts. A partner
  who is AFK or on another map makes your kills solo again. Without the map's monsters, party kills are one line per
  amount too ("40× 23 EXP · party"; amounts seen only once or twice, from a damage split, share one "party kills"
  line). With them, they are named from the share bands of the party formula: always "≈", and "≈ Horny Mushroom or
  Zombie Mushroom" when the share fits two (never a guess). The Kills panel shows "Party: sharing EXP", "partner
  away" and so on while in a party.
  **In a party, keep the minimap and the party panel uncovered** (no inventory or other window over
  them): the panel is the surest sign of who can share your EXP, and it is only read while it can be seen. Without
  it the tracker falls back on the bar and the amounts, which take a few kills to notice a partner going AFK or
  coming back.
  The tracker also remembers who was in your party, by how their name looks in the panel, in `party-members.json` on this PC.
  With everyone's level it can name party kills more surely, and work out the party stats below. Names and
  levels are never put in `sessions.jsonl`, `diag.log` or the drop data. How the panel draws names is still to be checked
  on a real screenshot; when a name can't be read for certain it is left out, and party kills are named as before.
  `sessions.jsonl` keeps the EXP per kill for each map (solo and party kills apart, with each stretch of party
  play), the party bonus and your party's kills, so earlier sessions can be named later too. The bonus line's
  wording is a setting (`PickupPatterns.BonusExp`); when a bonus line isn't read, the bar's extra EXP is used.
- **Party stats**: what the party gave you and your part of the damage. Type each member's level once on the **Party** page
  (main window); your own is read from the status bar. The HUD then has a line "PARTY ≈+21% · you ≈41%", the Kills panel the
  same line, and the stats window's Kills section all of it: party EXP = level part + damage part + bonus, your damage, what the same damage gives solo,
  the gain, and how many party kills it is based on. The gain compares with doing the same damage alone *with the same monsters to hit*: it
  doesn't know how fast you would find them without the party. Figures are worked out from rounded EXP, so they are
  "≈", with a margin (±) when it is known: in a party of 3 or more only after about 120 kills with the same people and levels,
  since a wrong level can go unnoticed until then. A figure that isn't known within 10 points is a range ("you 30–60%"),
  and with too little to go by the line says what is missing ("type levels in MapleTracker"). Nobody else's damage is ever
  shown or ranked. The Party page lists the members seen, those in your party now first, with their name as it looks in the game: correct a
  name, answer when the kills no longer fit a level ("Is 33 still right?"), say which one is you, join two that are the same
  person, or forget one or all. Switch the line off in *Settings* → *Display* → *Party line*. `sessions.jsonl` and *History* keep a session's
  figures as ranges and the party's size: no names, no levels. Without a party none of this shows.
- **Ctrl+Shift+F10** (or *Arrange panels* on the Overview or in *Settings* → *Display*) toggles arrange mode. In arrange mode, drag the
  panels; they then stay put relative to the game window. They snap to the edges of nearby panels and of the
  game window, otherwise to a grid (hold Alt to place freely). A panel dropped just under another one hangs
  under it: it stays right below it however tall it gets, and moves along when you drag the top one. Panels never
  overlap: when one grows during play, the panels below it move down, and come back when it shrinks.
  Opacity and text size are in main window → *Settings* → *Display*.
- **Compact panels** (tray menu, Overview, *Display*, or a hotkey): each panel becomes one short line with its main
  number (`1.24M/h · Lv 42m`), or with *all in one strip* (*Display*) a single panel. Compact panels keep their own
  places, so arrange them separately; the first time they start where the full panels are.
- **Rates over 5 min, 1 h or the session** (*Display*, or a hotkey that switches between them): the EXP/h, mesos/h
  and profit/h in the panels are over the last 5 minutes played (fast, but one good drop makes them jump), the last
  hour played (steadier; the whole session until an hour has been played) or the whole session. The panels say which
  ("EXP/h · 1 h"); the stats window lists all three. Idle time and time with the game not in front never count.
- **Item names and values on hover**: point at an item in the HUD's drops (icons or list) or in the Drops panel to see its
  name, how many, what they're worth, and the NPC and Free Market price of one; on "+N more", the items behind it; in the
  HUD, on the "?" of unidentified drops, what they were read as. Not while the HUD is folded or being moved. The panels
  stay click-through: MapleTracker only looks where the cursor is (ten times a second, while the drops are shown) and
  draws a small box beside it. Clicks still go to the game.
- **Stream view** (*Display* → *Stream view*, off by default): writes the chosen sections' lines to
  `stream.txt` and `stream.html` in the data folder's `stream` folder once a second, for OBS. Use `stream.html` as a
  Browser source (local file; `?row` for one line, `?size=20`, `?bare`) or `stream.txt` as a Text source read from a
  file. The panels can stay hidden from capture.
- **Hotkeys** (main window → *Hotkeys*): click a box and press a combination, for arranging, resetting the session,
  showing/hiding the panels, compact on/off, auto-pause on/off, the stats window, the rate window, and starting/pausing or resetting
  each timer. Only the first two have a key at first. A combination needs Ctrl, Alt, Shift or Win (F1–F12 may go
  without), two actions can't share one, and one another program already has is marked "in use by another program".
  They use Windows' RegisterHotKey: no keyboard hook, no keys sent anywhere.
- **The EXP panel** is kept short: the last 5 minutes' EXP/h with a trend arrow (▲ 10% or more above the session's
  rate, ▼ 10% or more below, ▶ in between; from 10 minutes of play, not while idle) and the session's rate, the trend
  line, the time to next level, and what was gained in how much play time. No level %: the game's own EXP bar shows
  it. Compact panels show the arrow too.
- **Cost per EXP** (the Profit panel's *Cost/EXP*, the Overview): mesos spent on potions per EXP point gained, always
  0 or less, so "−0.12" is 12 mesos for every 100 EXP.
- **Time to next level** shows the clock time it will be (`42m (~21:40)`), and the kills it takes once the EXP per kill
  on the map is known. *Display* chooses the rate it uses: the last 5 minutes, the session, or a timer. While idle or
  in the first minute it shows "–".
- **Trend lines**: the last hour of EXP/h and mesos/h (and profit/h on the Overview), one point a minute, as a small
  line under the number. Idle minutes are gaps; a map change is a tick. Off in *Display*.
- **Maps**: every map from all saved sessions plus the running one, ranked S–D relative to your own best map by
  EXP/h (default) or mesos/h. Each row shows the levels it was played at, EXP/h, mesos/h, kills/h and hours. Mesos/h
  is profit: mesos picked up, plus items at NPC or FM per kind, minus potions used. Only data from your level and the
  5 below counts (change it, or *All levels*); maps with under 10 minutes are listed apart.
- **History**: EXP, EXP/h, mesos, mesos/h, profit, play time or levels per day or per session, over 7/30/90 days or
  all. The running session is the last, lighter bar. Click a session's bar for its maps, party figures, drops and deaths.
- **Share picture** (a session's details in *History*, or the Overview for the running one) makes one image to paste in Discord or
  Reddit. Largest are the time played and your level with the % of a level gained; then the top 3 maps by EXP, EXP/h, profit, mesos,
  kills, the best drops as their icons with a count (as on the HUD), your character standing on a ledge of the map's own ground and,
  after a party, its size and what it gave. Behind it is the scenery of the map that gave the most EXP (its sky, clouds and hills
  from the game files, as the game draws them, darkened behind the text); when that map's background is a narrow band, the
  background of the nearest map through its portals that fills the picture is used instead. It comes with *Map*, and the first time
  for a map it takes a minute or two to download. You see it first and choose what is on it; then *Copy* or *Save as PNG*.
  MapleTracker draws it from its own numbers, so it is no screenshot: no party names or levels of others, no chat, no clock time, and
  nothing hidden in the file. Your character's name is only on it if you tick *Name*. The date is only on it if you tick it. What
  isn't known is left out, and "≈" stays. For a saved session, what the drops are worth is at today's prices; profit is as counted
  when it was saved. Nothing is uploaded.
- **Your character's picture**: MapleTracker reads your character's name in the status bar, finds the name tag under your
  character, and cuts the character out of the map behind it. **Stand still for a moment in a few different places (five or
  more) with your name tag in view**; walking, fighting and ropes don't count, and a pet standing on you only takes longer. The
  picture is kept per character (Settings → Display → *Your characters*, with *Take again*, the name and *Forget*), in
  `characters.json` and the `characters` folder on this PC, and can be put on a shared session picture. Sessions keep only
  which character played them, as an id.
- **Goals** (kept in `goals.json`): gain *X* EXP, finish this level, reach *X*% of it, reach level *N*, or a meso
  "worth" (mesos + items looted at NPC, FM or the better price − potions; items can be left out). They add up over
  sessions and restarts unless *Count only this session*, show progress and an ETA (paused while idle) on the
  Overview, the panels and compact lines, and the panels flash once when one is reached. Reached goals stay listed
  until MapleTracker next starts, which removes them. *Reach level N* weighs each level by the EXP it takes (NiaDB's
  EXP table, levels 1–100), so its bar and ETA follow raw EXP.
- The panels are click-through, never take focus, hide when the game is not in front, and stay out of
  screenshots and recordings. *HideFromCapture* in settings.json turns that last part off for streaming.
- Main window → *Game window*: if the game isn't found, pick its window from the list. The Steam and Nexon
  Launcher builds may use different program names.
- **Drops** is a grid of item icons, the most valuable first (count × price; unpriced items last), with the count in the corner. Over the game it
  never grows past 4 × 5 cells: from 13 items on the cells get smaller, and past 20 the last cell says "+N". The
  stats window shows them all; hover a cell for its name, count and value.
- **Potions**: with the game data loaded, each quick slot's item is named by its icon, and when its count drops,
  that's use: *Profit* subtracts what they cost (bought units × buy price; the stats window lists each item).
  Potions you looted cost nothing and are used up first. A drop of more than 10 at once (selling, dropping) isn't
  use. Buy prices come from the potion & food CSV's `Shops` (or `NpcBuy` in the price list). Works in the
  1366×768 and 1920×1080 modes, and with the controller layout's button pad (see Status: the last two wait for a
  live check).
- Main window → *Prices*: NPC sell prices come from the game data; what you type here wins. NPC buy prices give
  potion cost, and a Free Market price you type in counts as that item's FM price. *Remove consumables from profit*
  leaves potions and food you pick up out of profit, goals and the map list (they still show under Drops, dimmed).
  *Count items at* picks, per kind of item (Equip, scrolls, potions and food, other Use, Etc, Set-up), whether it
  counts at the NPC price, the FM price, or the better of the two (*Best*; default for Equip and scrolls). With FM
  and no FM price known, the NPC price counts and Profit says so. *Import CSV* adds items from a file, or updates ones already listed; *Export CSV* saves the list in the same
  format. The first line names the columns: `Name` (required, as the game spells it), `NpcSell` (what a shop pays
  for one; optional, it overrides the game data), `NpcBuy` (what a shop charges, for potions) and `FmPrice` (what
  it fetches on the Free Market), in any order. Other columns are ignored, an empty cell
  keeps the price already there, and commas, semicolons (Excel in Dutch) or tabs all work. Press Save afterwards.
  *Import potions & food CSV* loads your list of consumables (saved right away; *Export…* writes it back). Columns:
  `Name`, `Type` (Potion or Food), `HP` and `MP` ("300" or "35%"), `Buffs` ("Attack Power +15 | ACC -5"),
  `Minutes`, `NpcSell`, `Shops` and optionally `ItemId`. `Shops` lists where it's sold, as "map: price" separated
  by `|` ("Henesys Market: 50 | Ellinia: 48"), the map as the minimap shows it. A potion's cost is the price at the
  shop where you last restocked it (the quick-slot count went up on that map), or the cheapest shop before that.
  Prices typed in the list above win over this file, and the game data's NPC sell price wins over its `NpcSell`.
- Main window → *Maps* → **Drop rates**: pick a monster to see how often you picked up each item (and mesos) per kill,
  with the range the true rate is most likely in. They come from all your sessions since this was added; older ones
  didn't keep which kills and drops went together. Where several monsters share a map, the game doesn't say which one
  dropped what. An item named after a monster is that monster's, and the drop table rules others out; what is left is
  divided by how the mix of kills differed from one ten minutes to the next, and marked "≈". If the mix hardly
  differs, the range stays wide. The drop table comes from an older version of the game, so a monster it misses an item
  for can have its drops credited to another. Rates count what you *pick up* (what you leave lying lowers them), and kills
  made in a party are left out. For true rates, tick **I'm picking up everything** (also in the tray menu) while you loot
  every drop, and choose to count only that play. It is off again in every new session. Two monsters that give the same
  EXP on one map (Lupin and Fire Boar on Warrior's Rocky Mountain) can't be told apart: they are listed as one, "Fire
  Boar or Lupin".
  How it is stored: each `sessions.jsonl` line has a `dropData` list, one record per map per ten minutes with the raw
  counts, never rates. Each record stands on its own, has a random id so none is counted twice, and says nothing about
  who you are (only the day, map and level), so that players' records could be put together later. Nothing is sent now.
- Main window → *Maps*, at the bottom: the game data's monsters, for reference. There is nothing to import: kills are named
  from the monsters that spawn on the map you're on. (The old monster CSV is gone; an old `monsters.json` is left
  alone and no longer read.)
- Main window → *Settings* → *Game data*: whether it's on, which Classic World build is used and since when, and the cache.
- Your data (settings, prices, goals, `party-members.json`, `characters.json` and the `characters` folder, `sessions.jsonl` with one line per session, `current-session.json` for the autosave) lives in
  `%APPDATA%\maplestory-classic-tracker`.

## Status

| Part | State |
|---|---|
| Game window detection (process name or title, browsers excluded) | Works (tested with a stand-in window) |
| Screen capture of the game window only, overlay excluded | Works (checked: a panel changes 0 captured pixels). Earlier builds did *not* exclude the panels (they covered the pickup log); diag.log now lists any overlay window Windows refuses to hide (`overlayInCapture`) |
| **EXP, HP, MP from the status bar** | Works on all 16 usable screenshots (8 live Classic frames at 1366×768, 4 at 1920×1080), with English and Dutch Windows OCR. This includes 2 old-GMS screenshots the digit templates were *not* built from (one HP digit misread there, EXP exact) |
| EXP/hour, time to level, level-ups, deaths | Works (unit tests). EXP needed per level is learned from the screen, so no EXP table is needed while the bar shows the number. A reading whose EXP and % disagree (a misread digit) is never counted as a gain. No rate is shown for the first minute |
| Overlay panels, arrange mode, tray, settings | Works (end-to-end run against a screenshot) |
| EXP from level 57 (percentage only) | Works in tests and simulations (an hour at level 60 within 1%). Not seen on a real level 57+ screen yet: the exact text and the level it starts at come from another tracker |
| Pickup log (mesos, EXP, items) | Reads live Classic lines at 1366×768 with its own glyph reader (Windows OCR can't read this pixel font), also over grass and hay. Knows every letter and digit: the log is Arial 12px, so the characters no screenshot showed yet are drawn in that font (`Calibrate build-pickup`). Over near-white clouds some capitals (W, N, A) break apart and show as `?`; such item lines still count. Lines with scenery right in front of them can be missed. A fixed word with one unreadable letter ("rece?ved") still counts; an unreadable amount never does. At 1920×1080: about 3 in 4 of the lines read at 1366×768 (tested on live frames stretched the way the game does) |
| Character level (the "LV." boxes) | Works on 7 live Classic frames (levels 22 and 25, also in the 1920×1080 mode) and a level-100 screenshot. Digits 0, 1, 2, 3 and 5 are checked against screenshots; 4, 6, 7, 8 and 9 are drawn in the same style and not confirmed yet. A digit that fits no template is never guessed: the level then stays as typed or counted, and diagnostics save a screenshot (`level-unknown-digit`) |
| Job (above the name) | Swordsman and Fighter: 306 of 338 live frames and screenshots read (1366×768 and raw 1920×1080; English and Dutch OCR), none wrong, including a job advancement between two frames. The other 32 give none: no status bar found (21), or a level-up or window covering the level boxes. Other jobs are only tested drawn |
| Inventory meso count | Works on 3 live Classic frames (1366×768), English and Dutch OCR |
| Map name (minimap) | Works on live Classic frames, including "Hunting Ground I/II/III". A window over the minimap is ignored (the last map is kept). With the game data, a misread name is spelled as the game data spells it ("D unoeon" → "Dungeon") |
| Game data (maplestory.io) | Works against the live API (Classic World 1.2, checked 2026-12-04): monsters per map, EXP, NPC sell prices, item names and icons |
| Potion use (quick slot counts) | Slots named by icon on the 1366×768 sample frames (meat, Lemon). 1920×1080: every slot found and all 64 counts right on 32 stretched frames. Controller button pad: counts read on crops of the 2026-12-05 frames (`PadCountTests`). **Both wait for a live diag session** (`QuickSlots` lines with counts, `QuickSlotsUsed`) |
| Shop window (buy prices) | **Not built**: waits for frames of a grocer's window (diagnostics now save one, `shop-window`) |
| Free Market prices (Cozy Markets) | Works against the live API (checked 2026-12-05): Zenith 949 items, Windia 1,664, matched to game data by item id |

## Data sources

| Source | Status |
|---|---|
| [maplestory.io](https://maplestory.io) | **On by default** (main window → *Settings* → *Game data* switches it off). The MapleStory Classic World game files: monsters per map with their EXP, NPC sell prices, item names and categories, potion effects and icons. At every start the newest release build is picked (never a beta). One request at a time, at least 1 s apart, with a User-Agent naming this program and its project page (no email). Every answer is cached on this PC for good, per build (`%LOCALAPPDATA%\maplestory-classic-tracker\cache\maplestory-io`), so a first start sends a handful of requests and a new map, monster or item one each, once. A map's scenery, for *Share picture*, is read from the raw game files one value at a time: about 7 requests per background layer (at most 12 layers), once per map. On HTTP 429/403 it stops until the next start. Credited as "Game data: maplestory.io" where it's shown. Icons are only shown in MapleTracker's own windows and in a picture you make with *Share picture*. See [docs/MAPLESTORY-IO-PLAN.md](docs/MAPLESTORY-IO-PLAN.md). |
| [Cozy Markets](https://cozy.markets) | Free Market prices ("Prices from Cozy Markets"), worked out from real player shops. **Needs your own API key** (apply at [cozy.markets/developers](https://cozy.markets/developers)), entered in the main window → *Prices*, under *Free Market prices*. The key is stored only in your settings, encrypted for your Windows account (DPAPI), and sent only to cozy.markets; it is never in this repository or in a release. Pick the server there: **Zenith** (default) or Windia, each with its own prices. It downloads one world's whole price file, made every 6 hours, keeps it on this PC (`%LOCALAPPDATA%\maplestory-classic-tracker\cache\cozy-markets`) and asks again only after the next one is due, with its ETag: about four requests a day (their limit is 60 a minute). It stops on HTTP 401/403 until you enter another key, and waits 5 minutes on 429. Prices are used where the Prices tab values a category at FM or Best; a price you type in wins. |
| [GitHub](https://github.com/matthijsgg/maplestory-classic-tracker/releases) | New versions of MapleTracker ([Updates](#updates)). **On by default** in a release build (main window → *Settings* → *Updates* switches it off). One GET to `api.github.com/repos/matthijsgg/maplestory-classic-tracker/releases/latest` at start and every 12 hours, with a User-Agent naming this program; no key and nothing about you. GitHub allows 60 such requests an hour; on 403/429 it waits an hour. The download only when you choose to update: from `github.com`, which sends it on to `objects.githubusercontent.com` or `release-assets.githubusercontent.com`. The allowlist only lets these through for this project's releases, not the rest of GitHub. |
| [HeavenMS](https://github.com/ronancpl/HeavenMS) (AGPL-3.0) | **Built in; nothing is downloaded.** What monsters drop, from this v83 server emulator's database: maplestory.io doesn't say. Matched to Classic World's monster and item names by `tools/DropTable/generate.py` (70 of Classic World's 98 monster names; Classic-only monsters such as Glowshroom aren't in it). They only decide which item names a misread pickup may snap to on a map. The game's tables may differ from v83's. |

## Development

```
dotnet test
```

- `samples/` (git-ignored) holds screenshots for the reader tests. Those tests skip when a screenshot is missing.
- `tools/MapleTracker.Calibrate` works offline on screenshots:
  - `inspect <image> --glyphs` shows what the status-bar reader sees.
  - `read <image>` runs every reader.
  - `stretch <screenshot.png>` says whether the game's stretch can be undone exactly in a raw screenshot (a
    diagnostics `raw-*.png`, or Alt+PrtSc with the title bar on it), what is left over, and what the app would do.
    `--save <out.png>` writes the picture as the app would read it; `read <out.png>` then runs the readers on that. Diagnostics frames
    from a "solved" window aren't blurred: give the commands that read the pickup log `--no-stretch` for them.
  - `build <manifest> <out.json>` rebuilds the digit templates (`tools/MapleTracker.Calibrate/status-font.manifest.json`).
  - `score [--margin <m>]` scores the glyph reader, to compare a change with what it replaces: right, unknown
    (`?`) and wrong characters of the live glyphs in the font files (each read without its own screenshot's
    templates), of the known lines in `pickup-font.manifest.json` at 1366×768 and stretched as in the 1920×1080
    mode, and the messages of every recording with a `truth.json`. `--margin` tries another minimum margin
    for the pickup font: a glyph about as close to two characters reads as `?`, not as either (off by default: 0.03 made the recordings worse). `--diff <m>` lists the diag-frames lines that read differently with margin `<m>`.
- `tools/DropTable/generate.py` rebuilds `src/MapleTracker.Core/GameData/Data/drops.json` from a
  HeavenMS checkout and maplestory.io's lists; its header says how.
- `tools/FakeGame` shows screenshots in a window titled "MapleStory", for end-to-end runs without the game.
- **Diagnostics** (tray menu → *Diagnostics: save log and screenshots*, remembered between restarts; or start
  with `--diag`): every 5 s the app writes what it reads, including the raw text, to `diag.log`. Each start of
  the app begins a new `diag.log` and keeps the one before as `diag.previous.log`; a log that passes 5 MB rolls
  over the same way, so the two together stay under 10 MB. It also saves
  screenshots of the game window to `diag-frames` at useful moments: unrecognized pickup messages, a potion
  being used (HP/MP jumps), the open inventory, a new map, a level-up or death, an unreadable status bar, and
  after 10 quiet minutes. Each kind backs off (1, 2, 4… minutes, up to 30), the file name says why it was
  taken, and the newest 80 are kept. These are saved at the size the game draws; when the game stretches its picture
  (1920×1080), or shows its interface unstretched in a larger window ("Ideal"), frames with the window's own pixels (`raw-….png`) are saved
  as well: per start of the app and window size, one before the display setting is recognised and one for each setting seen (the
  newest 6 are kept). `diag.log` says which setting that is (`Display`) and how the stretch is undone (`Stretch`: "solved" or "averaged", and the
  grey levels left over). All are local files in the data folder. Nothing is sent anywhere.

See [docs/PLAN.md](docs/PLAN.md) for the design.
