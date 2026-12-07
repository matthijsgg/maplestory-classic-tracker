# Plan: read the pickup log better in every scenario

A step-by-step plan, written so that an agent without earlier context can execute it. Background:
[LOW-CONTRAST-RESEARCH.md](LOW-CONTRAST-RESEARCH.md) (what other trackers do), [IMPROVEMENT-PLAN.md](IMPROVEMENT-PLAN.md)
(record/replay, the font, cross-checks) and the README's Status table. The ground rules from IMPROVEMENT-PLAN still
hold: only read pixels, no network outside the gate, diagnostics stay local, and pronouns for the user are they/them.

**Where this runs:** `MapleTracker.Vision` and its tests target `net10.0-windows`. Build and test on Windows
(`dotnet build`, `dotnet test`). Steps marked **needs the user** need recordings from their game.

## The aim, in numbers

Measured per scenario (below) on recorded sessions, with `PickupReplay` + `PickupScore`:

- **Wrong: 0.** A misread amount or the wrong item is worse than a missed line, because the cross-checks repair
  misses (status bar, inventory) but not wrong values. Every step must keep this at 0.
- **Counted ≥ 99% of lines at 1366×768** in every scenario except big parties. Meso Tracker claims 98.7% (443 of
  449).
- **1920×1080 within 2 points of 1366×768** (today: about 75% of it).
- **Parties of 3+: ≥ 95%** of the lines that were on screen for at least 0.3 s.

## The scenarios

Every change is measured against all of these, not just the one it targets:

| # | Scenario | What goes wrong now |
|---|---|---|
| S1 | Dark/plain backgrounds (caves, dungeons) | Little; baseline |
| S2 | Busy colourful scenery (grass, hay, leaves) | Lines merge into bands; scenery is read as '?' |
| S3 | **Bright, low contrast** (clouds, sky, snow, beach, sand) | '\' strokes drop out, so W, N, A, X and m break into pieces and read as '?' |
| S4 | Something in front of the log (mobs, players, name tags, damage numbers, skill effects) | Letters are missing or extra; an amount turns into '?' |
| S5 | Fading lines (last seconds on screen) | Weak shadow contrast; the line is lost before it is read |
| S6 | Fast scrolling (party, fast mobbing, many drops at once) | Lines scroll past between reads; identical lines are confused |
| S7 | Yellow lines (party kills, party bonus) | Separate mask; olive and yellow scenery |
| S8 | 1920×1080 stretched mode | Shrinking back blurs letters; about 3 in 4 lines |
| S9 | Item names (long, cut off "…", rare letters, I/l, m/rn) | Fuzzy names, duplicates in Drops |

---

## Phase 0: Measure first

Nothing below can be judged without this, so it comes first.

### 0.1 Synthetic stress bench (no user needed)

**Build:** a `stress-pickup` command in `tools/MapleTracker.Calibrate`, plus `PickupStressTests` in
`MapleTracker.Vision.Tests`.
1. **Font atlas as data.** Render every character the log can show once with `PickupSynth`: Arial 12px,
   `SingleBitPerPixelGridFit`, with its advance width and ink bitmap. Save it as
   `src/MapleTracker.Vision/Glyphs/pickup-atlas.json` (embedded resource). Phase 1 needs the same atlas. Check it
   pixel for pixel against 3 live lines from `samples/user`, as PickupSynth's comment says was done for a subset.
   Note: GDI uses no kerning, so a line is just glyphs at their advances. Verify the gap between words against a
   live frame.
2. **Compose test lines:** the text (a random meso/EXP/bonus amount; item names from the maplestory.io cache, long
   and short, with "x1"…"x100" and each tab) in white or yellow, with its 1px black shadow down-right, alpha-blended
   at fade ∈ {1.0, 0.8, 0.6, 0.4}. Paste them on:
   - plain colours (the PickupSynth list),
   - **real background crops**: cut 200×120 patches with no log text from `samples/user/diag-frames` (sky, clouds,
     snow, sand, grass, hay, cave). Keep these in `samples/` (git-ignored); the test skips without them;
   - occluders (S4): paste random sprites or rectangles from the same frames over 0–40% of the line, sometimes
     covering digits;
   - S8: draw at 1366×768, stretch to 1920×1080 with the game's Catmull-Rom filter (`StretchModel` already models
     it), and shrink back the way `GameView` does.
