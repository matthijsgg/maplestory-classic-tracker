# 03: UI Size "Ideal" and "Filter Applied"

**Start after 02.** Goal: know which display settings the game uses, read what can be read, and otherwise tell the player which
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
