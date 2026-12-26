# 02: Undo the stretch exactly

**Goal.** In a stretched window (1920×1080 and others) the readers get the game's own pixels back instead of a blurred
copy, and more window shapes work.

## Problem

The game draws its picture 768 lines high and stretches it to the window. We shrink it back by averaging (`ImageOps.Shrink`) and teach every reader how the
blur looks (`StretchModel`). That averaging loses detail that is still in the window.

Measured on 1920×1080 frames from another project (beanguri's test fixtures; residual in grey levels of 255, lower is better):

| Frame | bilinear | our Catmull-Rom (−0.5) |
|---|---|---|
| windowed 1920×1080, vertical / horizontal | **0.27 / 0.21** | 2.16 / 1.63 |
| windowed 1920×1200 | **0.31 / 0.21** | 2.43 / 1.66 |
| "Filter Applied" 1920×1080 | 3.63 / 3.56 | worse |
| full screen | **0.24 / 0.29** (corrected, see below) | |

So windowed is plain bilinear, and it can be solved backwards. On the first frame the recovered text looks the same as text from a real
1× window; our averaged copy differs from the recovered one by 14 on average and up to 99.

**Not settled:** `StretchModel` was fitted on the owner's own screenshots and found bicubic. They may have had the
filter on (unproven). So the new way must check itself and fall back.

*Corrected afterwards:* this brief first said no kernel explains the full-screen frame. That crop came from a 5120×2880 screen; measured at
that size it is plain bilinear too.

Second problem: `GameView.DrawnSize` knows only 1366×768, 1280×720, 1024×768 and 800×600. 1920×1200 (16:10) counts as "not
stretched" and is read at the wrong size.

## Files

- `Vision/Capture/GameView.cs`, `Vision/Imaging/ImageOps.cs` (`Shrink`), `Vision/Imaging/StretchModel.cs`.
- Users of stretched mode: `TrackerEngine` (about 120, 240), `PickupLogReader.Stretch`, `LogSentenceReader`, `QuickSlotReader`,
  `StretchedCountReader`, `QuickSlotIconMatcher`, `Diagnostics/GlyphScore`, `Diagnostics/PickupRecording`.
- Tests: `GameViewTests`, `StretchedStatusBarTests`, `StretchedQuickSlotTests`, `GlyphScoreTests`, `SampleReadingTests`.
- Reference: [mesovibe](https://github.com/danielfang7/mesovibe) `engine/src/unstretch.rs` (BSD-2: keep its notice if you port it).

## Do

1. **New `Imaging/Unstretch.cs`, on its own first.** Window pixel `j` samples source position
   `(j + 0.5) × source/window − 0.5`, clamped at the edges, linearly between two neighbours. Per axis solve least squares: the normal equations are
   tridiagonal (Thomas algorithm). Return the picture *and* the residual: stretch it again and compare.
2. **Parts.** The app captures small areas, and a test demands that a shrunk part equals the same part of the whole. An inverse
   depends on its neighbours, so capture some extra rows and columns (mesovibe uses 2 and 32) and cut them off. Allow a difference of at most
   1 level between part and whole; change detection must not see changes that aren't there.
3. **Choose per window.** Every few seconds measure the residual on the status bar (always there, high contrast). Low (start with
   under 1.0): inverse pixels, readers in normal, unstretched mode. High: exactly today's path. Require a few
   agreeing measurements before switching, and write the choice and residual to the diagnostics.
4. **Shapes.** Picture = 768 lines, width = the nearest even number with the window's shape (1366 for 16:9, 1228 for 1920×1200).
   Accept a new shape only when the residual proves it; otherwise leave the window alone as now. Keep today's cases: native sizes, and
   1708×960 / 1280×960 (Windows display scale). 2560×1600 must keep working: a test sample of it reads correctly unshrunk today,
   which fits UI Size "Ideal" or an unscaled UI (task 03).
5. **Keep `StretchModel`** and the stretched reader modes as the fallback.

## Tests

Random picture → stretch → inverse gives it back within 1 level, for 1366→1920, 1228→1920, 1024→1280 and 800→1200; part equals whole;
flat and edge areas; a bicubic-stretched picture gives a high residual and takes the old path; status text at 1× stretched
bilinearly and inverted reads the same as the original with the *normal* readers; time for the pickup log area of a 1920×1080 window
(aim under 5 ms).

**Done when** those pass, all existing tests pass unchanged except the ones about unknown shapes, and an option in
`tools/Calibrate` prints residual and choice for a raw screenshot.

**Needs from the owner, before it goes in a release:** uncropped PNG screenshots at 1920×1080, windowed and full screen, with
the UI Size and filter settings noted for each.
