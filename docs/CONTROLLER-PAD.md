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

None of the 18 frames shows a layer with potions on it (probably LT, or LT + RT), so it is not yet known whether the
pad shows a stack count for an item, and how.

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

## Still to check

No frame so far shows a potion on the pad. A diag session with potions on a trigger layer (hold it now and then
while diagnostics are on) shows whether counts are read right: the log's `QuickSlots` and `QuickSlotItems` lines, and
the "quickslot-unknown-digit" frames.
