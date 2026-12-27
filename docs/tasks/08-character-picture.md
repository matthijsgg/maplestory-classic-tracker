# 08. Recognise the player's character and save its picture

**Status: built (2026-12-27); checked on 199 real diag frames and on maplestory.io sprites pasted on map renders. Not yet seen collecting
live in the game.**

Find your own character on screen, cut it out of the scenery, and save it: for the shared session picture (07) and, later, accounts.

## What the screenshots showed

- **The status bar shows the name** under the job, right of the level boxes: `CharacterNameReader` cuts it out as a picture (its
  luminance), which is the template for the tag. Its fingerprint (`sn1:WxH:…`) tells characters apart without reading the name; OCR reads
  the name only for showing it (the player can type it instead).
- **The tag** is the same letters on a half-dark box. Normalised cross-correlation with the status bar's name scored 0.84–0.99 on the 115
  frames with a tag, and at most about 0.62 anywhere else. A pet's tag often overlaps the character's, so text beside the name is allowed.
  The quick check (white letters well apart from the dark box, `MinContrast`) makes a whole scene about 0.1 s.
- **The 1920×1080 stretched window** (the player's) doesn't solve back exactly, so copies are compared with a wider tolerance
  (`AveragedTolerance`) rather than refused. From random diag frames this gave a picture from 6 places; it was the character on a rope,
  seen from behind, because that was the only pose seen at 5 places. *Take again* skips a pose by its shape (`Avoid`).
- **From behind** a character can't be told apart by its mirror symmetry (back view 0.88, a symmetric outfit from the side 0.86), so a
  symmetric pose only ranks lower; it isn't refused.
- **Holes:** the standing animation moves a pixel or two. Only copies that agree on 96% of the shape are kept, holes up to 60 px are
  filled, and loose pixels are taken away (an opening would also erase a thin sword).

## First, from screenshots (`samples/`, git-ignored)

These were the guesses before:

1. The name tag under the character: is it white Arial 12 without anti-aliasing, as `pickup-typeface.json` has it? What are its box's size,
   colour and see-through?
2. How many rows are there between the feet and the box? Can a weapon hang into it?
3. Does the status bar show the character's name, between the level boxes and HP? Then nobody has to type it.
4. Are the standing frames the same pixels at two places in one map? The cut-out depends on it. This needs a few raw frames of the same
   character standing still at different places, also in the 1920×1080 mode.

## Plan

- **Who is you:** the name, typed once (or read, see 3; the party list's "you" can fill it in). Draw it with `PickupTypeface` and look for
  those pixels above the status bar. Allow a column of play per letter, and nothing white right beside the name (chat has "Name :").
  More than one match: skip that look.
- **Cutting it out:** copy the area above the tag while the character stands still. Between copies from different places, the character's
  pixels stay the same and the scenery's change. Group copies by pose (standing has 3 frames, two directions, and the fighting stance), and keep what
  is equal at about 5 places. Take the median of each pixel, which removes blinking.
- **Never save a bad one:** refuse when the shape touches the edge of the copy (scenery too alike), is too small, or has holes in the body. A
  plain sky is the same everywhere: remove it from the edge inwards, up to the sprite's dark outline.
- **Not possible** in a stretched window that can't be solved back (`GameView.IsAveraged`): say so. *(Done otherwise: see above.)*
- **Cost:** look for it only until a picture is saved, or after *Take again*; near the last place first.
- **Saving:** Core `CharacterBook`: `characters.json` with a lasting id, name and picture date per character, plus `characters/<id>.png` with
  transparency. More than one character; *Forget* deletes both. The id is what an account can refer to later.
- **Session picture:** the character top right under the MapleTracker mark, scaled by a whole number. A *Character* check box, on once there is a
  picture; *Name*, off by default. Change the "no character names" texts in the window, the README and Privacy with it.
- **Private:** the name and the picture stay on this PC, and never go in logs or diagnostics.

## Testing

maplestory.io has real sprites (`/api/character/{items}/{stand1|walk1|alert}/{frame}?renderMode=FeetCenter`) and maps
(`/api/GMS/62/map/{id}/render`). Characters pasted on maps give scenes with a known answer. Don't commit them, or screenshots: draw the ones for the tests.

## How it is built

- Vision: `CharacterNameReader` (the name in the status bar), `NameTagFinder` (the tag in the scene), `CharacterCutout` (copies → picture),
  `CharacterWatch` (when to look; called by `TrackerEngine` after each status bar reading, every 3 s for the name and every 400 ms near the
  last tag while a picture is wanted).
- Core: `CharacterBook` (`characters.json`, `characters/<id>.png`), `SessionRecord.Character` (the id only), and the share picture's
  *Character* and *Name* check boxes (`SessionPictureContent`, `SessionPictureLayout`).
- App: Settings → Display → *Your characters*; `TrackerApp` saves the pictures and tracks which character played a session (none when more than one did).
- Calibrate: `character <frames…> [--averaged] [--out] [--sheet]` and `character-synth <folder> [--places n] [--stretched]`.
- Tests draw everything: a made-up name, a figure of blocks, random scenery.

## Still to check in the game

- Collecting live: how long standing still in 5 places takes, and whether the first picture is a pose the player likes.
- A second character (the diag frames have a second fingerprint from 2026-12-04 on, maybe another character).
