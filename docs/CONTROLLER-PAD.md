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

## Needed next

Screenshots of the pad with each trigger layer held that has potions or food on it (hold the trigger and press
Print Screen), ideally once with a count above 99 and once after drinking one. With those, a pad reader can:

1. find the pad by its eight pink buttons and their pitch, and read the layer box under OK;
2. per layer, name each white-backed icon with the quick slot icon matcher (`QuickSlotIconMatcher`);
3. read counts the way `QuickSlotReader`/`StretchedCountReader` do, if the pad draws them the same way;
4. feed counts to `TrackerSession.FeedPotionCount`, as the quick slots do: a count is only seen while its layer
   is up, which the potion tracker already copes with ("counts seen now and then").
