# Plan: one name per item

The Drops list sometimes shows one item under several names, because the pickup log's names are read imperfectly.
This plan makes every reading count towards the real item. Part A needs no outside data. Part B uses meowdb once
NiaDB approves it. Part C replaces B with an item list from the user if they don't. Read
[DropTracker](../src/MapleTracker.Core/Tracking/DropTracker.cs) and `FuzzyText.SameName` first.

## 1. What goes wrong (session of 2026-12-02)

Item names from `samples/user/diag.log`, with what they really were:

| Read as | Really | Why it wasn't merged |
|---|---|---|
| Squishy Liquid ×2, Sguis?y Liquid ×4, ??y Liguid ×1 | Squishy Liquid | g read for q; the start cut off *inside* a word ("…shy") |
| Blue Snail Shell ×1, BI0e Snail Shell ×1 | Blue Snail Shell | I for l, 0 for u |
| Blue Mushroom ×3, Blue Mushroorn ×1 | one item | rn for m |
| Pumpkin Piece ×1, Purnpkin Piece ×1 | Pumpkin Piece | rn for m |
| Arrows for Bows ×40, r Bows ×20 | Arrows for Bows | cut inside a word ("fo|r Bows") |
| Mushroom Spore ×2, room Spore ×1 | Mushroom Spore | cut inside a word |
| Green Mushroo ×3, ??en Mushroo ×1, Green Mushraa... HI ×1 | Green Mushroom Cap (probably) | the game cuts long names ("Green Mushroo..."); aa for oo; stray "HI" |
| Pig's Ribbon ×1, ?Pig's Ribbon ×2 | Pig's Ribbon | merged already ('?' is handled) |
| R?? S?ail ?hell, ?l Shell, ?ather, P??iion | Red Snail Shell?, a shell, Stiff Feather?, Potion? | too little read to be sure without a list |
| KI, at KI, earned Potion | not items | parts of other lines |

Today two readings merge only if they match letter for letter, with '?' standing for one or two unknown
characters, or if one is the other with whole words cut off the front. Look-alike letters and cuts inside a word
are not handled. A merge is also only checked when a new reading comes in: two entries that a later reading
shows to be the same item stay apart.

## 2. Part A: better matching, no data needed

**A1. Look-alike letters.** Compare names with the letters this pixel font confuses counted as equal: `l I 1 |
i`, `0 O o u` (u only when blurred, in the stretched mode), `g q 9`, `S 5`, `B 8`, `rn ↔ m`, `aa ↔ oo`, `cl ↔ d`,
`vv ↔ w`. Do it in `FuzzyText.Match` as free substitutions, two letters for one where needed. On top of that,
allow one other differing letter per 8 letters for names of at least 8 letters.

**A2. Cuts inside a word.** A reading that starts with '?' or a lower-case fragment ("??y Liguid", "room Spore",
"r Bows") may match the end of a name from any letter on, not only from a word. It needs at least 5 known
letters, and it joins the item with the most pickups, as today.

**A3. Merge existing entries.** After each pickup, check whether the entry it went to now matches another entry
(A1/A2), and if so merge them. Keep the spelling with the most letters read and no look-alike corrections.

**A4. Learned names.** A name read cleanly (no '?') at least twice, in any session, is saved to `item-names.json`
next to `sessions.jsonl`, on this PC only. Later readings snap to a learned name when A1/A2 allow it and only one
learned name fits. This fixes "Sguis?y Liquid" as soon as "Squishy Liquid" has been read twice before.

**A5. Fragments aren't items.** Drop names whose first word is one of the message's own words ("earned",
"at"), and names with fewer than 3 letters ("KI").

**Tests:** the table above as a test, all of its readings in one session, expecting one line per real item, with
the unsure ones (row 9) left apart. Also unit tests for each look-alike pair, and a case where two different
items must *not* merge ("Blue Snail Shell" and "Red Snail Shell").

**What A can't do:** finish names the game cuts off ("Green Mushroo…"), or settle readings with too little in
them ("?l Shell"). That needs a list of real names: B or C.

## 3. Part B: meowdb (needs NiaDB's approval)

> **Dropped (2026-12-13):** meowdb was never switched on and has been removed from MapleTracker (client, settings,
> host and tab). Kept for the record only.

> **Replaced (2026-12-04)** by [MAPLESTORY-IO-PLAN](MAPLESTORY-IO-PLAN.md) step 5: pickup readings now snap to every
> item that can drop in the game data (Etc, Use, Set-up and Equip, not Cash), with no meowdb. What follows is kept
> for the record.

This is [IMPROVEMENT-PLAN](IMPROVEMENT-PLAN.md) step 5d, in more detail.

- **Vocabulary per map:** the current map's page gives its mobs, and each mob's page gives its drops: a short list
  of real names, usually 10–40. Fetch at most one page every 10 s, cached, and credit NiaDB wherever it shows.
- **Snapping:** a reading goes to the vocabulary name it matches best (A1/A2 rules, scored by letters that agree),
  only when it clearly beats the second best. Otherwise it stays as read, marked "?". This also finishes cut names:
  "Green Mushroo" becomes "Green Mushroom Cap".
