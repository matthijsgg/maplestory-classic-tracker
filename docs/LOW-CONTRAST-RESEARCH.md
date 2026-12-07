# Reading the pickup log on bright and low-contrast maps: what other trackers do

Research from 2026-12-07. It compares this repo's pickup reader with the other Classic World trackers whose source is
public, and lists what to adopt, best payoff first.

## Who was looked at

| Tracker | Pickup log method | Bright-map handling |
|---|---|---|
| **jcsoutherland/maple-exp-tracker** (mapleclassic.training, browser) | 1. Whole-line **font matching** (`src/core/logmatch.ts`): lays the line out from Arial 12px glyph advances and scores each guess against a shadow mask. 2. Fallback: **PaddleOCR PP-OCRv5** on the raw colour crop, then on a shadow-mask image (`logread.ts`, `logqueue.ts: shadowText`) | Shadow test (pixel bright, and ≥ 28–45 brighter than its down-right neighbour). "Don't care" pixels where a stroke's shadow falls on its own ink. The colour crop is tried first, and the shadow image only when that fails ("sand, sky, snow") |
| **dwlim/maple-exp-tracker** (browser) | Colour mask (white/yellow) to find rows, then Tesseract.js | Fixed thresholds only, so nothing specific for bright maps. Its *HUD digit* matcher is worth copying (below) |
| **lucaslcn/maple-classic-exp-tracker** (Python) | Tesseract + fixed `cv2.threshold` (185/195/200) | None |
| **luk-gg/classic-world-exp-tracker** (Python) | EXP + inventory mesos; no pickup-log OCR worth copying | None |
| Meso Tracker (mesotracker.pro), Minerva (owlofminerva.app), Meso Pal | Closed source; the sites could not be fetched from here | Minerva only *undercounts by design*: a line it isn't sure of (covered by a mob or skill effect) is never counted |

The best open source by far is jcsoutherland's. Its design is close to ours: the same shadow insight, and the same
Arial-12px-without-antialiasing finding that `tools/MapleTracker.Calibrate/PickupSynth.cs` already uses. Where it
differs, it is mostly ahead.

## Why we lose lines on bright maps today