3. **Score:** per scenario and fade, count *right*, *rejected* ('?' or no parse) and **wrong** (parses with a
   different value). Print a table, and write `stress-baseline.json`.

**Test:** `PickupStressTests` fails if *wrong* > 0 or *right* falls below the baseline in any cell.

**Done when:** the table for today's reader is committed to this file, as the "before" numbers.

### 0.2 Real recordings per scenario (needs the user)

Ask the user for one *Record pickup log* (3 minutes) per scenario, with diagnostics on:
- S1 a dungeon;
- S2 Henesys hunting grounds;
- S3 Orbis/clouds, El Nath/snow and a beach;
- S4 a busy map with other players;
- S6 a duo or trio party;
- S8 one in the 1920×1080 mode.

Label `truth.json` with `replay --draft-truth` (IMPROVEMENT-PLAN step 1). Put them under
`samples/user/recordings/<scenario>-<date>/`.

**Done when:** `PickupReplayTests` reports right/missed/extra per recording, and the numbers are written here. Later
phases are kept only if they move these numbers and never add an *extra*.

---

## Phase 1: Read lines by synthesis (S3, S4, S5, S7)

The biggest single change. Instead of cutting glyphs and classifying each one, **draw the line you expect and see
how well it explains the pixels.** jcsoutherland's `logmatch.ts` does this.

