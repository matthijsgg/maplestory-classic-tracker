# Roadmap: next features

The features in the order they should be built, because later ones depend on earlier ones. All eight are built;
each step says where the result differs from its plan.

1. Data groundwork (per-map stats, session autosave, history reader): **built**
2. Auto-pause: **built**
3. Rebindable hotkeys: **built**
4. Compact panels: **built**
5. Main screen: headline stats and time to next level: **built**
6. Map tier list: **built**
7. Session history graph: **built**
8. EXP and meso goals: **built**

All of it still follows "What it never does" in the README: new data comes only from what the readers already
see, and stays in the data folder.

---

## 1. Data groundwork

**Built** (2026-12-02). Where it differs from the plan below:

- `MapStats` keys its lines by map **and level**, so a session that levels up on one map has a line per level.
  This is optional (*Keep each map's stats per level* on the Display page, `Character.SplitMapsByLevel`, on by
  default): off, a map has one line per session, at the level it started at, with that level's requirement.
  Each line (`MapLine`, in `SessionSnapshot.ByMap`) has the level, the EXP needed for it when learned, play time,
  EXP, mesos, item value (NPC, and FM when known), potion cost and kills. Kills there are the EXP messages read on
  that map; kills estimated from the status bar are not split by map.
- `CharacterLevel` keeps the level in settings (`Character` in settings.json). Its check: the same level must
  give the same requirement (catches a level-up while the tracker was off, also across restarts), and after a
  level-up the requirement must grow, at most 3× (level 5 → 6 nearly triples). Where the EXP table grows
  slowly, one missed level still fits, so it isn't always caught. The level box and a *My level is right*
  button are on the Display page; the prompt on the Maps tab comes with step 6.
