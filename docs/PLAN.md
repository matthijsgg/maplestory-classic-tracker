# Plan

## Goals

An overlay for MapleStory Classic World (windowed mode) that tracks EXP rate, mesos, drops, leveling and profit.
It must:

- read only the game window's pixels: no memory access, no injection, no input of any kind
- never send data anywhere (see README, "What it never does")
- find UI elements wherever they are, at any resolution or UI size, with keyboard or controller

## Projects

| Project | Target | Contents |
|---|---|---|
| `MapleTracker.Core` | net10.0 | Pure logic: text parsing, trackers, EXP math, prices, settings, meowdb client, network gate |
| `MapleTracker.Vision` | net10.0-windows | Pixels to readings: window locator, screen capture, landmark finder (Windows OCR), digit reader (glyph matching), readers |
| `MapleTracker.App` | net10.0-windows (WPF) | Main window (status and settings; closing it exits), tray icon, overlay panels, stats window, edit mode |
| `tools/MapleTracker.Calibrate` | net10.0-windows | Builds digit templates from screenshots; prints what the readers see in a screenshot |

## Reading the screen

1. **Locate the window.** Find the game window by process name or window title (configurable, since Steam and Nexon
   builds may differ). Read it only while it is the foreground window and not minimized.
2. **Capture.** Copy the window's client area from the screen (GDI BitBlt). Nothing is sent to the game process.
   The overlay windows are excluded from capture (`WDA_EXCLUDEFROMCAPTURE`), so they never confuse the readers.
   Windows Graphics Capture was rejected because Windows 10 draws a yellow border around the captured window.
3. **Find (every ~10 s, or when a reading fails).** Windows OCR on the whole frame locates landmarks by their
   text: `EXP`, `HP`, `MP`, `LV.`, `MINI MAP`, `meso`, and pickup-log lines. Positions are not hard-coded.
4. **Read when changed (checked every 250 ms, read at least every 1 s).** Only the small regions found in step 3
   are copied from the screen, each on its own. A cheap fingerprint of each copy (text-edge pixels: light,
   unsaturated pixels next to clearly darker ones, counted per 4×4 cell) is compared with the previous copy, and
   the expensive read only runs when it changed:
   - Status bar, inventory mesos, minimap name: any change. They are read once more after a change, because the
     trackers only accept a new value once it has been read twice.
   - Pickup log: only *new* text-edge pixels count, so fading messages don't trigger a read but a new message
     (or the log scrolling up) does. It sits over the game scene, so moving name tags can also trigger; after
     8 reads in a row that found nothing new, it reads at most every 750 ms until something is found.
   - Every area is still read at least every second (minimap: 10 s; inventory: 5 s), so nothing is read less
     often than before. diag.log shows checks, reads and read time per area.
   - Status bar numbers use a small pixel font that general OCR misreads. A **glyph reader** reads them instead:
     it picks out light, unsaturated "ink" pixels, splits them into characters, scales each one to a fixed grid,
     and matches it against digit templates. This works at any resolution and UI size.
   - The pickup log and map names use a normal font: Windows OCR on a cleaned-up crop.
5. **Validate.** EXP number and percent must agree. Values must change plausibly. A level-up must be seen twice.
   Readings that fail are dropped, and the last good value is kept.

## Trackers

| Tracker | Source | Accuracy |
|---|---|---|
| EXP/hour (last 5 min and session), time to level, level-ups | Status bar EXP number and % | Exact |
| EXP needed per level | Learned from your own screen (EXP ÷ %), refined with every reading. No external table needed | Converges to exact |
| Mesos: net | Inventory meso count, when the inventory is open | Exact |
| Mesos: gross pickups | Pickup log | Best effort (can miss lines while looting heavily) |
| Drops per item | Pickup log | Best effort |
| Profit | Net mesos + NPC value of drops − potion cost | Prices are typed in by you, or come from meowdb once approved |
| Consumables | Potion counts on quick slots | Needs controller-mode screenshots |
| Map / mob info, NPC vs Free Market price | meowdb | Needs NiaDB approval |

NPC prices come from meowdb item pages, looked up the first time an item is looted and then kept on this PC for
90 days (monster and map pages: 7 days). A one-time download of every item was considered and not done: meowdb's
reuse policy treats copying a whole catalog as a separate permission, and it would take about 5.5 hours at one
request per 10 s. If NiaDB offers an export, that can replace the lookups. Free Market prices change much faster
and will need their own, shorter refresh once NiaDB says which data to use.

## Overlay

- One small panel per tracker. Panels are transparent, click-through, never take focus, and stay out of captures.
- Panels are positioned relative to the game window and move with it. They are hidden when the game is not in front.
- Edit mode (tray icon, or Ctrl+Shift+F10): panels get a border and can be dragged, and you can show or hide each one.
  Leaving edit mode saves the layout.
