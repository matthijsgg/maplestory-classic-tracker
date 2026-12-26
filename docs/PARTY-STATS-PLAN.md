# Honest party stats: plan

Builds on [PARTY-EXP-PLAN.md](PARTY-EXP-PLAN.md) (how shared EXP is recognised today). That plan estimates the party's levels from the
EXP amounts. This one **knows** them: your level, and each member's name and level. Status: P1 (the maths), P2 (members and
levels), P3 (names) and P4 (the display) are built and connected, tested with the simulator, and not yet checked against a real session.

## What the player gets

> **Party with Aria (33) and Bo (29)** · 48 min · read 97% of kills
> Your EXP 99K = level part 63K + damage part 16K + bonus 20K
> You did **≈41%** of the damage (±2%)
> The same damage solo: ≈82K, so the party gave you **≈+21%**

(Example numbers, worked out with the formula below: you level 40, monsters worth 200K EXP in all.) "Kills" stays as decided: mobs that gave you EXP, yours and the party's apart, never split by map.

## Why levels make it precise

The formula (community, checked in PARTY-EXP-PLAN.md), for a mob worth `E`:

```
r = your level ÷ sum of the levels of everyone eligible (you too)
d = your part of the damage, 0–1
share = max(1, round(E × (0.8 r + 0.2 d)))        the bonus is a line of its own
```

Today both `r` and `d` are unknown, so a mob is named from a band whose edges are estimated. With levels `r` is known, and then:

- **The mob**: the share must lie between `0.8 r E` and `(0.8 r + 0.2) E`. Fewer mobs fit, so fewer "X or Y".
- **Your damage**: `d = (share ÷ E − 0.8 r) ÷ 0.2`, per kill. Because of rounding, the precision depends on the mob:

| Mob EXP | band at r = 0.45 | damage known to |
|---|---|---|
| 10 | 4–6 | ±25% |
| 41 | 15–23 | ±6% |
| 100 | 36–56 | ±2–3% |
| 200 | 72–112 | ±1.25% |

  Over many kills rounding errors cancel only in part: kills you didn't touch, or did alone, are all rounded the same way. Measured in the
  simulator (duo, 60 kills): ±0.3% with 200 EXP mobs, ±1.2% with 100, ±3% with 41 and ±16% with 10. More kills hardly help: 600 give the
  same. So with small mobs your damage stays a rough figure.