- sessions.jsonl lines are typed now (`SessionRecord`), with the new fields `level`, `byMap` and `recovered`;
  the old fields are unchanged. `SessionHistory` turns an old line into one approximate map line, valuing its
  items as `profit − mesosPickedUp` (potions weren't tracked then).
- Tests: `DataGroundworkTests.cs`.

Three features below need data the tracker doesn't keep yet.

**Per-map stats.** `sessions.jsonl` records one `map` per session (the last one), so a session spread over
three maps can't feed a tier list. Add a `MapStats` tracker in Core, fed by `TrackerSession`: for each map it adds
up active play time, EXP gained, mesos picked up, item value (NPC and FM), potion cost and kills, using the map
name current when each gain arrives. Gains that arrive before the map is known go under "Unknown map".

- `SessionSnapshot` gets a `ByMap` list; `SessionLog` writes it as a new `byMap` field.
- It also writes `level` and `expRequirement` (the EXP needed for the level, already learned by `ExpTracker`)
  per map, for the level filter (see 6).
- Older lines without `byMap` are read as one map (their `map` field) and marked approximate.

**Character level.** No reader reads the level number, but level-ups are already detected reliably (seen twice).
So: you type your level once (Settings → *Display*, or the prompt on the Maps tab), and the tracker adds 1 on
every level-up it sees and saves it.

- Check: the learned EXP requirement must go up after a level-up. If a level-up was missed (tracker off while
  you levelled), the requirement jumps more than one level's worth or doesn't match. Then the level is marked
  "check your level" instead of being trusted silently.
- Until the level is set, data is logged without a level.
- **Since built:** the level is read from the status bar's orange level boxes (`LevelReader`), and the screen
  then decides: `CharacterLevel.Read` follows it, level-ups aren't counted on top while it is read, and the
  requirement checks don't apply. Typing (and counting) remains for when the boxes can't be read. Digits 4, 6, 7,
  8 and 9 are drawn templates, not yet checked against a screenshot. Tests: `LevelReaderTests.cs`,
  `LevelFromScreenTests.cs`.

**Session autosave.** A session is only written when it is reset or the app exits normally, so a crash or
shutdown loses it. Every 5 minutes, write the current session to `current-session.json`. On startup, if that
file exists, append it to `sessions.jsonl` (marked `recovered`) and delete it.

**History reader.** A `SessionHistory` class in Core that reads `sessions.jsonl`, skips lines it can't parse,
and returns typed records. The tier list, the graph and the goals all read through it. Tests: old-format
lines, broken lines, a missing file.

## 2. Auto-pause

**Built** (2026-12-02). Where it differs from the plan below:

- `ActivityMonitor` (Core) decides idle; `TrackerSession` takes the play time since the last activity off
  (`ExpTracker.TakeOffPlayTime`, and off that map's line) and stops counting (`ExpTracker.Paused`) until the next
  activity. Settings: `AutoPause` in settings.json (`Enabled`, `IdleMinutes` 1–30, `PauseTimers`), on the Display
  page, and *Auto-pause when idle* in the tray menu.
- The 5-minute EXP/h window now counts **play time**, not clock time: gains are stamped with the play time they
  were made at. So idle time and time with the game not in front no longer push gains out of it; it keeps
  showing the last 5 minutes played.
- Timers: `StatTimers.Observe(snapshot, pauseWhenIdle)` pauses running timers back to the last activity and
  starts them again with the session. A timer paused by hand stays paused; one started by hand while idle runs.
  Panels and the stats window show auto-paused timers as "idle".
- Shown: "Idle, paused" on the EXP panel and the stats window. The Overview tab (5) and compact mode (4) come
  later, and so does the hotkey (3).
- Session lines get `idleMinutes` and `autoPause` (false when it was off at any point). `idleMinutes` is all time
  taken off, so a session where auto-pause was switched off halfway keeps what was taken off before; when it was
  never on, it is 0. `diag.log` has `idle` too.
- Tests: `AutoPauseTests.cs`.

**Today:** session play time already skips gaps of over 60 s between readings (game not in front), but standing
AFK with the game in front still counts. The two timers count wall-clock time.

**Plan:**

- An `ActivityMonitor` in Core decides "active" or "idle". Activity means an EXP change, a pickup message, a
  kill or a map change. HP/MP don't count, because they change from regen while AFK.
- After **N minutes** without activity, the session is idle. The default is meant to match how long the game
  waits before an inactive party member stops getting party EXP. **That number is not confirmed yet** (no source
  found so far); until it is, the default is 3 minutes. Setting range 1–30. The idle time is
  taken off *from the last activity*, not from when the N minutes ran out, so rates aren't dragged down by the
  wait either.
- The next activity resumes it at once.
- What pauses: session play time (so all /h rates and time to level), the 5-minute EXP/h window, per-map time,
  and goal ETAs. The timers pause too, unless *Auto-pause timers* is off. A timer paused by hand stays paused.
- Shown as "Idle, paused" on the EXP panel, the Overview tab and in compact mode. The idle minutes are
  logged per session (`idleMinutes`).
- Settings → *Display*: *Auto-pause after [3] minutes idle* (on by default) and *Also pause timers*.
- **Turning auto-pause off:** untick *Auto-pause*, or use its hotkey (*Auto-pause on/off*, unbound by default,
  see 3) or the tray menu item of the same name. When off:
  - Nothing is paused for being idle: AFK time counts as play time, as it does today. Only the existing rule
    stays, that gaps of over 60 s with no readings (game not in front) don't count.
  - The idle badge isn't shown, and `idleMinutes` is logged as 0, with `autoPause: false` in the session line,
    so the tier list and history know those rates include AFK time.
  - Switching it off while idle resumes at once; the idle time already taken off stays off.
- Tests with a fake `TimeProvider`: idle start, back-dating, resume, a manual pause staying put, the 60 s gap
  rule still working, and auto-pause off (no pausing, switching off while idle).

## 3. Rebindable hotkeys

**Built** (2026-12-02). Where it differs from the plan below:

- The code already had a second fixed hotkey, Ctrl+Shift+F9 for *Reset session*. It stays the default for that action,
  so existing users keep it; the old `HotkeyEnabled: false` unbinds both.
- `Hotkey` and `HotkeyActions` (Core/Hotkeys). Timer actions exist for all five timers (`timer1`…`timer5`,
  `resetTimer1`…), not only two. Settings store `Hotkeys` as action id → text. Text that isn't a usable hotkey
  (hand-edited) is dropped when loaded.
- `HotkeyManager` (App) replaces `HotkeyListener`. While a hotkey box has focus, all hotkeys are unregistered, so a
  combination that is already bound can be recorded instead of firing. Save waits while two actions share one.
- *Show/hide panels* hides the panels until pressed again; it isn't saved. *Auto-pause on/off* by hotkey confirms with
  a tray notification, since nothing on screen may show it.
- The tray menu shows the current hotkey of each item it has one for. At start, a tray notification lists hotkeys
  another program already has.
- Tests: `HotkeyTests.cs`.

**Plan (before it was built):** one fixed hotkey, Ctrl+Shift+F10 for arrange mode.

**Actions that can get a hotkey:**

| Action | Default |
|---|---|
| Arrange panels | Ctrl+Shift+F10 (as now) |
| Start/pause timer 1 / timer 2 | none |
| Reset timer 1 / timer 2 | none |
| Reset session | none |
| Show/hide panels | none |
| Compact panels on/off | none |
| Auto-pause on/off | none |
| Show/hide stats window | none |

New actions start unbound so they never steal a key the game or other apps already use.

- **Core:** a `Hotkey` type (modifiers + key) that parses and formats `"Ctrl+Shift+F10"`. Settings store
  `Dictionary<string, string?>` action → hotkey. The old `HotkeyEnabled` setting carries over: if it is false,
  arrange mode starts unbound.
- **App:** `HotkeyListener` becomes `HotkeyManager`, which registers one `RegisterHotKey` id per bound action
  and re-registers when settings are saved. It still only receives `WM_HOTKEY`. No keyboard hook, so
  `NoGameInteractionTests` keeps passing.
- **Settings → *Hotkeys* tab:** one row per action, a box that records the next key combination pressed while
  the box has focus (WPF key events in our own window), plus *Clear*. Rules:
  - At least one modifier (Ctrl, Alt, Shift or Win), except F1–F12. Bare letters would fire while you type in
    game chat.
  - Two actions can't share a combination.
  - If Windows refuses a combination (another app has it), the row says "in use by another program" and the
    other hotkeys still work.
- The tray menu and startup notice show the current arrange hotkey instead of a fixed text.
- Tests: parse/format round trip, invalid strings, duplicate detection, migration from `HotkeyEnabled`.

## 4. Compact panels

**Built** (2026-12-02). Where it differs from the plan below:

- `Overlay.Compact`, `Overlay.CompactStrip` and `Overlay.CompactPanels` in settings.json. Compact on/off is in the tray
  menu, the Overview tab, *Display* and on a hotkey, and applies at once; the strip is a *Display* setting.
- Each compact line starts with a dot in its section's colour (the title is gone). Kills read `312 kills · 410/h`.
  Open goals add `· goal 64%` to the EXP line (EXP and level goals) or the profit line (meso goals).
- Which sections are shown is one choice for full and compact panels (it stays in `Overlay.Panels`).
- The strip is its own panel (`strip`), placed by default where the first panel goes.

**Plan:** a global setting plus its own hotkey (see 3) to switch every panel between **full** and **compact**:

- Compact shows each panel as one short line with its main number, smaller padding, and no title:
  - EXP: `1.24M/h · Lv 42m`
  - Mesos: `86k/h`
  - Profit: `+140k/h`
  - Timers: `T1 12:04 ▶ · T2 –`
  - Kills: `312 · 410/h`
  - Map: name only
  - Drops: count of items, and the last item picked up
- Optional **single strip**: all compact lines joined in one panel (`EXP 1.24M/h · 42m │ Mesos 86k/h │ …`),
  for players who want one thing on screen.
- Arrange mode works the same. Compact and full keep separate positions, because the sizes differ; the first
  time compact is shown it uses the full positions.
- The text for compact lines lives next to `StatsContent.Build`, so panels and the stats window keep agreeing.

## 5. Main screen: headline stats and time to next level

**Built** (2026-12-02). Where it differs from the plan below:

- The settings window had already become the main window (it opens at start and closing it exits MapleTracker), so
  there is no *Exit* button and double-clicking the tray icon opens it, as before. Its header now only shows the
  status; the action buttons moved to the Overview's action bar. *Arrange panels* is also on *Display*.
- Tabs: Overview, Maps, History, Goals, Display, Timers, Hotkeys, Game window, Prices, meowdb, Privacy. Save and Revert
  are hidden on the first four unless a settings tab has unsaved changes.
- **Since 2026-12-13** there are six tabs: Overview, Maps (with the monster list at the bottom), History, Goals,
  Prices (your prices and Cozy Markets' Free Market prices) and Settings (Display, Timers, Hotkeys, Game window,
  Game data, Updates and Troubleshooting as sections, with jump buttons). Privacy opens from the footer; a new
  version shows as *Update to vX* in the header; meowdb is gone. Pages scroll by swiping too, and the tables in
  them are about as tall as the window, scrolling on into the page at their ends (`Scrolling.cs`).
- The toggles that are also in the tray menu (*Show stats as*, compact, auto-pause, diagnostics, pickup-log recording)
  apply at once wherever they are, also on *Display* and *Privacy* (new: diagnostics and recording there). So the
  tabs and the tray menu can't show different values. *Reset session* on the Overview asks first; the hotkey doesn't.
- `AppActions` (was `TrayActions`) is shared by the tray menu, the hotkeys and the main window.
  `AppConsistencyTests` checks, on the source, that every tray menu action is used by the main window, that the
  game's state (`OnEngineStatus`) never shows or hides the windows, and that the stats window is shown and hidden
  in one place (`SetStatsWindowShown`).
- Time to next level: `LevelEtas` (Core) with `Overlay.LevelEta` (*last 5 minutes*, *session*, *timer 1/2*; timers 3–5
  can be set in settings.json). Over a year away counts as no rate.
- Sparklines: `RateHistory` and `TrendScale` (Core), drawn by `TrendView`. Every point is the rate over the last 5
  minutes *played*, worked out from the session's totals, so mesos/h and profit/h trends exist too. Minutes with the
  game not in front are gaps as well. A new session's line fills from the right (at least 15 minutes wide) instead of
  stretching a few points over the whole width. The stats window shows them too, as it shares the panels' content.
- The "not in front" line is on the Overview and at the top of the stats window.
- Tests: `MainScreenTests.cs`, `AppConsistencyTests.cs`.

**Plan:** the main screen goes into the **existing settings window**, as new tabs in front of the current ones:
**Overview**, **Maps** (6), **History** (7) and **Goals** (8), then Display, Game window, Prices, meowdb,
Privacy, plus a new *Hotkeys* tab (3). The overlay panels and the separate stats window stay as they are.

- The settings window is not modal, so it can stay open while you play. The new tabs update live.
- Save/Cancel only apply to settings. They are hidden on Overview, Maps and History. On Goals, changes save at
  once, like the timers.
- The window is renamed "MapleTracker", and the tray menu gets *Open MapleTracker* (opens on Overview).
  Double-clicking the tray icon keeps opening the stats window.

**Everything in the tray menu can also be done in the window.** The tray menu, the hotkeys and the window call
the same list of actions (an `AppActions` record, which today is `TrayActions`), so they can't drift apart. A
test lists every tray menu item and fails if the window has no control for it.

| Tray menu item | In the MapleTracker window |
|---|---|
| Arrange panels | Overview: *Arrange panels* button (shows *Done arranging* while on) |
| Show stats as (panels / stats window / both) | Overview: drop-down in the action bar (also stays on Display) |
| Open stats window | Overview: *Open stats window* button |
| Show these stats | Display tab (already there) |
| Timers: start/pause, reset (each) | Overview: timer cards with *Start/Pause* and *Reset* |
| Reset session | Overview: *Reset session* button, with a confirm step |
| Compact panels (new) | Overview: toggle in the action bar (also on Display) |
| Auto-pause on/off (new) | Overview: toggle in the action bar (also on Display) |
| Settings… | Not needed: it opens this window |
| Open data folder | Privacy tab: *Open data folder* button |
| Diagnostics: save log and screenshots | Privacy tab: checkbox |
| Exit | Bottom bar: *Exit MapleTracker* button (asks first, since closing the window only hides it) |

The **action bar** sits at the top of the Overview tab: Arrange, Show stats as, Compact, Auto-pause, Open stats
window, Reset session. Toggles in the action bar save at once, like the tray menu does, without Save. The same
settings on the Display tab follow along, so the two never show different values.

**Windows stay visible when the game isn't in front.** Only the overlay panels follow the game's focus. The
separate stats window and the MapleTracker window never hide, move or minimize because MapleStory lost focus,
was minimized or closed. They only hide when you close them, or (stats window) when *Show stats as* is set to
*Panels* only.

- Today's code already works this way: nothing hides the stats window on a focus change. This rule keeps it so
  as the features above are added. Every hide/show of these windows goes through one place, and a test checks
  that a change in the game's state never calls it.
- While the game isn't in front, nothing is read, so the numbers stop changing. The windows say so in a line at
  the top ("MapleStory not in front: showing the last values") instead of looking frozen. The session
  clock doesn't count that time (as today). The timers do count it today; with auto-pause on (2) they pause once
  the idle time has passed, since nothing is gained while the game isn't in front.
- *Keep the stats window on top* (already in Display) stays as it is.

**Overview tab:** a row of big numbers:

- EXP gained this session, and EXP/h
- Mesos picked up, and mesos/h (net from inventory beneath it when known)
- Profit/h
- Time to next level
- Goal progress bars, if goals are set (8)
- The idle badge (2)

**Time to next level.** This already exists (EXP panel, "Next level", using the 5-minute rate). Changes:

- Settings → *Display*: choose the rate it is based on: *last 5 minutes* (default; reacts fast), *session*
  (steadier), or *timer 1/2* (the spot you are timing).
- Show the clock time too: `42m (~21:40)`.
- Show "–" while idle or before the rate is known (the first minute), not a huge number.
- Add "≈ 1,240 kills to level" when the EXP per kill on this map is known.

**Sparklines.** A sparkline is a tiny line chart with no axes, about as tall as the text, drawn next to a number
to show which way it is heading:

```
EXP/h    1.24M  ▁▂▂▃▅▆▇▇
Mesos/h    86k  ▇▆▆▅▃▃▂▂
```

- **What:** the 5-minute EXP/h and the 5-minute mesos/h (picked up), plus profit/h on the Overview tab.
- **Data:** a `RateHistory` in Core keeps one sample per minute for the last 60 minutes (a ring buffer of 60
  values per rate). It samples the rates that are already worked out every second, so no new reading is needed.
  - Idle minutes (2) are stored as gaps, not zeros, so the line breaks instead of diving to the bottom.
  - A session reset clears it. A change of map adds a small tick mark on the line, so you can see when you
    moved.
- **Where:** EXP and Mesos panels (full mode) and the Overview tab. Hidden in compact mode, where there is
  no room. *Show trend lines* in Settings → *Display* turns them off (on by default).
- **Drawing:** a WPF `Polyline` scaled to the values shown: from the lowest to the highest value in the
  window, with at least ±10 % around the average, so small wobbles don't look like big swings. Same colour as
  the panel's values; no legend, axes or labels. Hovering one on the Overview tab shows the value and time of
  that minute (panels are click-through, so hover works only on the Overview tab).
- **Tests:** sampling once a minute, the 60-sample limit, idle gaps, reset, the scaling with a flat line.

## 6. Map tier list (Maps tab)

**Built** (2026-12-02). Where it differs from the plan below:

- `MapTierList` (Core). One list, switched between EXP/h and mesos/h. The choices are kept in `Maps` in
  settings.json and apply at once.
- The level boxes show your level and the 5 below it until changed; *My level* goes back to that. Without a level
  set, all levels are shown, with the level prompt above the list.
- "Unknown map" lines are left out. A map that includes the running session is marked "●".
- Session lines keep item totals, not items, so *best of both* takes the higher of a line's NPC and FM totals.
- No *best mob* column yet: it needs meowdb mob data, which waits for NiaDB.
- Tests: `MapTierListTests.cs`.

**Plan:** two lists side by side or switched: **EXP/h** and **mesos/h**, one row per map, built from `byMap` in the
history (1) plus the current session.

- **Rate** = total gained ÷ total *active* time on that map (auto-pause matters here), not an average of
  session rates, so a 5-minute visit doesn't count as much as a 2-hour one.
- Maps with under 10 minutes of data are listed under "Not enough data" at the bottom.
- **Tiers S/A/B/C/D** are relative to your own best map in the list: S ≥ 90 % of the best, A ≥ 70 %, B ≥ 50 %,
  C ≥ 30 %, D below that. There are no fixed numbers, because good EXP/h depends on level and class.
- **EXP is shown as raw EXP/h.** Raw EXP/h from level 30 and level 60 can't be compared (higher-level maps give
  more EXP per kill), so the tab has a **level filter**: only data recorded while you were in a level range
  counts.
  - Default: your current level and the 5 levels below it, e.g. at 57 only data from levels 52–57.
  - Change it with two boxes (*from* / *to*), or *All levels*.
  - Data without a level (before you set it, or older sessions) is left out while the filter is on. A line
    under the list says how many hours that is, so it's clear why a map is missing.
- A date range: last 7 days / 30 days / all.
- **Mesos/h** choice: picked-up mesos only, or **+ item value** (NPC or FM prices, same choice as goals),
  **− potions**. That is the same "worth" as the meso goal.
- Each row shows: tier, map, rate, hours played there, kills/h, and best mob if known (meowdb).
- Rows from old sessions without `byMap` are marked "≈".

## 7. Session history graph (History tab)

**Built** (2026-12-02). Where it differs from the plan below:

- `HistoryChart` (Core). By day there is a bar for every day in the range, also days without play. Profit below zero
  is drawn downward in red. The choices are kept in `History` in settings.json.
- Over the chart: the total (or, for the /h metrics, the rate over the whole range) and the number of sessions.
- Tests: `HistoryChartTests.cs`.

**Plan:**

- **Group by:** day (local time) or session.
- **Metric:** EXP gained, EXP/h, mesos picked up, mesos/h, profit, play time, levels gained.
- **Range:** 7 days / 30 days / 90 days / all.
- Bars, with a hover tooltip (date, value, maps played). By day, a session that crosses midnight counts on the
  day it started. The current session appears as the last bar, drawn lighter, and updates live.
- Clicking a bar (by session) shows that session's details: maps, drops, potions, deaths.
- Drawn with plain WPF shapes on a canvas, no charting library: it is a single bar chart, and a library would
  add size and a dependency for that alone.

## 8. EXP and meso goals (Goals tab)

**Built** (2026-12-02). Where it differs from the plan below:

- `GoalBook` (Core). Each goal keeps what earlier sessions added (`carried`) and what the running session has added
  so far; a new session (reset, or MapleTracker starting again, also after a crash) moves the second into the first.
  goals.json is saved with the 5-minute autosave, on changes and at exit, so a crash loses as little as the session.
- *Finish this level* is "reach 100%": done at the next level-up. *Reach X%* is for 1–99%. Both follow the level they
  were set at. *Reach level N* needs your level set and has an ETA only for the next level.
- ETAs: EXP goals use the rate time to next level uses; meso goals the session's worth per hour played.
- Excluded items are one list for all meso goals (`excludedItems` in goals.json), on the Goals tab.
- Potion use isn't read yet, so meso goals say "potion use not tracked yet".
- Shown in full panels too (a *Goal* row on the EXP or Profit panel), not only on the Overview and in compact mode.
- Tests: `GoalTests.cs`; amounts like "5M" are read by `AmountText`.

**Plan:** goals are kept in `goals.json` and add up **across sessions and restarts** until reached or removed. Each goal
also has *Count only this session* for short targets.

**EXP goal**, one of:

- Gain *X* EXP.
- Finish this level / reach *X* % of this level.
- Reach level *N*, once your level is set (1). The EXP still needed is known only for the current level, so the
  ETA uses an EXP table when one is available (meowdb) and otherwise says "N levels to go" without an ETA.

**Meso goal: "worth" of *X* mesos**, where worth is:

> mesos picked up
> \+ value of items looted (the *price option* below)
> − cost of potions used

- **Price option** for items: *NPC price*, *FM price*, or *best of both* per item, with NPC used as the
  fallback when an FM price is missing. Items with no price at all count as 0, and the goal says "3 items
  unpriced" so you know the number is low.
- Per item, *exclude from goal* (e.g. quest items you won't sell).
- Option: use the **inventory meso count** instead of picked-up mesos, when known. That includes NPC spending,
  so it is the true change in your wallet.
- Potion cost uses NPC buy prices from Settings → *Prices*. Until the quick-slot reader exists (README,
  Status), potions used is 0, and the goal shows "potion use not tracked yet".

**Display.** Progress bar with the current amount, the % done and an ETA at the current rate. It pauses with
auto-pause. The Overview tab (5) and compact mode (4) show a short version. When a goal is reached, panels flash
once and the goal is marked done with the date. There is no sound unless that gets added later.

**Tests:** worth calculation with each price option, exclusions, unpriced items, progress carried over a
restart, ETA while idle.

---

## Decisions

1. Meso goal: potions used are subtracted, and items are valued by the chosen price option (NPC/FM/best).
2. Tier list: raw EXP/h with a level filter.
3. Main screen: tabs in the existing settings window.
4. Idle threshold: the game's party-EXP AFK time. **Still to confirm the number**; 3 minutes until then.