`InkMask.ShadowedText` → `GlyphSegmenter.Components` → per-glyph `GlyphClassifier`. Each glyph has to come out of
the mask as **one clean connected piece**, or it gets a merge heuristic in `ShadowTextLines.ReadBand` (stem after,
fleck before, bar before, X halves …). On clouds and snow the pixels of `\` strokes, whose shadow falls on their own
ink, drop out. W, N, A, X and m then break apart, giving `?`. Per-character templates can't recover a glyph that
was cut wrongly, and each new break pattern needs a new heuristic.

## What to adopt (most gain first)

### 1. Read whole lines by synthesis, not by cutting glyphs (biggest win)

From `logmatch.ts`. The log is GDI Arial 12px with no anti-aliasing, no kerning, a 1px shadow down-right, and lines
right-aligned on `)`. Every line is therefore one of a few known *layouts*:

- `You have gained mesos (+` `#…#` `)`, `You received EXP (+#…#)`, `Bonus EXP for PARTY (+#…#)`
- `<name> x#…# earned. (Etc|Use|Setup|Equip|Cash)`

For each guess (kind × digit count 1–6, line row ±, right edge ±1 px), render the fixed words at their advances
(digits are 7 px each, so only one digit count lines up), then score them against the shadow mask:

- template pixel *shows* (its own shadow pixel is background) → must be ink (hit, or a miss)
- template pixel's shadow falls on its own ink → **don't care** (this is exactly what breaks W/N/A/X on clouds)
- template background but mask has ink → extra
- score = hits / (expected + extra)

Then match each digit cell against 0–9 and require **best ≥ 0.55 and a lead ≥ 0.12 over the runner-up**: a
covered or faded digit gives a close second, so it is rejected and not misread. The words next to the digits must
score ≥ 0.6, so a mob covering the start of the line doesn't matter.

For us: `PickupSynth` already renders glyphs and whole lines in that font. Add a `LineMatcher` in `Glyphs/` that
works on the `ShadowedText` mask (or a mask with a lower threshold, since "don't care" now absorbs the doubtful
pixels). Run it first in `PickupLogReader.ReadAreaAsync`, and keep the current glyph reader as the fallback. No
segmentation heuristics are needed on this path.

### 2. Item names from a closed list, matched as rendered text

Also from `logmatch.ts: readName`. Once the suffix (` x1 earned. (Etc)`) is placed, the name ends at a known pen
position. Render the candidate names leftwards from there and score them the same way. Candidates are the drops
expected on this map (with a +0.05 head start), plus *every* item whose rendered width fits the ink's left end
within ±3 px. Accept at ≥ 0.6 with a 0.1 lead. A half-covered or cloud-washed name still picks the right item,
because 80% of its pixels agree. We already have maplestory.io item names (`ItemNameMatcher.Snap`), but today they
are only used *after* reading text. Matching in pixel space instead removes "rn"/"m", "I"/"l" and the `?` problems
in one step.

### 3. Follow the log by text + brightness (fixes our "known limit")

`logtrack.ts: LogFollower`. Per frame there is one token per slot (text, mean text brightness, "a `)` shows"). The
shift k is the one that best lines up the read texts with the previous frame. Penalties:

- a new slot must be **fresh** (text brightness ≥ 165; lines only fade);
- a line that got **brighter by > 70** cannot be the same line, so it is new.

This tells apart "a new message identical to one fading at the same moment", which IMPROVEMENT-PLAN lists as a
known limit of `PickupLogTracker`. We already know each line's row; add its mean ink luminance to `PickupLogLine`
and use it in the shift choice.

### 4. Copy lines out when they appear, and read them later

`logqueue.ts`. Spotting a new line is cheap and reading it is slow, so the line's pixels are copied at once into a
short queue (≤ 60 lines, ≤ 30 s). A line that doesn't parse is copied again while it is still on screen (≤ 4 tries).
Bright maps make single frames bad, and parallax and moving mobs change the background between frames. More
attempts per line, made from different frames, therefore read more lines without counting any twice. Today we read
the current frame only.

### 5. Combine characters across frames

From the video-OCR literature (Microsoft Video Indexer, per-character weighted voting patents). Text stays still
and the scenery behind it moves, so a `?` in one frame is often clear in another. For a line followed by row (we
have that), keep per-position best-distance characters across reads and accept once every position has a confident
reading. This beats "two reads that agree", which fails when both reads share a `?` at different places.

### 6. A better fallback than "Windows OCR on a luminance threshold"

Our fallback is `ImageOps.LightTextToBlackOnWhite(minLuminance: 170, maxSaturation: 90)`, which is exactly what
fails on snow and sky: everything is light. jcsoutherland measured on party recordings that a neural line
recogniser on the **raw colour crop** reads much better than on a thresholded image (68% vs 48% full lines). They
fall back to a **shadow-mask image** (black on white, 3× nearest-neighbour, 6 px margin) only for bright backgrounds.
Cheap first step: feed Windows OCR the `ShadowedText` mask rendered that way, instead of the luminance threshold.
Bigger step: an ONNX PP-OCRv5 line recogniser through `Microsoft.ML.OnnxRuntime`, local and Apache-2.0, so it fits
the no-network rule.

### 7. Reject what isn't a log line before reading it

`LineShapeFilter`: a real line spans ≥ 30% of the log width and has ink at the **learned right edge** (the median
`)` end of lines that read correctly, within −2.5%/+1.2%). Monsters and players behind the log fail this. We use
`RightMargin = 45` px, which is much looser. Learn the exact edge the way we learn the grid phase.

### 8. Glyph-matcher details worth taking (dwlim's HUD reader)

- Compare **soft** (anti-aliased) masks, allowing ±1 px shifts and small scale changes, rather than a binary grid.
- Accept only when the fit error passes *and* the lead over the next digit passes (as in item 1).
- **Stress set**: their regression set includes brightness- and gamma-adjusted copies of real crops (238 cases:
  200 exact, 38 rejected, 0 wrong). For us: composite `PickupSynth` lines (text + shadow, faded to several alphas)
  onto bright backgrounds (cloud, snow and sand crops from `samples/`) and require **0 wrong reads** at any level.
  This measures bright-map accuracy without waiting for live recordings.

### 9. Keep the cross-checks and plausibility gates

Everyone who reports good numbers leans on exact sources: the EXP bar validated against the shown %, inventory
mesos, and a cap on EXP gain (best mob on the map × kills/s × a party/event factor × time). We already have these
(`KillTracker`, `MesoCheck`). jcsoutherland goes further and **skips EXP lines entirely** (recognised by their ink
outline, `ExpLineFilter`), counting EXP from the bar only. Kills still need the lines, so for us this only means:
never let a doubtful EXP line override the bar.

## Settings the other trackers recommend

- A window whose HUD is drawn at native pixels (1366×768, or the "Ideal" UI ratio) gives pixel-exact matching.
  Stretched modes need sampling at the native grid first. We do that already (`StretchModel`). jcsoutherland samples
  each native pixel at its centre (`nativeStrip`) rather than downscaling.
- Solo or small parties: the log scrolls faster than any reader in big parties. Item 4 helps here.
- Keep the log, the minimap and the party panel uncovered.

## Suggested order

1. Stress set (item 8) as the measuring stick, plus the existing `PickupReplay` recordings.
2. Line synthesis for the amount lines (item 1). It covers mesos, EXP and party lines and needs no item list.
3. Item names in pixel space (item 2).
4. Brightness in the log follower (item 3) and a learned right edge (item 7).
5. Snapshot queue and per-character voting (items 4–5).
6. Fallback on the shadow mask, then possibly ONNX PP-OCR (item 6).

## Sources

- jcsoutherland/maple-exp-tracker: `src/core/logmatch.ts`, `logtrack.ts`, `logqueue.ts`, `logread.ts`, `DEVELOPMENT.md` — https://github.com/jcsoutherland/maple-exp-tracker
- dwlim/maple-exp-tracker: README "Recognition validation", `drop-feed-probe.js` — https://github.com/dwlim/maple-exp-tracker
- lucaslcn/maple-classic-exp-tracker: `core/ocr_pipeline.py` — https://github.com/lucaslcn/maple-classic-exp-tracker
- luk-gg/classic-world-exp-tracker — https://github.com/luk-gg/classic-world-exp-tracker
- Meso Tracker https://mesotracker.pro/, Minerva https://owlofminerva.app/, Meso Pal https://mesopal.com/ (closed source; only search-result summaries)
- Video OCR across frames: https://techcommunity.microsoft.com/t5/ai-applied-ai-blog/generating-ocr-insight-in-videos-the-story-of-a-successful/ba-p/3642553
