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
  `PartyText`'s words with their ± or range. A session saved before maps were kept apart has no EXP per map, so its map shows none.
- **"31 → 32"** is worked out from the level-ups; it isn't shown when a map was played at a level that contradicts it.
- **Prices:** a saved session has no price per item, so the drops are ranked at today's prices. Profit is as saved.
- **Largest** (2026-12-30): the time played, and the level with the % of a level gained (each map's EXP over that level's
  requirement; left out when one isn't known).
- **Maps:** the top 3 by EXP, with their EXP; no region names, no "+ more".
- **Drops** are icons with their count bottom right, outlined as on the HUD (`DisplayText.ItemCount`), at most 14. Unidentified items
  and items without an icon are left out.
- **Size:** Discord shows a picture about 550 × 350, so the figures are large and the drops are next to them, which keeps the picture
  low. One or two drops go under the figures instead.
- **Icons** are drawn at 2× (1× for large ones), never in between. One that isn't there yet takes no space, and is filled in when it arrives.
- **No credit line** (2026-12-30, the player's choice): Cozy Markets asks for "Prices from Cozy Markets" only *if you can*, and
  maplestory.io has no terms; the app's own windows still credit both.
- **Clipboard:** a bitmap and a "PNG" stream, as programs differ in what they take.
- **Scenery** (added 2026-12-27): with *Map*, the main map's background layers from maplestory.io (`MapSceneLoader`), placed as the game does
  with the camera on the map's origin and a 768-pixel-tall view (`MapSceneLayout`), scaled to the picture, darkened (more on the left,
  behind the text), with the boxes slightly see-through. A background narrower than a wide picture (`MapScene.FilledWidth` under
  `MapScene.WideView`, e.g. two strips repeated down) is swapped for that of the nearest map through the portals that is wide enough
  (`GameDataStore.BackdropAsync`: 2 portals away, 6 maps at most), under the played map's own ground.
- **Character** (2026-12-30): bottom left under the maps, as large as fits (a whole number, at most 5×) with its feet on the bottom
  of the drops box, standing on a ledge built from the map's tile set (`MapPlatform`), on top of the grass (`PngRows.FirstSolidRow`).
  A tile set that is only black filler (`tile_wetWood`) gives no ledge.

## To check on Windows

Copy into Discord (app and browser), Reddit and Paint; the text in Segoe UI; saving; and Copy while another program holds the clipboard.
