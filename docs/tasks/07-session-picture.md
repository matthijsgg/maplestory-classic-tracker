# 07. Share a session as a picture

**Status: built (2026-12-26); to be tried on Windows.**

A *Share picture* button, in a session's details in History and on the Overview for the running session, opens a preview with check
boxes, *Copy* and *Save as PNG*. The image is drawn from the session's own numbers: no screenshot, no names, no upload.

## How it is built

| Part | Where |
|---|---|
| What it says: which figures, which drops, the words | `Core/Sharing/SessionPictureContent.cs` |
| Where everything goes: a list of boxes, texts and icons on a canvas 1200 wide | `Core/Sharing/SessionPictureLayout.cs` |
| Only the picture itself stays in the PNG | `Core/Sharing/PngMetadata.cs` |
| Painting that list, and the PNG | `App/SessionPicturePainter.cs` |
| Preview, check boxes, clipboard, saving | `App/SessionPictureWindow.cs` |
| Number formats, shared with the windows (`Format` passes on to it) | `Core/Display/DisplayText.cs` |

All decisions are in Core, so they are tested without Windows (`SessionPictureTests`). The layout gets text widths from the painter,
so it fits in the real font; the test lays out every case with narrow to very wide letters and checks that nothing overlaps.

## Choices

- **It is made of a `SessionRecord` only**, which has no names and nothing typed by the player. A test lists its text fields: a new one
  has to be looked at first. Names that weren't read for certain are only counted ("3 unidentified").
- **Unknown is left out.** 0 EXP, mesos, profit or kills isn't shown, since the record can't tell it from unknown. No EXP/h under 5
  minutes of play, as in History.
- **Never surer than the app:** "≈" stays, kills say "at least" when missed ones can't be known, the party's figures are in
  `PartyText`'s words with their ± or range, and profit says how many items or potions had no price. A session saved before maps were
  kept apart says "Last map" where History has "≈".
- **"31 → 32"** is worked out from the level-ups; it isn't shown when a map was played at a level that contradicts it.
- **Prices:** a saved session has no price per item, so the drops are valued at today's prices and say so. Profit is as saved.
- **Size:** Discord shows a picture about 550 × 350, so the figures are large and the drops are next to them, which keeps the picture
  low. One or two drops go under the figures instead.
- **Icons** are drawn at 2× (1× for large ones), never in between. One that isn't there yet takes no space, and is filled in when it arrives.
- **Credit:** one small line at the bottom, only for the sources used: "Game data: maplestory.io" (icons, NPC prices) and "Prices from Cozy Markets"
  (their terms ask for it).
- **Clipboard:** a bitmap and a "PNG" stream, as programs differ in what they take.
- **Scenery** (added 2026-12-27): with *Map*, the main map's background layers from maplestory.io (`MapSceneLoader`), placed as the game does
  with the camera on the map's origin and a 768-pixel-tall view (`MapSceneLayout`), scaled to the picture, darkened (more on the left,
  behind the text), with the boxes slightly see-through. It adds maplestory.io to the credit.

## To check on Windows

Copy into Discord (app and browser), Reddit and Paint; the text in Segoe UI; saving; and Copy while another program holds the clipboard.
