# Controller pad (gamepad layout)

What the diag frames of 2026-12-04 (Damp Forest, played with a controller, 1920×1080 stretched from 1366×768) show,
and what is still needed before potion use can be read from it.

## What the game shows

With a controller, there is no quick slot panel right of the chat box. In its place is a pad of eight pink buttons
(fill `#BB8899`, 26 px wide, 34 px apart, on a dark rounded frame), in the shape of the controller's two button
clusters. Positions at 1366×768, top-left of each button's pink area:

| Button (no trigger held) | x    | y   |
|--------------------------|------|-----|
| ABILITY                  | 881  | 653 |
| EQUIPMENT                | 915  | 637 |
| SKILL                    | 915  | 669 |
| ITEM                     | 949  | 653 |
| OK                       | 983  | 653 |
| ATTACK                   | 1018 | 637 |
| JUMP                     | 1018 | 669 |
| CANCEL                   | 1052 | 653 |

Under the OK button, at about (983, 690), a small dark box shows which layer is up, in orange text: `-` with no
trigger held, `RT` while the right trigger is held. Each layer puts other things on the eight buttons:

- **No trigger (`-`)**: the game's own actions only (Ability, Equipment, Skill, Item, OK, Attack, Jump, Cancel).
- **RT**: Channel, Party and Buddy (pink, labelled), a chair on the Equipment button, a feather (return scroll?) on
  OK, and two skills on Attack and Cancel. Items and skills are drawn on a white rounded square over the button.

None of the 18 frames shows a layer with potions on it (probably LT, or LT + RT). The session of 2026-12-05 answered
it: potions can sit on a button with no trigger held, with their count shown (see below).

## What the tracker did with it

The quick slot reader found no panel, and twice took a cell of the Character Stat window for an item slot (its cells
have the slot border's colour). That gave the "quickslot-unknown-digit" frames and the `r0c0 ? (closest Tailoring
Kit …)` lines in diag.log. Fixed: a quick slot needs the panel's dark gaps beside it and above or below it.

Potion use was not tracked at all in this session, so profit counted no potion cost.

## Reading it

An item on the pad is drawn as a quick slot is (the player's observation: "the pad stack looks identical to the
keyboard stack"), so `ControllerPad.Find` finds the pad and hands it on as a quick slot panel of eight slots
(`QuickSlotPanel.Pad`), keys by place in the pad (Ability r1c0, Equipment r0c1, Skill r2c1, Item r1c2, OK r1c3,
Attack r0c4, Jump r2c4, Cancel r1c5). The engine looks for it when it finds no quick slot panel; reading then goes
the quick slots' way: buttons showing pink are skipped, the others are named from their icon and their count read
and fed to `TrackerSession.FeedPotionCount`. A count is only seen while its trigger layer is up; the potion tracker
copes with counts seen now and then, and a slot whose icon changes (another layer) starts afresh.

Slot boxes come from the pink buttons (a button's pink square starts 3 px right of and 2 px below its slot box). A
button holding an item takes its place from the pink buttons in its row and column, so when the pad is found while a
trigger is held, such a slot can be a pixel off until the next search.

Items without a count (a chair, skills) read as an unsure count ('?') and count for nothing.

## What the session of 2026-12-05 showed

Potions sit on the Equipment button with no trigger held (Orange Potion 192–205, earlier Meat 233): the pad was found
and the icons named all session, but every count read as `???` (diag.log `r0c1 - (read '???')`), so no potion use was
counted. A pad slot doesn't look like a quick slot: a 30×30 white square with a lighter blue-grey border (`#B0BBC7`
left and top, `#85A0BB` right), and at the bottom a light row, a blue band (`#88A2BC`) and a dark shadow, on the pad's
dark frame. Drawn against a quick slot's background (its `#798396` walls, its `#171717` gaps), the right count fitted
25–26 (mean difference per pixel and channel), past the quick slots' limit of 16.

Fixed: a pad slot's count is drawn against the pad slot's own background (`StretchedCountReader.PadEmptyRows`), its
edges and what is beside them left out (they differ per button), and taken when it fits within 28 and beats the next
reading by 0.5 (the right counts fitted 20–23, ahead by 1.7; a pixel off they fit 40 or worse). A pad slot holding an
item is placed from the pink buttons beside it and can be a pixel off, so a count that doesn't fit is also read a
pixel around, and the best fit taken. `PadCountTests` holds crops of three of the frames.

## Still to check

A diag session with the fix shows whether pad counts are read (`QuickSlots` lines with a count instead of `(read
'???')`) and potion use counted (`QuickSlotsUsed`).