**Build** `Glyphs/LineMatcher.cs`:
1. **Mask with three kinds of pixel**, from `InkMask.ShadowedText` (white or yellow). For each atlas glyph pixel,
   its role is *shows* (its down-right neighbour isn't ink), *self-shadowed* (its shadow falls on its own ink:
   **don't care**) or *background*. Precompute the roles per glyph. Self-shadowed pixels are exactly the '\' stroke
   pixels that vanish on bright maps (S3), so they no longer count against a match.
2. **Hypotheses:** a fixed layout from the right edge (the `)`'s right column, ±1 px), times a row offset (±2 around
   the grid row):
   - `You have gained mesos (+#…#)`, `You received EXP (+#…#)` and `Bonus EXP for PARTY (+#…#)`, with 1–7 digits;
   - `… x#…# earned. (Etc|Use|Setup|Equip|Cash)`, with 1–3 digits;
   - the non-pickup lines we know (inventory full, "You can't get anymore items.", quest lines) as *reject*
     hypotheses, so they are recognised rather than half-matched.

   Take the wordings from `PickupPatterns` (settings), so that a changed wording follows the settings.
3. **Score** = hits ÷ (expected *shows* pixels + extra ink inside the hypothesis box). Pick the best hypothesis.
   Require the fixed words to score ≥ 0.35 overall, and the **8 characters on each side of the digits ≥ 0.6**. That
   way a mob over the start of the line (S4) doesn't matter, but the part that decides the amount must be clear.
4. **Digits:** per cell, score 0–9 and accept only when **best ≥ 0.55 and best − second ≥ 0.12**. With the wrong
   digit count the words don't line up, so the count is decided by the words. A leading 0 is rejected.
5. **Brightness:** return the mean luminance of the hit pixels. Phase 3 uses it.
6. Calibrate the thresholds on the Phase 0 bench. They are a starting point from jcsoutherland, not ours.

**Wire it in:** in `PickupLogReader.ReadAreaAsync`, run `LineMatcher` first on each grid row that has ink. Use the
current glyph reader only for rows it rejects. Keep the result type (`PickupLogLine`), adding `Score` and `Lum`.

**Tests:** new `LineMatcherTests` on the bench and on `samples/user` frames. Every case in `PickupFontTests` must
still read the same or better.

**Done when:** the bench shows S3/S5 *right* up a lot with *wrong* still 0, and the replay doesn't drop on any
recording.

## Phase 2: Item names in pixel space (S9, S3, S4)

**Build** in `LineMatcher`: once the ` x# earned. (Tab)` suffix is placed, the name ends at a known pen position.
Score candidate names, drawn leftwards from there, the same way:
- **Likely names**, with a head start of +0.05: items already counted on this map (from `sessions.jsonl` per map;
  maplestory.io has no drop tables) and this session's Drops. This list improves itself as you play.
- **Width-filtered all items:** every maplestory.io item that can drop (Etc, Use, Equip, Setup; not Cash) whose
  rendered width puts its first letter within ±3 px of the leftmost ink before a gap of 6+ px. Precompute widths
  once per game-data build.
- **Cut names:** the game shortens long names with "…". Add the hypothesis `<prefix>...` for each name longer
  than the log's limit. Work out the limit from live frames (the longest uncut name seen).
- Accept at score ≥ 0.6 with a lead ≥ 0.1. Otherwise return the amount and tab with the name unread, and let the
  glyph reader name it (today's path, through `ItemNameMatcher.Snap`).

**Tests:** names with I/l, m/rn, W/N/A; names half covered; the same name at fade 0.4; two names that differ by one
letter (the lead rule must reject a close call).

**Done when:** Drops shows no near-duplicate names over the S3/S4 recordings, and *wrong* is 0.

## Phase 3: Following the log (S5, S6)

`PickupLogTracker` follows lines by row. Make it surer:
1. **Brightness decides "new".** Lines only fade. In `Shift`:
   - a slot counts as new only if its line is **fresh** (mean luminance ≥ ~165 at full white; calibrate);
   - a line at the same row that got **brighter by > ~70** is a new line, not the old one.

   This fixes the known limit in IMPROVEMENT-PLAN: a new message identical to one that fades at the same moment.
2. **Learned right edge** (instead of `RightMargin = 45`): the median `)` column of lines that parsed, kept like the
   grid phase. A row whose ink doesn't reach that edge (±1 px) is not a log line (a mob, a player, a sign), which
   removes most of S2/S4's junk rows before they are read.
3. **Kill + bonus pairing:** in a party a white or yellow EXP line is followed by one bonus line. Use the pair as
   one unit when shifting: two rows that move together.
4. **Shift by evidence, not by one row:** score every shift 0–8 the way `LogFollower.shift` does. Add +1 for each
   read text that lines up, −1.5 for each mismatch, and −1 for each "new" slot that is empty or faded. Keep the best.

**Tests:** Core tests with fake readings: identical lines in a row; a line fading while an identical one arrives;
2–5 new lines between reads; a bonus line missing.

## Phase 4: Use more than one frame (S4, S5, S6, S3)

The text stands still while mobs, players and parallax scenery move behind and in front of it. So a line that is
unreadable in one frame is often readable in the next.

1. **Accumulate evidence per line, not votes.** For each followed line keep, per hypothesis (kind, amount, name),
   the *sum* of its scores over the frames it was seen in. Accept once the best is clearly ahead and its parts pass
   the Phase 1 thresholds in at least one frame. This beats "two reads that agree", which fails when two reads each
   have a '?' in different places. Per digit cell: sum the 0–9 scores over frames; per name: sum the candidate scores.
2. **Snapshot queue:** when the gate sees a new bottom line, copy that row's pixels at once (about 1 KB) into a
   queue (≤ 60 rows, ≤ 30 s). Read later if reading is busy. Copy it again on the next 3 checks while it is on
   screen, so step 1 has frames to sum. This is jcsoutherland's `logqueue.ts`.
3. **Clean background plate** (no other tracker does this). While the camera stands still (common at a training
   spot), the scenery behind the log is the same in every frame. Learn it per pixel in the log area from frames
   where that row has no line (lines fade after a few seconds). Use the median of the last N such frames, and
   reset it when a fixed test patch outside the log changes. With a plate, text = pixels that differ from it, which
   separates white text from white clouds (S3) almost perfectly. Add it as a fourth pixel test in the mask: *ink if
   it differs from the plate by > X and is brighter*, used only when the plate is fresh.

**Tests:** replay tests on the S4/S6 recordings; on the bench, the same line on 3 backgrounds shifted by parallax,
each frame unreadable alone.

## Phase 5: Stretched 1920×1080 mode (S8)

Today the copy is shrunk to 1366×768 and then thresholded, so the blur from the game's stretch becomes broken
letters. `StretchModel` already knows that blur exactly, from the quick-slot work.

**Build:** for S8, match lines **in the stretched picture, in grey levels**:
1. Draw the hypothesis line (text + shadow, at an estimated fade) at native size.
2. Blur it with `StretchModel.Blur` to window pixels. Composite it over a background estimated from the pixels just
   above and below the row.
3. Score it by normalised correlation with the captured (unshrunk) pixels of that row.

This needs the row copied at window size. Add a path in `GameView` that returns the unshrunk crop for the log rows.
Do it only for rows that Phase 1 rejected on the shrunk copy, because it costs more.

**Done when:** the S8 recording is within 2 points of S1–S3 at 1366×768, *wrong* 0.

## Phase 6: Capture fast enough (S6)

1. **Burst mode in the gate:** after the pickup gate sees a new line, check every 33 ms for 2 s, then go back to
   `ChangeCheckIntervalMs`. Copy only the log area (small), and look only at the bottom 3 rows for "new line".
2. **Measure read cost** per line in `diag.log` (`PickupReadMs`). With line synthesis, an amount line should take
   well under 1 ms. If a whole read is more than about 30 ms, read only new or unresolved rows, not the whole log.
3. If BitBlt is too slow or misses frames at 30 Hz, consider `Windows.Graphics.Capture` for the log area (it
   delivers frames as they are drawn). It still only reads pixels, so it stays inside the rules. Add it to
   `NoGameInteractionTests`' allowed list only if it really needs no process access.

**Done when:** the party recording (S6) reaches ≥ 95% of lines that were on screen ≥ 0.3 s.

## Phase 7: Use what the game data says as a tiebreaker (S4, S6)

Only where the pixels are already *nearly* decisive, never to invent a value:
- **EXP per kill** on this map is known (maplestory.io monsters × the event multiplier `KillTracker` detects).
  When a digit cell's best and second are both above 0.55 but closer than 0.12, and exactly one of the two gives a
  known EXP amount, accept it, and mark it in diagnostics (`prior-resolved`). Same for party shares (the share bands
  from PARTY-EXP-PLAN).
- **Mesos:** no exact list, but a meso amount far above anything the map's monsters drop (e.g. > 50× the map's
  median meso line) is held until a second frame confirms it.
- The bench must show this adds no *wrong*. Otherwise drop it.

## Phase 8: A better fallback for what's left (all)

After Phases 1–4, what's left goes to the fallback. Today that is Windows OCR on a luminance threshold, which fails
on bright maps.
1. **Cheap:** give Windows OCR the shadow mask instead: black on white, 3× nearest neighbour, 6 px white margin
   (jcsoutherland's `shadowText`). Keep the old image as a second try.
2. **Optional:** a local neural line reader. Either PaddleOCR PP-OCRv5's English recogniser (Apache-2.0) through
   `Microsoft.ML.OnnxRuntime`, run on the raw colour row (jcsoutherland measured 68% of full lines vs 48% on a
   thresholded image), or a small CRNN trained only on the Phase 0 bench's synthetic lines (unlimited labelled
   data, our exact font). The model ships with the app; nothing is fetched at run time unless it goes through the
   gate and the allowlist.
3. A fallback result is never trusted alone: its amount counts only if the bar or the inventory cross-check agrees,
   or two fallback reads agree.

## Phase 9: Help the user help the reader

- Tell the user in the overlay or the Overview page when the game runs in the stretched mode ("1366×768 reads
  best"), and when the log area has been covered for over 10 s (an inventory or chat window over it).
- In diagnostics, show the share of lines per scenario-ish condition: background brightness, fade at read time,
  rows rejected. That shows which phase to tune next, from real sessions.

---

## Order and size

| Order | Phase | Size | Needs the user |
|---|---|---|---|
| 1 | 0.1 Bench + atlas | M | no |
| 2 | 0.2 Recordings | S (for them) | **yes** |
| 3 | 1 Line synthesis, amounts | L | no |
| 4 | 3 Brightness, right edge, shift | M | no |
| 5 | 2 Names in pixel space | M | no |
| 6 | 4.1–4.2 Evidence over frames, snapshots | M | no |
| 7 | 8.1 Shadow-mask fallback | S | no |
| 8 | 6 Burst capture | S–M | a party recording |
| 9 | 5 Stretched mode | L | an S8 recording |
| 10 | 4.3 Background plate | M | no |
| 11 | 7 Priors | S | no |
| 12 | 8.2 Neural fallback | L | no |
| 13 | 9 User hints | S | no |

After each phase: run the bench and the replay, update the numbers in this file, and keep the change only if
*wrong* stays 0 and no scenario gets worse.

## Results

| Date | Change | Bench right / rejected / wrong | Replay per recording |
|---|---|---|---|
| | (before) | | |
