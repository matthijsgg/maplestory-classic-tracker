# 01: EXP from level 57

**Goal.** EXP/h, time to level, goals and level-ups keep working when the bar shows only a percentage, marked "≈".

## Problem

When a level needs about 1M EXP or more, the game writes `EXP. [58.47%]` instead of `EXP. 23.785[69.30%]`. By our `ExpTable`
that is from level 57 (1,031,036). The pattern in `StatusTextParser.ParseExp` needs a number before the bracket, so it reads
nothing. Checked with the same pattern in Python: `EXP.23.785[69.30%]` matches, `EXP.[58.47%]` and `EXP[58.47%]` don't.
(Not yet seen in our own app; the format comes from another tracker's code and fixtures.)

`HasExp` is then false, and with it: no EXP fed, "Status bar unreadable", the party panel not read, and the layout searched
for again and again.

## Files

- `Core/Parsing/StatusTextParser.cs`: `ParseExp` returns `(long Exp, decimal Percent)?`.
- `Vision/Readers/StatusBarReader.cs`: `StatusBarReading.HasExp`, the retry with `LowCut`.
- `Vision/TrackerEngine.cs`: about lines 266–269, 325, 368, 442, 546 (all use `HasExp`).
- `Core/Tracking/TrackerSession.cs`: `FeedStatus` (line 200), `FeedLevel` (235).
- `Core/Tracking/ExpTracker.cs`, `ExpTable.cs` (`ToNext`, `At`), `CharacterLevel.cs`, `KillTracker.cs` (`BarGain`).
- `Vision/Readers/LevelReader.cs`.

## Do

1. **Parse.** Return the percentage with a null EXP for a bar that has only that. A *misread* number must not pass as
   "percent only": `EXP.?3.785[69.30%]` stays unread. Accept percent-only only when there is nothing digit-like (nor `?`)
   between "EXP" and the bracket, and only after it was read so twice in a row.
2. **Split `HasExp`** into "the EXP field was read" (engine state, party panel, layout) and "has the exact number".
3. **Track.** For percent-only, EXP = percent × `ExpTable.ToNext(level)`. Needs the level from the level boxes or the
   settings; without one, show %/h only and ask for the level (`NeedsCheck` exists).
   - One step (0.01%) is about 100 EXP at level 57. Add gains up from the first percentage of the level, not step by step, so
     rounding doesn't pile up.
   - Between steps, EXP messages from the pickup log refine the figure. Never beyond what the percentage allows (± one step).
     Quest EXP has no such message, so the percentage always wins.
   - Level-up: a big drop in %, confirmed by the level box. Death: a small drop. Same rules as now.
   - The level at which a character crosses from exact to percent-only mid-session must neither lose nor double-count EXP.
4. **Kills.** `BarGain` treats the bar as exact to find missed kills. In percent-only mode don't call it with derived gains:
   estimated missed kills and the inferred bonus are then unknown, not zero. Check what `Explain`'s credit and `OverCountedExp` do when
   the bar never confirms a message; they must not report misreads.
5. **Show** "≈" on EXP numbers derived this way (HUD, panels, window, session log: add an optional flag, old lines keep working).
6. **Digits.** `LevelReader`'s 4, 6, 7, 8 and 9 are drawn templates never confirmed on a screenshot, and every level
   here uses them. A misread level gives a wrong requirement: when the box, the settings and the last known level disagree,
   trust none silently.

## Tests

Parser (both formats, `?` in the number, no bracket); `ExpTracker` at level 57+ (steady gain, rounding over 500 kills, level-up
56→57 and 57→58, death, level unknown); kill tracker with no exact bar; `SessionLog` round trip; a status bar strip drawn
with our glyph font as `EXP.[58.47%]`, read as percent-only.

**Done when** a simulated hour at level 60 gives EXP/h within 1% of the truth, exact mode gives the same results as before, and
all tests pass.

**Needs from the owner:** a screenshot of a level 57+ status bar, to confirm the exact text. Don't wait for it.
