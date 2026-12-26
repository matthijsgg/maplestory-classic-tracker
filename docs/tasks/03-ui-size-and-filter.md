# 03: UI Size "Ideal" and "Filter Applied"

**Status: done, not confirmed on a real "Ideal" window** (see "As built" at the end). Goal: know which display settings the game uses, read what can be read, and otherwise tell the player which
setting to change instead of showing wrong numbers.

## What is known (from beanguri's code, MIT; not yet checked on our own screenshots)

- **Default**: UI scale = window height ÷ 768, never below 1, bilinear.
- **Ideal**: whole steps. 1× below 1440 lines, 2× from 1440. So in a 1920×1080 window the UI is 1× but the *window* is 1920
  wide: `GameView` must not shrink it, while today it does.
- **Default Ratio (Filter Applied)**: sharpening plus a contrast curve, only where the UI is enlarged. It turns light text pure white:
  in the status bar, over 8.8% of pixels at 250 or more means filtered (they take three agreeing looks, one every 2 s).

## Do

1. New `Vision/Capture/UiDisplay.cs`: from the window size and a status bar strip, decide `Stretched | Ideal1x | Ideal2x |
   Filtered | Unknown`. Evidence: where the status bar's fixed parts are found at each scale, task 02's residual, and the white share. Three agreeing looks to change.
2. `Ideal1x`: capture unshrunk, normal readers. Check every reader that places its area from the window's
   size (`PickupLogReader.DefaultSearch`, `StatusBarLayout`, `PartyPanelReader`, minimap, quick slots): the UI is anchored to
   edges and corners, not proportional.
3. `Ideal2x`: every pixel is a 2×2 block; take one of the four. Reject when the blocks aren't uniform.
4. `Filtered`: use today's fallback path. If the status bar or pickup log can't be read for a while, show one line: "The game's
   display filter is on. Turn it off in the game's settings for reliable reading." Don't try to undo the filter; clipped white is lost.
5. Show the detected mode in the setup check and the diagnostics.

**Tests:** synthetic frames for each mode at 1920×1080, 2560×1440 and 2560×1600; no flapping between modes; a bright map behind the
UI is not "filtered"; existing size tests.

**Done when** each mode is detected on synthetic frames and the readers get 1× pixels in all but `Filtered`.

**Needs from the owner:** the same scene at 1920×1080 with Default, Ideal and Filter Applied (raw PNG). Without them this can be
built but not confirmed; say so in the report.

## As built (2026-12)

One place decides: `StretchChooser`, which now asks `UiLook.At` (`Vision/Capture/UiDisplay.cs`) at every check. Three agreeing
looks, as before. A look asks in this order, and the first yes wins:

1. A bilinear stretch explains the status bar (task 02's residual): `Stretched`, exactly as before.
2. The status bar is made of uniform 2×2 blocks: `Ideal2x`. `GameView.Doubled` takes one pixel of each. Only part of it: can't tell.
3. The level's boxes and digits read at 1× and aren't there at the Default size: `Ideal1x`.
4. The boxes are there at the Default size and over 4.5% around the labels is white: `Filtered`.

Otherwise `Unknown` (averaged down, as before) or "can't tell" (doesn't count).

What turned out differently from the brief:

- **The 8.8% white share isn't usable as it is.** It is for an area that takes in the chat's input line, which is white only while it
  is open: 0.7% with it closed, 5–6% open, in Default. Text at 1× is whiter (over 8%) than filtered text, so the share only means
  something after 1–3. Ours is taken around HP, MP and EXP only: bilinear 1.9–2.5%, bicubic 3.4–4.3%, filtered 5.2–6.0%
  (copies of six real frames, sharpened with beanguri's fit of the filter). Only one real filtered piece was at hand, too small to
  measure the share on: the threshold is **to be confirmed**.
- **A larger picture moves the pickup log's rows**, and every line on screen would have been counted again when the mode or the
  window's size changed. `PickupLogReader.Resized` and `PickupLogTracker.Moved` take the lines along. This also happened before, in windows
  resized to or from a shape read at its own size.
- While the looks point to or away from Ideal, nothing is read (`StretchChooser.Switching`, about two seconds).
- The filter line shows only while the filter is seen and the status bar went unread for 20 s, or EXP rose five times over at least a
  minute without a line of the log being read (`FilterNotice`).
- There is no setup check in the app: the mode is under Settings → Game window, in the status pill's tooltip and in `diag.log`.

Guesses: that "Ideal" is whole steps at all, drawn without blending, and 1× or 2× as the brief says (the look doesn't rely on 1440: it takes
either at any size); that the log, status bar and quick slots keep their distance from the bottom edge at 1×. Not handled: "Ideal"
at 3× or in a window with an odd width or height at 2×, which stay on the averaged path.

To confirm, for each of Default, Ideal and Filter Applied, in the same spot with the level uncovered:

```
dotnet run --project tools/MapleTracker.Calibrate -- stretch <raw PNG>
```
