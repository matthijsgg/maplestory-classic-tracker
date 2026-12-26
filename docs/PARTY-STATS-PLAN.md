# Honest party stats: plan

Builds on [PARTY-EXP-PLAN.md](PARTY-EXP-PLAN.md) (how shared EXP is recognised today). That plan estimates the party's levels from the
EXP amounts. This one **knows** them: your level, and each member's name and level. Status: plan, nothing built.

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
| 200 | 72–112 | ±1% |

  Rounding errors mostly cancel over many kills, so session totals are far better than one kill.
- **Who was eligible**: the panel shows who is on your map (lit bar), but not who is AFK. The lowest amount for a mob (a kill you didn't touch) gives it away.
  You 40, others 38, 43 and 47, mob of 200 EXP: 82, 77 or 74 with one of them, 53, 51 or 49 with two, 38 with all. All different. With
  10 EXP mobs they aren't; then the stats say so.
- **A check on the levels**: with E from about 200, a duo's lowest amount moves by about 1 EXP per level. Earlier test data (you 27, mob 41, 15 to 23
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
   display is read with OCR and can be corrected.
2. **Their level, first time**: read from the game's party window if it shows levels (*to be confirmed by a screenshot*). Else the player types it once
   per member. Until then, today's estimate is used, marked "≈".
3. **Later**: remembered per member with the date. When the amounts stop fitting, the level is stale: the tracker looks which higher
   level fits, uses it as "≈" when only one does, and asks when several do. It never changes a typed level silently.

Names, fingerprints and levels stay in one file on this PC (`party-members.json`), with a "Forget all" button. They are never in session exports, diagnostics, shared
drop data or pictures.

## Calculation

Per kill with a known mob, `r` and multiplier `m` (`E' = E × m`): level part `0.8 r E'`, damage part `0.2 d E'`, bonus as read. Over a stretch:

- `your damage = Σ d E' ÷ Σ E'`, with its margin from rounding and from kills with two possible mobs (calculate with both, show the span).
- `same damage solo = Σ d E'`; `party gain = (Σ share + Σ bonus) ÷ Σ d E' − 1`. Not shown when your damage is under 5%: the ratio then means nothing.
- `d` outside 0–1 beyond rounding means a wrong mob, level or eligibility. Count these as misfits. **Over 5% misfits: show no party figures for the stretch, but the
  reason** ("Bo's level doesn't fit any more"). This is what keeps the stats honest.
- Missed kills aren't filled in. The share of kills read is always shown.

A stretch ends when someone joins, leaves, changes map, goes AFK or levels, or you level.

## Tasks

| # | Task | Depends on | Files |
|---|---|---|---|
| **P1** | The maths, from known levels | nothing | new `Core/Party/PartyShare.cs`, tests |
| **P2** | Members: store, type a level, use it in kill naming | P1 | new `Core/Party/PartyRoster.cs`; `KillTracker`, `PartyNaming`, `KillRegimes` |
| **P3** | Recognise members in the panel | nothing | `Vision/Readers/PartyPanelReader.cs`, new `PartyNameReader.cs`; at the end `TrackerEngine` |
| **P4** | Show it: Kills section, window, session log | P1, P2 | `StatsContent`, `SessionLog`, settings page |
| **P5** | Read levels from the party window | the screenshot; P2, P3 | new `Vision/Readers/PartyWindowReader.cs` |

P1 and P3 can run at the same time. The rules in [tasks/README.md](tasks/README.md) apply to all.

**P1. The maths.** Pure functions: `R(your level, others)`, `Band(E, r)`, `Damage(share, E, r)` giving a range, `Eligible(amounts per mob, lit members)` giving every
set that fits, `Totals(kills)` as above. Test against `PartySimulator`, extended with real levels, AFK, sizes 2–6 and mobs of 10–400 EXP. Done when over 100 seeds the true damage
share lies within the shown margin at least 95 times, each additive part adds up to the EXP received, and a level that is 3 off is reported as a misfit in a
duo on 200 EXP mobs.

**P2. Members.** The roster file, and `r` from known levels in place of `PlausibleR`; the estimate stays for unknown members and mixes with known ones. Include level changes.
Done when the simulator shows no more wrong names than today for sizes 2–6 and fewer "X or Y", all `PartyKillTests` pass, and without
levels nothing changes.

**P3. Recognition.** From each `PartyPanelRow`, cut the name, make it independent of the background (the map shows through) and of grey (member away),
and compare. Unsure is "unknown", never the nearest. Done when the same name matches over different backgrounds, lit and grey, and similar names (Bo / B0) don't.
Test with drawn names; real screenshots locally only, never committed.

**P4. Display.** One party line in the HUD ("Party ≈+21% · you ≈41%"), the full block in the window, per stretch in the history. Levels are typed where the member is listed.
Session log: optional fields, without names (`level` only). Done when a solo player sees nothing new and every figure has its "≈" or margin.

**P5. Party window.** Only if the screenshot shows levels there. Read when the window is open; never ask the player to open it more than once per new member.

## Needed from the owner

1. A screenshot of the game's **party window**, and one of the party panel with a member away. Decides P5.
2. One recorded party session (10 minutes) with everyone's level written down: the real check of the formula, which so far rests on one duo with a partner level that was only roughly known.
