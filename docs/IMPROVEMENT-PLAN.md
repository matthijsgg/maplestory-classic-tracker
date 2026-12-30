# Improvement plan: reliable reading, potions, meowdb

A plan for an agent picking up this work without earlier context. Read [PLAN.md](PLAN.md) and the README first
for the overall design. Each step has its goal, what is known, what to build, how to test it, and what is done
when. Steps marked **needs the user** cannot be finished without them.

## Ground rules (enforced by tests: keep them passing)

- **No game interaction.** Only read the game window's pixels. All Win32 calls for the game window live in
  [Native.cs](../src/MapleTracker.Vision/Capture/Native.cs); `NoGameInteractionTests` fails if anything opens
  the game process, sends it input or messages.
- **Network only through the gate.** [GatedHttpClient](../src/MapleTracker.Core/Network/GatedHttpClient.cs) is
  the only code that may use networking APIs (`NetworkIsolationTests`), GET only, hosts in
  [AllowedHosts](../src/MapleTracker.Core/Network/AllowedHosts.cs) only (today just `meowdb.com`).
- **meowdb (NiaDB) rules** (https://meowdb.com/reuse, see [MeowDbClient](../src/MapleTracker.Core/MeowDb/MeowDbClient.cs)):
  nothing is fetched until the user records NiaDB's approval and switches it on; one request at a time, at
  least 10 s apart; User-Agent with tool name, project URL and contact; no cache-busting; stop on 429/403;
  credit "NiaDB" linked to the exact page used. The policy grants **no rights to item icons** ("property of
  their respective rights holders … nothing in this policy grants you any rights to them").
- Never send anything else anywhere. Diagnostics stay local.
- Don't commit unless the user asks. The working tree has many uncommitted changes (see "Current state").
- Pronouns for the user: they/them.

## Working with the project

- Build and test: `dotnet build`, `dotnet test` (from the repo root). Release: `powershell -ExecutionPolicy
  Bypass -File .\build.ps1` → `publish\MapleTracker\MapleTracker.exe` (check `MapleTracker` isn't running first).
- The user plays MapleStory Classic in a **1366×768** window and tests with the published exe and
  **diagnostics on** (tray menu). Output is in `%APPDATA%\maplestory-classic-tracker\`:
  - `diag.log`: one JSON line every 5 s while running: state, window, `read.PickupText` (every pickup line
    read in those 5 s, '?' = unknown glyph), `read.PickupCounted` (what was counted), `exp`, `mesos`, `drops`,
    `kills`, `map`, HP/MP. A line with `"started"` begins each run.
  - `diag-frames\frame-<time>-<reason>.png`: full-window screenshots at useful moments
    ([ScreenshotPolicy](../src/MapleTracker.Core/Diagnostics/ScreenshotPolicy.cs)).
  - `sessions.jsonl`: one summary per session.
- `samples/user/` (git-ignored) holds copies of frames used by tests and calibration manifests. Tests that
  need a sample skip when it's missing ([SampleReadingTests](../tests/MapleTracker.Vision.Tests/SampleReadingTests.cs)).
  Copy new frames from `%APPDATA%\...\diag-frames` into `samples/user/diag-frames` when you need them.
- Calibration tool ([tools/MapleTracker.Calibrate](../tools/MapleTracker.Calibrate/Program.cs)):
  `dotnet run --project tools/MapleTracker.Calibrate -- <command>`:
  `inspect <image>`, `read <image>` (what every reader sees), `pickup-lines <image> [--dist|--boxes|--art]`,
  `build-pickup <manifest.json> <out.json>` (pickup font templates from
  [pickup-font.manifest.json](../tools/MapleTracker.Calibrate/pickup-font.manifest.json) → 
  [pickup-font.json](../src/MapleTracker.Vision/Glyphs/pickup-font.json)), `build` (status-bar font).

## Current state (from the last session, not yet committed)

- **Game window detection:** [GameWindowLocator](../src/MapleTracker.Vision/Capture/GameWindowLocator.cs) ranks
  matches: process `MapleStory.exe` first, then a window titled exactly "MapleStory". It used to lock onto
  VS Code ("maplestory-classic-tracker - Visual Studio Code").
- **Pickup log counting** was rewritten: [PickupLogTracker](../src/MapleTracker.Core/Tracking/PickupLogTracker.cs)
  replaced the old text-overlap deduplicator, which counted messages 2× or more (one session: 98 kills /
  1,127 EXP counted vs 534 EXP on the bar).
  - [PickupLogReader](../src/MapleTracker.Vision/Readers/PickupLogReader.cs) now returns every text-like line
    with its grid row (`PickupLogLine(Row, Text)`; rows are 14 px apart on the learned grid phase).
  - The tracker finds how many rows the log moved up (0–8), follows each line by row, and counts it once:
    after a clean read (no '?'), after two reads that agree, or when it fades out (gone ≥ 3 reads and ≥ 1 s).
    Item names come from the reading with the most recognised letters.
  - Known limit: a new message identical to one that fades at the same moment can't be told apart.
- **Drops:** [DropTracker](../src/MapleTracker.Core/Tracking/DropTracker.cs) merges readings via
  [FuzzyText.SameName](../src/MapleTracker.Core/Parsing/FuzzyText.cs): '?' = 1–2 characters, a name with its
  start cut off joins the full name ("Bran??" → "Tree Branch", ≥ 4 known letters).
- **Map names:** `MapNames` treats I/l/1 and missing spaces as the same map ("Ground I" = "Groundl") in
  `TrackerSession.FeedMapName` and `KillTracker`.
- **Diagnostics:** `PickupCounted` added to `diag.log`.
- All 193 tests pass. **None of this has been checked against a live session yet** (step 0).

## Progress (2026-12-01, second session)

- **Step 1 built, waiting for a recording.** Tray menu "Record pickup log (3 minutes)" →
  [PickupRecorder](../src/MapleTracker.Vision/Diagnostics/PickupRecording.cs) saves `NNNNN.png` + `reads.jsonl`
  in `%APPDATA%\maplestory-classic-tracker\recordings\<start>\`. Since 2026-12-30 it also keeps every look at the
  log between reads (about 10 a second): `looks/NNNNN.png` + `looks.jsonl`, for measuring how the log scrolls;
  calibration tool `looks <folder>` shows how closely they follow each other. Replay: `PickupReplay` (same file), scored by
  [PickupScore](../src/MapleTracker.Core/Diagnostics/PickupScore.cs), test
  [PickupReplayTests](../tests/MapleTracker.Vision.Tests/PickupReplayTests.cs). Labelling: calibration tool
  `replay <folder> --list --sheet <prefix> --draft-truth`, then correct `truth.json` by hand and
  `--write-baseline`. truth.json is `{ "messages": [...], "baseline": { "right": n, "extra": m } }`; item names
  as the game shows them, cut names without the "..." ("Item 1 Green Mushroo").
- **Step 4 built, waiting for a live check.** [QuickSlotReader](../src/MapleTracker.Vision/Readers/QuickSlotReader.cs)
  reads counts 0–7 exactly in all sample frames (`QuickSlotReaderTests`); slots are keyed `r<row>c<col>` from
  the panel's top left (T = r0c3, V = r1c3). `diag.log` shows `read.QuickSlots` (`"r0c3 150"`, or
  `"r0c3 150 (read '15?')"` while a reading differs) and `read.QuickSlotsUsed`. 8 and 9 read as '?' and save a
  `quickslot-unknown-digit` frame: add their bitmaps to `QuickSlotReader.Digits` from that frame.
- **Step 2, mesos done:** `mesos.Check` in `diag.log` (`MesoCheck`: stretches between inventory readings
  without spending, inventory gain vs pickup sum, `Difference` > 0 = over-counted). **EXP done:**
  `kills.OverCountedExp` in `diag.log` (message EXP the bar never showed within `CreditExpiry`). Not shown in the
  overlay yet; a long unreadable status bar also lets credit expire, so read it next to `state`/`RawExp`.
- **Step 3, findings:** every pickup line in the saved diag frames now reads (apart from scenery in front);
  the '?' lines in `diag.log` come from reads that were never saved as frames, so step 3 needs a recording.
  Most common gaps: X/x split in two ("E??P", "??1 earned"), the digit after a 1 ("+1 ?"), Y cut at the line
  start. An m broken into "rn" can't be fixed in segmentation: in some frames the n of "earned" is pixel-identical
  to the right half of an m (tried and reverted). Fix item names with m through step 5d's closed vocabulary.

## Step 0: Check the pickup fix against a real session (needs the user)

Ask the user for a session of 10+ minutes with diagnostics on, then compare:
- `kills.Exp` (EXP from counted messages) with `exp.GainedSession` (status bar). They should be close; the
  message total may be a bit lower (missed messages) but must not be higher.
- `read.PickupCounted` with `read.PickupText` for each 5 s entry: one count per distinct message.
- The `drops` list: no near-duplicate names.
Fix what this shows before going on. Step 1 turns this check into a repeatable test.

## Step 1: Record and replay the pickup log (measure accuracy)

**Goal:** a number for pickup accuracy (counted vs truth), and a regression test for every later change.
For comparison, Meso Tracker (a commercial Classic tracker) reports "443 of 449 pickup lines (98.7%)" at
1366×768.

**Build:**
1. A diagnostics option "Record pickup log" (tray menu, off by default, stops by itself after ~3 minutes or
   ~200 MB). On every pickup read in [TrackerEngine](../src/MapleTracker.Vision/TrackerEngine.cs)
   (`TickAsync`, the pickup-log block) it saves:
   - the crop passed to `PickupLogReader.ReadAreaAsync` as PNG, under
     `%APPDATA%\maplestory-classic-tracker\recordings\<start time>\NNNNN.png`;
   - one JSON line in `reads.jsonl`: time, the area rectangle, frame width/height, the lines read
     (row + text) and the events counted.
   Local only, like the other diagnostics.
2. A replay test in `MapleTracker.Vision.Tests`: for each recording under `samples/user/recordings/*` (skip if
   none), run a fresh `PickupLogReader` + `PickupLogTracker` over the crops in order, with the recorded times
   (FakeTimeProvider) and areas. Compare the counted events with `truth.json` in that folder: the messages that
   really appeared, in order (`"Exp 10"`, `"Mesos 14"`, `"Item 1 Tree Branch"`). Report counted-right,
   missed and extra; fail if accuracy drops below the recorded baseline.
3. Labelling: build `truth.json` by looking at the crops (each message appears at the bottom row once).
   A helper command in the calibration tool that writes a contact sheet of the crops' bottom rows makes this
   quicker. Check the result with the user if unsure.

**Done when:** at least one real recording with truth is in `samples/user/recordings`, the replay test passes,
and the accuracy is written down (README or this file).

## Step 2: Cross-checks between independent readings

**Goal:** notice over- and under-counting automatically, in diagnostics and (subtly) in the overlay.
- EXP: [KillTracker](../src/MapleTracker.Core/Tracking/KillTracker.cs) already matches message EXP against
  status-bar EXP (`_messageCredit`, `_barUnexplained`). Credit that expires unmatched (`CreditExpiry`, 20 s)
  is message EXP the bar never showed: count it as `OverCountedExp` in `KillStats` and `diag.log`.
- Mesos: while the inventory is open, [MesoTracker](../src/MapleTracker.Core/Tracking/MesoTracker.cs) knows the
  real meso total. Between two inventory readings with no spending in between, the pickup sum should equal the
  increase. Log the difference.
- Tests: Core unit tests with FakeTimeProvider.

## Step 3: Fill gaps in the pickup font

**Goal:** fewer '?' in pickup lines, so lines are counted sooner and named right.
- Gather lines with '?' from `diag.log` (`read.PickupText`) and the `*-pickup-unrecognized.png` frames.
- For each frame, check with `pickup-lines <image> --dist --boxes` which glyphs fail: a missing template, or
  wrong cutting (known: "m" often comes out as "rn", "Y" or "T" cut at the start of a line behind scenery).
- Add the frames with their correct text to `pickup-font.manifest.json`, rebuild with `build-pickup`, and add
  the cases to [PickupFontTests](../tests/MapleTracker.Vision.Tests/PickupFontTests.cs). Segmentation fixes go
  in [ShadowTextLines](../src/MapleTracker.Vision/Glyphs/ShadowTextLines.cs).
- Measure with step 1's replay: the share of clean (no '?') readings should go up and accuracy must not drop.

## Step 4: Quick slot reader (counts and icons; local)

**Goal:** read each quick slot's stack count and icon. Potion *tracking* (step 5) uses this, and stays off
until the meowdb link is on (the user's requirement). Until then, only log the slot counts in `diag.log`.

**Known from the user's frames** (1366×768, e.g. `frame-20261201-154705-pickup-unrecognized.png`):
- The panel sits right of the chat box, above the bottom buttons: about x 935–1085, y 624–700. It has 4×2 slots
  (it may be expandable to 3 rows), pitch 35 px across and 34 px down. Find it, don't hard-code it.
- **Item slots** have a border in exactly `#798396`: a top run 26 px wide, 2 px side walls, a rounded 4-row
  bottom. Skill slots have black outlines and action slots (Z/X) are pink, so the border depends on content.
  Icons can cover part of the border (the meat in slot T crosses the top border), so allow gaps in the run.
  Seen: slot R top border at y=630 and slot V at y=664.
- **Count digits** are drawn pixel-exact: 9 rows tall, fill colours by row from the top `#FFFFFF` ×4,
  `#EEFFFF`, `#DDEEFF`, `#BBDDFF`, `#AACCFF`, `#99CCFF`, and a pure `#000000` outline. They sit at slot top +20
  to +28 (slot T: rows 650–658; slot V: 684–692), starting 2–3 px left of the top border run. A mask of "fill
  colour matching its row, next to black" separates them from icon and slot background (`#F8F9FA`). Classify by
  exact bitmap templates; no OCR needed.
- **Digit samples:** across the diag frames slot T counts 152 → 151 → 150 (meat) and slot V 247 → 242
  (Lemon). That covers 0–7; **8 and 9 haven't appeared yet**. Read unknown digits as '?', and save a frame
  (new ScreenshotPolicy reason `quickslot-unknown-digit`) so they can be added later.
- Icon: the slot's inner 26×28 area, with the digit rows and the faint key letter (top left) masked out.

**Build:**
- `QuickSlotReader` in `MapleTracker.Vision/Readers`: `Find(frame)` → slot rectangles, and per slot a read →
  `(SlotIndex, Count?, IconPixels)`. Find it in `TrackerEngine.FindAsync` alongside the minimap and inventory
  (every ~10 s), read it through a `ChangeGate` (about every 1 s).
- Digit templates: a JSON file built from the frames above (a `build-quickslot` command in the calibration
  tool), or hard-coded bitmaps if simpler, since the font is pixel-exact.
- Counts must be read the same twice before they count (as `MesoTracker.FeedInventory` does).
- Tests: Vision tests on the sample frames (expected 150/242, 152/247, etc.), skipped when samples are missing.

**Done when:** `diag.log` shows the right counts per slot through a session, including a decrease when the
user uses a potion.

## Step 5: meowdb integration (needs the user first)

> **Dropped (2026-12-13):** meowdb was never switched on and has been removed from MapleTracker (client, settings,
> host and tab). Kept for the record only.

> **Replaced (2026-12-04)** by [MAPLESTORY-IO-PLAN](MAPLESTORY-IO-PLAN.md): monsters, maps, NPC prices, item names,
> potion data and icons now come from maplestory.io's game data, and potion tracking (5c) is its step 6. 5b–5d below
> won't be built from meowdb. meowdb stays only as a possible Free Market price source, once NiaDB approves.

### 5a. Permission (needs the user)
**Status: the user sent the request on 2026-12-01; waiting for NiaDB's answer.** Ask the user what NiaDB
approved (and for which items below) before starting 5b. Once approved, the user enters their contact email
in Settings (`ConfirmPermission(contactEmail)`) and switches meowdb on. The project URL in the User-Agent is the
constant `AppInfo.ProjectUrl`; the status stays `MissingContactDetails` until the contact passes
`MeowDbStatusRules.IsEmail`.

Nothing below can be fetched until then: in the user's settings `PermissionGranted` is false and the contact
is empty. NiaDB only takes requests from projects that are live (a public page or repo). The user
emails contact@meowdb.com, subject `Permission request: <project name>`, with: Project name, Live URL, What it
does, the User-Agent the tool sends. The request should ask explicitly about:
- fetching map, monster and item pages (one every 10 s, cached);
- the list of Use items of subtype Food and Potion
  (https://meowdb.com/msclassic/item-db/use?subtype=Food%2CPotion). **That page builds its list in the
  browser:** the HTML as downloaded ignores the filter and lists scrolls, so ask which data URL may be used;
- downloading **item icons** from `cdn.meowdb.com` (`https://cdn.meowdb.com/icons/<game item id>.png`) and
  keeping them locally, only to recognise quick slot icons, never shown or shared. The policy grants no rights
  to icons, so this needs an explicit yes.
Only continue with 5b–5d for what NiaDB approves.

### 5b. Data access
- Today the client only fetches pages ([MeowDbClient](../src/MapleTracker.Core/MeowDb/MeowDbClient.cs),
  cached by [PageCache](../src/MapleTracker.Core/MeowDb/PageCache.cs)); **nothing parses them and nothing
  calls the lookups yet.**
- Item pages are `item-db/<db id>` (a small number, not the game item id). Map pages need a 9-digit map id;
  how to get from a minimap name to a map id is unknown: find out from the approved data.
- Icons: add `cdn.meowdb.com` to `AllowedHosts` (exact host), add a byte-array GET to `GatedHttpClient` (image
  Accept header, same rules, same 10 s pacing and User-Agent), cache icons on disk like pages. Update
  `NetworkIsolationTests` and `GatedHttpClientTests`.

### 5c. Potion tracking
- Potion catalog: **done, from the player's own CSV** (2026-12-02).
  [ConsumableCatalog](../src/MapleTracker.Core/Pricing/ConsumableCatalog.cs) holds each potion and food's name,
  type, effect (HP/MP, %, buffs and their minutes), NPC sell price, shops and optional game item id (= icon file
  name). The player uploads it as a CSV (*Prices → Import potions & food CSV*, format in
  [ConsumableCsv](../src/MapleTracker.Core/Pricing/ConsumableCsv.cs), same conventions as `PriceCsv` and
  `MonsterCsv`); it's stored in `consumables.json` on their PC. The app holds no item data of its own and never
  parses meowdb pages for it. `PriceBook.Get` fills in what the player's own prices leave empty.
- **Buy price = the shop you restock at.** Food is sold by several shops at different prices, so an item has a
  `Shops` list ("Henesys Market: 50 | Ellinia: 48", the map as the minimap shows it) instead of one price. When
  a quick-slot count rises (`ConsumableTracker.Restocked`) while the minimap shows a map where one of its shops
  stands, that shop is remembered (`ConsumableCatalog.Restocked`, saved). Its price is the item's cost; before
  any restock, the cheapest shop. A rise on a map without a shop (a pickup while hunting) changes nothing.
- **Shops are still empty** in the player's list: they fill them in themselves (or later from meowdb item pages
  in 5b, once NiaDB approves, by importing the same CSV). Until then, potion cost comes only from buy prices
  typed in on the Prices tab.
- Icon matching: compare a slot's icon pixels with each catalog icon over the icon's opaque pixels (alpha > 0),
  skipping the masked digit and key-letter areas; take the best match only if it clearly beats the second.
  Cache the result per slot until the slot's icon changes.
- Feed [ConsumableTracker](../src/MapleTracker.Core/Tracking/ConsumableTracker.cs) through
  `TrackerSession.FeedPotionCount(item, count)`, which exists but is never called. A drop in count is use; a
  rise (picked up, bought, moved) is not. A slot whose icon changes starts over. Potion cost already flows
  into profit via the price book's NPC buy price.
- Only active while meowdb is on and the catalog is loaded; otherwise step 4 only logs counts.

### 5d. Closed vocabulary for drops and mobs
- From the current map's page: its mobs (with EXP, for `TrackerSession.MobsForMap`, which names kills in
  `KillTracker`) and each mob's drops. That gives a short list of real item names per map.
- Snap read item names to that list (`FuzzyText.SameName` plus a small edit distance); a name that fits none
  is kept as read, marked unrecognised. This also completes names the game cuts off ("Green Mushroo...").
- Show the NiaDB credit, linked to the exact page, wherever this data appears.

## Order

0 → 1 → 3 and 4 (independent) → 2 → 5 once the user has NiaDB's answer. Rebuild the release after each step
the user wants to try, and tell them what to check in `diag.log`.

## Decisions for the user

1. ~~Send the NiaDB permission request (5a).~~ Sent 2026-12-01; pass on NiaDB's answer when it comes.
2. If NiaDB doesn't allow icons: the user wants potions only through meowdb icon matching. Ask whether
   naming each slot's item by hand (from the meowdb potion list) is acceptable instead.
3. Play sessions with diagnostics on (and recording, step 1) to collect data, including potion counts with
   8s and 9s in them.
