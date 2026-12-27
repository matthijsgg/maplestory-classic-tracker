# 08. Recognise the player's character and save its picture

**Status: planned (2026-12-27), no code yet. Start with real screenshots.**

Find your own character on screen, cut it out of the scenery, and save it: for the shared session picture (07) and, later, accounts.

## First, from screenshots (`samples/`, git-ignored)

These are guesses until checked:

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
- **Not possible** in a stretched window that can't be solved back (`GameView.IsAveraged`): say so.
- **Cost:** look for it only until a picture is saved, or after *Take again*; near the last place first.
- **Saving:** Core `CharacterBook`: `characters.json` with a lasting id, name and picture date per character, plus `characters/<id>.png` with
  transparency. More than one character; *Forget* deletes both. The id is what an account can refer to later.
- **Session picture:** the character top right under the MapleTracker mark, scaled by a whole number. A *Character* check box, on once there is a
  picture; *Name*, off by default. Change the "no character names" texts in the window, the README and Privacy with it.
- **Private:** the name and the picture stay on this PC, and never go in logs or diagnostics.

## Testing

maplestory.io has real sprites (`/api/character/{items}/{stand1|walk1|alert}/{frame}?renderMode=FeetCenter`) and maps
(`/api/GMS/62/map/{id}/render`). Characters pasted on maps give scenes with a known answer. Don't commit them, or screenshots: draw the ones for the tests.