- **Who was eligible**: the panel shows who is on your map (lit bar), but not who is AFK. The lowest amount for a mob (a kill you didn't touch) gives it away.
  You 40, others 38, 43 and 47, mob of 200 EXP: 82, 77 or 74 with one of them, 53, 51 or 49 with two, 38 with all. All different. With
  10 EXP mobs they aren't; then the stats say so. **One low amount isn't enough**: a 53 is also possible, with some damage of yours, for each
  set with a lower floor (51, 49, 38). Only when the lowest amount *piles up* (5 times or more, and at least 4 × (its neighbour's count + 1)) is it taken as
  the floor. In the simulator (80 kills) that left just the true set in 100 of 100 sessions with 200 EXP mobs, and in none with 10 EXP mobs.
- **A check on the levels**: with E from about 200, a duo's lowest amount moves by about 1 EXP per level around
  level 40 (0.4 around level 100, so there 1 level off often doesn't show). Earlier test data (you 27, mob 41, 15 to 23
  EXP) fits only a partner of 31–34; they were about 33.

## What stays unknown (and is said so)

- **Who did what in a party of 3+.** EXP shows your damage, not how the rest divides. Only in a duo is the other's damage `1 − d`. We'll never
  show a damage ranking of others.
- Whether you landed the last hit is known (white line); which partner did isn't.
- The formula isn't published by Nexon. Sources disagree on the bonus (it is read from its own line, so that doesn't matter) and on a maximum level gap for
  sharing. The gap rule isn't assumed: a member the amounts never include is shown as "not sharing".
- "The same damage solo" assumes you'd have had the same monsters to hit. It is a comparison, not a prediction.

## Where names and levels come from

The party panel under the minimap shows names and HP bars. We read only the bars today, and as far as known it shows no levels. So:

1. **Who is there**: a small fingerprint of each name's pixels in the panel. The same picture is the same member, without having to read it. A name for
   display is shown only when its letters can be nothing else (never with an I or l in it); else the player types it.
2. **Their level, first time**: read from the game's party window, which shows levels (the owner, 2026-12-26); the player is asked to open it when one is missing. Or the player types it once
   per member. Until then, today's estimate is used, marked "≈".
3. **Later**: remembered per member with the date. When the amounts stop fitting, the level is stale: the tracker looks which higher
   level fits, uses it as "≈" when only one does, and asks when several do. It never changes a typed level silently.

Names, fingerprints and levels stay in one file on this PC (`party-members.json`), with a "Forget all" button. They are never in session exports, diagnostics, shared
drop data or pictures.

## Calculation

Per kill with a known mob, `r` and multiplier `m` (`E' = E × m`): level part `0.8 r E'`, damage part `0.2 d E'`, bonus as read. Over a stretch:

- `your damage = Σ d E' ÷ Σ E'`, with its margin from rounding and from kills with two possible mobs (calculate with both, show the span).
- `same damage solo = Σ d E'`; `party gain = (Σ share + Σ bonus) ÷ Σ d E' − 1`. Not shown when your damage may be under 5% (the low end of its range): the ratio then means nothing.
- `d` outside 0–1 beyond rounding means a wrong mob, level or eligibility. Count these as misfits. **Over 5% misfits: show no party figures for the stretch, but the
  reason** ("Bo's level doesn't fit any more"). This is what keeps the stats honest.
- Misfits alone miss a level that is typed too **high**: the band moves down, and only kills that were nearly all yours stick out at the top (you 40, partner 38
  typed as 41, 200 EXP: 82–122 becomes 79–119). So a stretch is also refused when the lowest or highest amount piles up inside the band
  instead of on its edge (mobs of 100 EXP or more only; smaller ones pile up by themselves).
- Not in the margin, because EXP can't show it: a wrong level too small to be noticed (1 EXP is 2.5% of the damage on a 200 EXP mob), and someone outside the
  party hitting your mobs, which looks like less damage by you.
- **Someone AFK for a while may leave no trace** (see P2), so in a party of 3+ each kill counts with every set of members it can have had. That makes the
  range honest, and wide: often 30–70 points with mixed mobs.
- Missed kills aren't filled in. The share of kills read is always shown.

A stretch ends when someone joins, leaves, changes map, goes AFK or levels, or you level.

## Tasks

| # | Task | Depends on | Files |
|---|---|---|---|
| **P1** | The maths, from known levels | nothing | new `Core/Party/PartyShare.cs`, tests |
| **P2** | Members: store, type a level, use it in kill naming | P1 | new `Core/Party/PartyRoster.cs`; `KillTracker`, `PartyNaming`, `KillRegimes` |
| **P3** | Recognise members in the panel (built, and joined to the roster in `TrackerEngine`) | nothing | new `Vision/Readers/PartyNameReader.cs`; at the end `TrackerEngine` |
| **P4** | Show it: Kills section, window, session log | P1, P2 | `StatsContent`, `SessionLog`, settings page |
| **P5** | Read levels from the party window | the screenshot; P2, P3 | new `Vision/Readers/PartyWindowReader.cs` |

P1 and P3 can run at the same time. The rules in [tasks/README.md](tasks/README.md) apply to all.

**P1. The maths.** Pure functions: `R(your level, others)`, `Band(E, r)`, `Damage(share, E, r)` giving a range, `Eligible(amounts per mob, lit members)` giving every
set that fits, `Totals(kills)` as above. Test against `PartySimulator`, extended with real levels, AFK, sizes 2–6 and mobs of 10–400 EXP. Done when over 100 seeds the true damage
share lies within the shown margin at least 95 times, each additive part adds up to the EXP received, and a level that is 3 off is reported as a misfit in a
duo on 200 EXP mobs.

*Built (2026-12-26):* `PartyShare` (`R`, `Band`, `Damage`, `Eligible`, `Totals`). Over sizes 2–6, mobs of 10–400 EXP, with and without an AFK member, and 5, 60 or 600 kills,
the true damage share lay within the margin in 97–100 of 100 seeds. You 40, partner 38, 60 kills: 3 too low and 3 too high were both reported in 100 of 100. By the
5% rule alone, 3 too high was reported in 98, but in only 36 when no kill was all yours; the pile-up rule finds the rest. Two limits no method gets round:
- 3 too high can't be seen if you had some damage on every kill but never nearly all of it.
- At high levels 3 off can round to the very same amounts on 200 EXP mobs (you 96, partner 122). With at most 30 levels between you this never happens while your
  levels add up to 217 or less.
- In bigger parties one wrong level shows later. Checked with a separate simulation (mobs of 41, 100 and 200 EXP, 200 runs; you 40, others 38, 43 and 47):
  with one level 3 off, figures were still shown in 12–22% of the runs at 60 kills, 1–5% at 120 and none at 300. They were then about 2–3 points off, at worst
  5, and mostly outside the margin. 1 off is never reported there and costs under 1 point. **For P4:** in a party of 3+, mark the figure "≈" without a ± until about 120 kills.

**P2. Members.** The roster file, and `r` from known levels in place of `PlausibleR`; the estimate stays for unknown members and mixes with known ones. Include level changes.
Done when the simulator shows no more wrong names than today for sizes 2–6, more kills with one name and fewer without any, all `PartyKillTests`
pass, and without levels nothing changes. (First version: "and fewer X or Y". That can't be met honestly, see below.)

*Built (2026-12-26):* `PartyRoster` (who, and their level), `PartyLevels` (who can have been eligible), `PartyStretch` (what `PartyShare.Totals` takes) and
`PartyLevelCheck` (does a level still fit). In the simulator (you 25, others 28, 24, 31, 26 and 33; four lists of 2–7 mobs of 10–200 EXP, 20 runs of 160 kills each):

| Members | One name, today → known levels | "X or Y" | No name | Wrong names, of 12,800 |
|---|---|---|---|---|
| 2 | 32% → 60% | 32% → 38% | 36% → 3% | 7 → 0 |
| 3 | 16% → 29% | 31% → 40% | 53% → 31% | 0 → 0 (one AFK half the time: 232 → 0) |
| 4 | 15% → 23% | 24% → 26% | 61% → 51% | 0 → 0 (36 → 0) |
| 5 | 12% → 18% | 15% → 33% | 73% → 49% | 2 → 0 (29 → 0) |
| 6 | 12% → 20% | 15% → 25% | 73% → 55% | 0 → 0 (27 → 0) |

- **"X or Y" goes up** where kills had no name before. In parties of 5 and 6 with only two mobs (40 and 70 EXP) it also takes from the single names (46% → 39%, 45% → 37%).
  Today's estimate takes one r for the whole stretch there, and is sometimes wrong when someone goes AFK (27–28 of 3,200).
- **Every set of lit members counts for a name**, also those the kills around speak against. Leaving those out gives about 5 points more single names, but also
  wrong ones whenever someone is AFK for only a few kills, which leaves no trace. The stretches do narrow the sets, over 20 kills in a row.
- **A level more than known is allowed for in names**: nobody sees at once that a member levelled, and with the exact level one level more gave up to 9% wrong names
  on one of the lists. A level further off can still give wrong names until the check below notices: over the same lists 2% of a duo's kills when 2 too low, 6% when 4 too
  low, under 1% when 1 too high.
- **One unknown member on the map**: the estimate, as today. The known levels rule nothing out then, since each of them may be AFK and the unknown one can have any level.
- **Stale levels**: in a duo on 200 EXP mobs 1, 3 or 5 levels more were found right in 59–60 of 60 runs after 60 kills. With smaller or mixed mobs several levels often fit: then the
  player is asked. In a party of 3+ any member can be the one, so there it nearly always asks. With 10–42 EXP mobs a few levels don't show at all (nor do they change names).
  In 1,800 runs with right levels there were 2 false alarms (party of 4, mixed mobs), and a wrong level was only inferred once in 9,000 other runs, for a level typed too high.

*Margins with AFK members (P2b, 2026-12-26).* With one member AFK for 20 of every 60 kills, the true damage lay outside the range far too often. Two causes: kills just before
or after the change, counted in the neighbouring stretch, and breaks inside a stretch that never showed, because the kills also fit the other set. On mixed mobs the second
was about two thirds of the misses. Now `PartyStretch` gives each kill every r it can have had: from the 20 kills around it, or from any 5 in a row that a set explains
(a break of 5 kills or more is allowed for, a shorter one can leave the figure a little off). No kills are left out. Use `PartyStretch.Totals()`.

Also new: an amount that piles up is no longer taken for damage that would have spread over the amounts beside it. Simulated: you 40, others 38, 43, 47, 33, 36; 200 kills, 35% without
your damage, 10% all yours; 60 seeds. True share inside the range, and the width of the range in points, before → after:

| Members | Mobs 24/41/88/150 | 24/41/88/150, AFK | 120/200 | 120/200, AFK | only 200 | only 200, AFK |
|---|---|---|---|---|---|---|
| 2 | 100%, 2.7 → 2.7 | | 100%, 0.9 → 0.9 | | 100%, 0.8 → 0.8 | |
| 3 | 100%, 28 → 47 | 63% → 100%, 20 → 50 | 100%, 27 → 22 | 67% → 100%, 20 → 32 | 100%, 0.9 → 1.8 | 29% → 99.7%, 1.2 → 7.6 |
| 4 | 100%, 31 → 52 | 87% → 100%, 22 → 61 | 100%, 29 → 28 | 97% → 100%, 24 → 40 | 100%, 0.8 → 4.0 | 30% → 99.6%, 1.0 → 8.9 |
| 5 | 100%, 44 → 70 | 100%, 38 → 72 | 100%, 28 → 35 | 99% → 100%, 26 → 42 | 100%, 1.0 → 5.5 | 38% → 99.6%, 1.1 → 8.6 |
| 6 | 100%, 42 → 72 | 100%, 40 → 75 | 100%, 27 → 33 | 100%, 25 → 41 | 100%, 0.9 → 6.0 | 43% → 100%, 1.1 → 8.8 |

- **It can't honestly be narrow in a party of 3+ with several kinds of mobs.** The pile rule alone would take 2–13 points off the ranges without AFK, but allowing for unseen AFK adds more
  than that in most cases. Taking the mix of mobs from the certain kills would narrow it further, but only by assuming you do the same damage to every kind of mob.
- Over 539 setups (7 mob lists, uneven mixes, 7 ways of dealing damage, regular and irregular AFK; 200 seeds each) all but one held in at least 95%; the exception had 94.5%, at most 0.9 points off.
  The 5 kills were chosen on these same setups (20 and 10 gave under 95% in 22 and 9 of them).
- **Assumed: your part of the damage varies from kill to kill.** If it is nearly the same on every kill (within 0.02), the range can be wrong, by up to about 40 points in a party of 3+. That was
  already so for some setups before; the pile rule adds a few. Spread over 0.05 or more it held.

**P3. Recognition.** From each `PartyPanelRow`, cut the name, make it independent of the background (the map shows through) and of grey (member away),
and compare. Unsure is "unknown", never the nearest. Done when the same name matches over different backgrounds, lit and grey, and similar names (Bo / B0) don't.
Test with drawn names; real screenshots locally only, never committed.

*Built (2026-12-26), never tried on a real panel:* `PartyNameReader`. The fingerprint is the exact shape of the letters, so two are the same only when
every pixel is. A name is taken only when its letters come out clean; else there is no fingerprint and a later look must do. In a stretched window it reads the solved pixels, or sharpens the averaged ones first
(`Unblur`). To check it: `Calibrate party-names <raw screenshot.png> --art --zoom rows.png` (the output shows names: keep it local).

- **How the panel looks** comes from two other projects that agree with each other: [Maple.GD](https://github.com/y-ufo/maplegd) (rebuilds the game's window) and
  [Maple Classic Exp Overlay](https://github.com/beanguri/Maple-Classic-Exp-Overlay) (measured the bars and the panel on recordings). A see-through light grey panel, 150 wide or the widest name + 100, so names are never
  cut off; names in Arial 12 from 22 in, star or bullet before them in columns of their own. A new member with a long name moves all names, so the place isn't part of the fingerprint.
- **Measured on drawn panels** (invented names over pictures of real maps, half of them one letter apart; 1366×768 and 1920×1080, solved and averaged): no wrong "same" in 190,000 comparisons of
  similar names and 1.6 million of others; the same name was "same" in all but 2 of 47,000 and never "different". A name was read in 99–100% of looks when black on a panel that covers 60% of the map; with 35% in 89–96% (dark
  grey names 37–52%), and with white names straight on the map in 22–42%. About 0.5 ms per member and look.
- **Not settled: the letters' colour.** Our notes of 2026-12-02 say white (grey when away); the two others say black (Maple.GD: #404040 when away). The reader takes any grey from black to white.
- **Can't be told apart:** names that differ only in a capital I for a small l: the font draws them the same. In one party, neither then gets a fingerprint; in different parties they pass for each other.
- **Unsure, not different:** names 1–3 pixels apart (i/l, h/n, C/O).
- **Still possible:** something that covers exactly the last letters of a name of up to 50 pixels wide leaves a shorter name. It is only wrong if another member has that name. So take a member as known, or new, only after
  two equal looks some seconds apart.

**P4. Display. Built.** One party line in the HUD ("PARTY ≈+21% · you ≈41%") and the Kills panel, the full block in the window, the session's figures in the History page. Levels are typed on the Party page, where the member is listed.
Session log: the optional field `party` (`SessionParty`): party size, kills, ranges; no names, ids or levels. A solo player sees nothing new and every figure has its "≈" or margin.

- **Adding up stretches** (`PartySummary.Combine`): low ends to the low end, high to high, as if all were off to the same side (the same monsters are rounded the same way
  every time, so errors don't cancel). Your damage: the average weighted by the monsters' EXP, that weight a range too where a kill can be two monsters. In simulated sessions
  of 3 to 10 stretches (levels gained, two maps, 2 to 6 members, also with somebody AFK in turns) the truth was inside for damage, solo EXP, damage part and gain
  in 100 of 100 sessions of every kind: more than the 95% aimed at, so the ranges are on the wide side.
- **What is shown follows from the width** (`PartyText`): up to 10 points one number, wider the range rounded outwards, over 40 points the HUD says so instead. The gain's
  width is taken relative to the EXP it compares. So it gets more exact by itself when `PartyShare`'s ranges do.
- **What is missing** (`PartyProblem`) is noted per kill and as of now. Figures stay while they cover at least half the party kills; below that a problem you can solve is shown instead.
- **±** in a party of 3+ only from 120 kills with the same people and levels (at most 5% of the kills may lack that).
- Working it out takes 20 to 60 ms for 6,000 kills, so it is kept for 5 s, and a minute while no kill is read.

**P5. Party window. Decided (2026-12-26): it shows levels, and the player is asked to open it.** Waits only for a screenshot: where the names and levels
are in it isn't known. Known from another project (mscw-battle-analysis): its title reads "PARTY LIST [2/6]".

- **Asking:** when the level of someone on your map is missing, or no longer fits the kills, the HUD's party line says "open the party window" in place of
  "type levels in MapleTracker". One look settles everyone in it. Ask again only for someone new or a level that stopped fitting. Typing stays possible.
  Don't ask before the reader works: an instruction that does nothing is worse than typing.
- **Reading** (`PartyWindowReader`): only while the window is open; two equal looks before a level counts, 1 to 250.
- **Whose level:** the name in the window must be the same as a member's (`PartyNameReader.Compare`, if the window draws names in the same font; to be checked). Not
  sure: no level, never the nearest name. Never by the order of the rows alone. Your own row must agree with the status bar's level, else nothing of that look is used.
- **Which wins:** a level read replaces a typed or inferred one, with the date. Reading it never lowers a level that was read before without two more looks.
- **Meanwhile:** the window may cover the party panel; then no presence is read, instead of a wrong one.
- Names and levels stay in `party-members.json` as before.

## Needed from the owner

1. A screenshot of the game's **party window**, and one of the party panel with a member away (the whole
   window, as PNG). The first shows P5 where to read, the second shows whether P3 looks for names in the right place and colour.
2. One recorded party session (10 minutes) with everyone's level written down: the real check of the formula, which so far rests on one duo with a partner level that was only roughly known.