- **Prices:** the same pages give NPC sell prices, which go into the price book with source `MeowDb` (Free Market
  prices only from meowdb, as now).
- **Older sessions:** the History page snaps a saved session's drop names when it shows them. The file itself is
  left unchanged.
- Items not on the map's list (quest items, event drops) fall back to Part A.

## 4. Part C: the user's item list (if NiaDB says no)

The price book already holds item names, so it becomes the vocabulary. Every item in it is a real name that
readings snap to, as in B. B's per-map list is shorter, so here the "clearly beats the second best" margin is
stricter.

**C0. Fuzzy snapping first.** *in progress (2026-12-04)*. Every drop reading is matched against the list of real
names before anything else guesses, so aliases (`ReadAs`) only have to cover what this can't settle. The list is
the price book, the imported potions and food, and the drops named in the monster list. In order:

1. **Exact name** (ignoring case): take it. Later also an exact `ReadAs` alias, which is a confirmed answer.
2. **Closest name:** a weighted edit distance from the reading to each name, where
   - a known letter costs nothing, and '?' stands for one or two letters for free (or for none, at a small cost);
   - a look-alike costs a quarter: `l I 1 | !`, `0 o u`, `g q 9`, `s 5`, `b 8`, and `rn ↔ m`, `aa ↔ oo`,
     `cl ↔ d`, `vv ↔ w`;
   - a missing or extra space or punctuation mark costs a half, any other letter one;
   - a cut start (A2) skips the start of the name for a quarter: from any letter when the reading starts with '?'
     or lower case and has at least 5 known letters, else from a word with at least 4;
   - a name the game cut short ("Green Mushroo", or anything from a "..." on) may stop early for a half, when the
     reading is at least 10 characters long, '?' included (the game cuts by width, not by what was read).

   The reading takes the closest name when that costs at most ¾ plus one per 8 known letters, and the second
   closest costs at least one more. Readings with fewer than 3 known letters never snap.
3. **Neither:** the reading is counted as today, merging with earlier readings (`FuzzyText.SameName`).

A snapped line keeps the real name, also when a later reading with more letters joins it. Two names that differ
in a real letter ("Blue Snail Shell", "Red Snail Shell") stay apart, because only look-alikes are cheap. Items
not in any list yet are unchanged, so this only helps once the price book has names: importing a CSV, or typing a
price in.

- **Import:** *done (2026-12-02)* for `Name,NpcSell,NpcBuy` (see README); `Tab`, `Maps` and `ReadAs` are still to
  come. A *Prices → Import* button reads a CSV with one item per line (the prices below are made-up examples):

  ```
  Name,Tab,NpcSell,NpcBuy,Maps
  Squishy Liquid,Etc,24,,
  Blue Snail Shell,Etc,6,,Victoria Road: The Forest East of Henesys
  Red Potion,Use,25,50,
  ```

  `Name` is required, as the game spells it. `Tab` (Equip, Use, Etc, Set-up) helps tell items apart. `NpcSell` is
  the shop's buy price for one, `NpcBuy` its sell price (potions). `Maps` is optional: maps where it drops,
  separated by `;`, used like B's per-map list. Free Market prices stay out, as now.
- **Export what was read:** *Prices → Export names read* writes the same CSV, with every name read so far (all
  sessions) and a `ReadAs` column listing its misreadings. The user corrects the names, fills in prices and imports
  it back. Each `ReadAs` spelling is saved as an alias, so the same misreading is right from then on. This way you
  only have to fill in the items you actually loot, not every item in the game.
- **A full list at once:** if you'd rather send me all names and values, any table works (spreadsheet, CSV, a
  paste): name, tab, NPC sell price, and for potions the shop price. I'll convert it to the import format. No
  icons or Free Market prices.
- **Merge by hand:** in the Drops list a line can be merged into another ("this is Squishy Liquid"), saved as an
  alias the same way.

## 5. Steps

0. **C0: fuzzy snapping to the known names, with tests.** *In progress.* Works with the price book that exists
   today, and needs nothing from A.
1. **A1–A3, A5 with tests.** Can start now. Fixes most of the table: Squishy Liquid, Blue Snail Shell,
   Mushroom/Pumpkin, Arrows, Spore.
2. **A4: learned names.**
3. **C: price book as vocabulary, CSV import/export, aliases, merge by hand.** Useful whatever NiaDB answers: B
   still leaves items off the map lists, and manual prices.
4. **B: meowdb vocabulary and prices**, once approved (see the NiaDB request of 2026-12-01).

## 6. Decisions (user, 2026-12-04)

1. **Both:** import a CSV for the full list, and add single items inside the app (*Prices → Add item*: name,
   tab, NPC sell, NPC buy; also reachable from a Drops line via "merge into…" when the name isn't known yet).
   Items added by hand go into the same price book as imported ones and are exported with them.
2. **Unmatched readings are shown as read** (marked "?"), not grouped away. They stay visible so the matching
   can be improved later, and *Export names read* includes them.