- The settings window has meowdb access (locked until approval is confirmed), the game window match and prices.

## Findings from the screenshots so far

- Windows OCR finds landmarks (`LV.`, `EXP`, `HP`, `MP`, `MINI MAP`) but misreads the small pixel digits, even
  when they are perfectly clean. Hence the glyph reader for numbers.
- Classic draws the status-bar brackets in lime green (`#99cb32`), so the digit reader goes by brightness and
  not by colour. Labels are read as letters and ignored by the parser.
- Thousands separators and the decimal point look alike. The parser ignores separators, and the EXP percentage
  always has two decimals.
- Pickup messages fade within seconds and sit over the game scene, so they are checked 4 times a second and read
  as soon as a new one appears, while still bright. (How fast they fade in Classic hasn't been measured.)
- Windows OCR results depend on the installed OCR language (the tracker prefers English, else any Latin one), and
  English and Dutch OCR misread the small labels differently ("rn•nl map" vs "mml map" for MINI MAP). The sample
  tests run with every installed OCR language; the Calibrate tool takes `--lang`.
- `WDA_EXCLUDEFROMCAPTURE` fails (error 8) for per-pixel transparent windows (WPF `AllowsTransparency`) on
  Windows 10, so the first panels showed up in every capture: they covered the pickup log, and their "You received
  EXP" and "Mesos" text was taken for the status bar and the inventory. Panels are now normal WPF windows made
  layered with one opacity and a colour key (`OverlayWindows`); WPF strips `WS_EX_LAYERED` from those, so a hook
  keeps it. A failure to hide a window is logged in diag.log.
- The status bar labels are found by OCR at different passes depending on size and language; the EXP label that
  has HP and MP next to it wins, and a layout that reads is kept over a new one that doesn't.
- Classic's inventory shows the mesos as dark digits in a white field with a tiny "MESOS" label right of it. OCR on
  the whole window reads the number but not the label, so numbers in a white field are found first and the label
  is checked enlarged. The number reads best at its own size with dark pixels kept only.
- The minimap names (white, outlined, on a light panel) read best with only the brightest pixels kept; plain
  enlargement drops the thin "II". Text from a window over the minimap ("ITEM INVENTORY", tab names) is rejected:
  names are two left-aligned, not all-caps lines right of the map icon.
- At 1366×768 the first templates read 9 as 8; 8 live frames were added to the templates (4 were first held out
  and read correctly).
- Classic's pickup log (1366×768) is a 9-pixel bitmap font, white with a 1-pixel dark shadow down-right, fading
  over the game scene. Windows OCR reads it as noise ("Yau frag gafrrgd") however it is cleaned up or enlarged.
  The glyph reader reads it instead (`ShadowTextLines`, `pickup-font.json`): a pixel is ink when its shadow is
  clearly darker, which removes clouds and sky; lines are found where ink reaches the window's right edge; pieces
  of a letter that the mask breaks apart are joined by rules about the 2-column letter spacing. An m broken into
  "rn" can't be told from "rn" ("rnesos" is read as mesos). The threshold is tight (0.13): characters without
  a template come out as '?' instead of a look-alike digit, so such lines are dropped. Diagnostics log every line
  read, '?' included, and save "pickup-unrecognized" screenshots; `Calibrate build-pickup` adds them to the font.
- A second session showed two more things. Over grass, leaves and hay the shadow rule alone also keeps sharp
  scenery edges, which joined the lines into one tall band: the mask now also requires white-ish pixels
  (luminance minus saturation ≥ 90; faded text over blue sky is ≈ 110, scenery ≈ 40), and the lines are cut on
  the log's fixed grid (14 rows apart, the bottom line 162 rows above the window's bottom, learned from lines that
  read). And most item names contain capitals that had no template yet ("?ree ?ranch"): item lines whose
  quantity and "earned" read cleanly now count with '?' in the name, and the drop list merges spellings that
  differ only in '?'.
- The log's font is Arial 12px without anti-aliasing (identical pixel for pixel to rendered Arial; letter
  spacing differs by a column here and there). `PickupSynth` (in Calibrate) draws every letter and digit that
  way, white with a black shadow, over plain grass, dirt, sky and cloud colours at three fades, and cuts them with
  the same mask and line code as live frames, so the templates have the live artefacts. Check: the drawn font
  alone reads 475 of 536 live glyphs right, 57 unknown, 4 wrong (I/l, which are the same bar in Arial and are
  told apart by their neighbours, and one g/q). `Calibrate synth-read "<line>"` reads any line drawn that way:
  unseen item names read correctly over grass, dirt and sky; over near-white clouds W, N, A and U can break apart.

## Needs live data

See README, "Status".
