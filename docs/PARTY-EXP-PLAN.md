# Plan: counting and naming kills in a party

A plan for getting kill counts, missed-kill estimates and mob names right when the EXP per kill comes from
a party share. It also covers members who go AFK or leave the map. Read the README's *Kills* section and
[KillTracker](../src/MapleTracker.Core/Tracking/KillTracker.cs) first. Steps marked **needs the user** need
screenshots or a recording from a real party session.

## 1. How party EXP works in Classic (research, 2026-12-02)

None of this is official. Nexon has not published the formula. It comes from community pages, mainly
meowdb's [Leveling formulas](https://meowdb.com/msclassic/formulas/leveling), its
[EXP calculator](https://meowdb.com/msclassic/exp-calculator) and [glossary](https://meowdb.com/msclassic/guides/maplestory-classic-glossary),
[MSCWHub](https://mscwhub.com/en/guides/party-exp), [MapleLand Hub](https://maplelandhub.com/classic/en/guides/classic-party-exp)
and [metaroad](https://metaroad.gg/maplestory-classic/archives/party-exp-party-grinding-guide). The pages
themselves could not be fetched from the build environment, so this is from search summaries. Check it in Step 0.

- **Who shares (eligibility).** Members on the **same map and channel** who **attacked, took damage or used a
  skill in the last ~10 s**. A member on another map gets nothing. A member who is AFK on the same map is
  not eligible either. The others then get EXP as if that member wasn't in the party. This matches what
  the user sees: an AFK or away partner makes your EXP solo again.
- **Share** (meowdb model):
  `Pool = MobExp × PartyDamage / MobMaxHp` (lower when someone outside the party also hit the mob),
  `Share = max(1, round(Pool × (0.8 × YourLevel / EligibleLevels + 0.2 × YourDamage / PartyDamage)))`.
  80% is split by level and 20% by damage on *that* mob. A member who did no damage still gets the 80% level part.
- **Party bonus**, on top of the share: `Bonus = b > 0 ? max(1, round(Share × b)) : 0`, `Total = Share + Bonus`.
  The pages give b as +10% per extra eligible member, up to +30%. Some add +5% per extra member who hit the same mob, up to +55%.
  An older pre-release guide gave higher numbers. Rounding is half up (7.5 → 8), with the share rounded first.
- **Other notes.** One guide says EXP capsules and some event bonuses don't apply while sharing. One result
  mentions a recent change to party rules. So **the tracker must learn from what it sees and use the formula
  only as a model**, never as hard-coded truth.
- **Messages.** Each eligible member gets EXP for every mob the party kills. So a "You received EXP" message
  also appears for a partner's kill, as the README already says. **Confirmed by the user (2026-12-02):** in a
  party the bonus is a **separate line in yellow** under the EXP line. The exact wording and colour still need a
  screenshot (Step 0).

### What other trackers do

- meowdb's [Grind Tracker](https://meowdb.com/msclassic/grind-tracker) estimates kills as
  *EXP gained ÷ average EXP per kill on the map*, from start and end values you type in. It says party play
  and level differences make this approximate. It does nothing per kill.
- Meso Tracker, the commercial Classic tracker cited in IMPROVEMENT-PLAN.md: nothing public on party handling.
- No tracker found that tells solo kills from party kills. So we are on our own here, but this tracker
  already has more to work with than they do: the EXP of every single kill, plus the exact status bar.

## 2. What goes wrong today

Counting itself is sound. One EXP message is one mob that died and gave you EXP, whether you, a partner or
nobody in particular killed it. What breaks are the parts that assume a mob always gives the same amount:

1. **The yellow bonus line is invisible.** [InkMask.ShadowedText](../src/MapleTracker.Vision/Glyphs/InkMask.cs)
   keeps only near-white pixels (`luminance − saturation ≥ 90`). Pure yellow (255,255,0) scores 226 − 255 = −29.
   The Windows OCR fallback is also limited to `maxSaturation: 90`. So the bonus line is never read, and nothing
   parses it. The bar rises by share + bonus, so every party kill leaves bonus EXP that no message explains.
   `Settle` then sends it to `OtherExp`, or, when the chunks add up, turns it into **phantom missed kills**.
   The log also moves up two rows per party kill while only one line is seen. `PickupLogTracker` handles that
   (`MaxShift` 8), but only half as many kills fit between two reads.
2. **Missed-kill estimate uses the whole map's median** (`MapKills.Typical`). Solo and party amounts on
   one map mix, so a missed kill during a party stretch is converted at the wrong rate. The checks against
   the whole map's min and max (`MaxMissedInOneChunk`, `exp * 2 < min`) have the same problem.
3. **The kill list breaks into one line per amount.** A duo share varies with damage on each kill,
   so a session shows dozens of lines like "1× 37 EXP", "1× 41 EXP".
4. **Naming in a party is weak.** `PartyShareLimit = 1.35` is only an upper bound. Shares can be anything
   from 1 up, so most fit several mobs. With a 55% bonus a share can also go above 1.35 × the mob's EXP.
   A party share can also equal another mob's solo EXP by chance and get named as a solo kill.
   The multiplier search can also be thrown off by party amounts.
5. **Rounding.** `ExactMob` uses `Math.Round`, which in .NET rounds 7.5 to 8 but 8.5 to 8 (to even). The game
   rounds half up. Use `MidpointRounding.AwayFromZero`.
6. **Someone outside the party hitting your mob** (shared damage) lowers even a solo kill's EXP (the `Pool`
   term). Today that looks like a party share.

## 3. Design

### 3.1 Keep counting as it is; add a *regime* per kill

Every EXP message stays one kill. On top of that, each kill gets a regime:

| Regime | Meaning | EXP |
|---|---|---|
| `Solo` | no other eligible party member (solo, partner AFK or away) | exact mob EXP × multiplier |
| `Shared` | at least one other eligible member | share + bonus, varies per kill |
| `Unknown` | can't tell yet | — |

The regime affects only naming, the missed-kill estimate, how the list is grouped and what is shown.
It never affects whether something is counted. Regimes change freely during a session (partner goes AFK
→ 10 s later `Solo` → comes back → `Shared`). So classify per kill, not per session.

`KillTracker` keeps a per-kill record (`time, map, amount, bonus, regime`) next to today's `Amounts` dictionary.
That is a few thousand small records per session at most. The recent-window logic below needs it.

### 3.2 Regime signals, strongest first

1. **The yellow bonus line** (confirmed to exist). An EXP line with a bonus line right under it ⇒ `Shared`.
   `bonus / share` gives b, so the number of eligible members (10/20/30%, +5% steps for hitters). An EXP line
   whose next row is another message ⇒ `Solo`. Exact for every message, with no mob data needed.
   Pairing: a bonus line belongs to the EXP line directly above it (one row up, same read or the read before).
   - Bonus line read, its EXP line missed ⇒ still one kill (counted as missed, `Shared`, amount ≈ bonus / b).
   - EXP line read, bonus line missed or still unread ⇒ `Unknown` until the line below it is read. Then the
     bar check (signal 2) decides: bar gain ≈ share × (1 + b) ⇒ `Shared`.
2. **Bar vs message.** The bar gains share + bonus. Unexplained bar EXP of about b × share right after a kill
   is a missed bonus line, not a missed kill.
3. **Exact mob EXP** (when mob data is available): `amount == roundHalfUp(E × k)` for a mob on the map ⇒
   `Solo`, *if* the kills around it in time are also solo-like. This guards against a share that matches by chance.
4. **Pattern, without mob data.** Solo amounts on a map are a few values that repeat exactly. Shared amounts
   spread. Over a window of the last ~10 kills on the map: ≤ 3 distinct values, each seen ≥ 2× ⇒ `Solo`.
   Many distinct values ⇒ `Shared`. Switch only after ~4 kills agree (hysteresis), and label the kills in
   between `Unknown`. Weak spot: in a party, mobs you didn't hit at all give a fixed "floor" amount (see
   3.4) that also repeats, so a partner doing all the killing looks solo. Signal 1 resolves this. Signal 4 is only a fallback for stretches where the yellow line can't be read.
   Without them, show such stretches as unknown rather than guess.
5. *(Optional, only if screenshots show it)* a party marker on screen, e.g. party HP bars. Not planned until Step 0 shows one.

### 3.3 Missed kills (status bar EXP without a message)

Convert unexplained bar EXP using the **recent** amounts, not the whole map's median: the median of the
last ~15 kills on the same map within ~3 min, from the regime current at that time. Apply the same
change to the "too big to be kills" and "too small to be a kill" checks (recent max and min instead of
all-time). Once Step 1 reads the yellow bonus line, bar and messages line up again and the phantom kills from 2.1 go away.

### 3.4 Naming party kills (needs mob data, i.e. meowdb approval)

For one stable party (same members, same levels), let r = YourLevel / EligibleLevels, a constant. The
amounts for mob X then lie in a **band**:

`floor_X = round(E_X × 0.8r) (+bonus)` … `top_X = round(E_X × (0.8r + 0.2)) (+bonus)`

- **Floors repeat exactly**: every mob of type X that you didn't hit gives the same `floor_X`. The
  ratio between two mobs' floors equals the ratio of their EXP (`floor_X / floor_Y ≈ E_X / E_Y`). That names
  mobs **without knowing anyone's level**: match the repeating low values on a map to the mobs whose EXP
  ratios fit, then r follows.
- The other amounts are assigned to the mob whose band contains them. If bands overlap, name the
  line "≈ X or Y" or leave it unnamed. Never pick one at random.
- **Party episodes.** r and b change when someone joins, leaves, goes AFK or levels. Start a new episode
  when the bonus % changes (signal 1), after a `Solo` stretch, or when the floors shift. Fit each episode
  separately. Until an episode has enough kills (~10), use the widest bands (r unknown: `0 < 0.8r + 0.2 < 1`).
- Bonus 0 but amount below a mob's EXP ⇒ `Solo (shared damage)`. Name it from the band `[1, E]` and mark it ≈.
- This replaces `PartyShareLimit`. Find the multiplier (EXP event) from `Solo` kills only.

### 3.5 What the user sees

- **Kills** keeps meaning "mobs that gave you EXP", including a partner's kills on the same map. The README says so.
- Kill list: solo lines as today ("12× Slime"). Shared kills are one line per mob, or per map without mob data:
  `≈ 23× Slime (party, avg 7.4 EXP)` or `23× party kills, avg 7.4 EXP (5–11)`. No more one line per amount.
- A small "solo / party" indicator, from the regime of the last kills, so the user sees when the partner
  dropped out.
- *(Optional, once floors are reliable)* "mobs you hit" vs "kills by others": amounts above the floor mean you
  did damage. This says nothing about who got the last hit, so label it as hits.

### 3.6 Saved data

`sessions.jsonl`: split `expAmountsByMap` into solo and shared (`soloAmountsByMap`, `partyAmountsByMap`). Add
per-episode info (bonus %, floor values, kills). Old lines keep their current shape and read as `Unknown`.
Shared kills from earlier sessions can then be named once meowdb data arrives.

## 4. Steps

### Step 0: Real party data (**needs the user**)
A duo session of ~10–15 min with diagnostics on, using *Record pickup log* (make its length a setting, or
run it several times). Write down the times of each phase:
1. both fighting on one map;
2. partner AFK on the same map for > 30 s;
3. partner on another map;
4. partner back and fighting;
5. *(if possible)* a third member.

From it we need: frames with the yellow bonus line (its exact wording, colour and whether it is always
directly under its EXP line), confirmation that partner kills give you a message, and the bar-vs-message totals (`kills.Exp`,
`exp.GainedSession`, `OtherExp`, `EstimatedMissed`) per phase. Label `truth.json` as for the pickup replay,
with the regime per message. That recording becomes the regression test for everything below.

### Step 1: Read the yellow bonus line
- **Vision:** let `InkMask.ShadowedText` also accept yellow ink (high R and G, low B, with the same shadow and
  contrast test), or build a second yellow mask and merge the lines. Keep a colour tag per line
  (`PickupLogLine.Yellow`). Check that grass, hay and leaves (yellow-green) don't turn into text: the samples in
  `samples/user` plus the Step 0 frames. Add any glyphs the yellow line uses that the font lacks
  (`Calibrate build-pickup`).
- **Parser:** a `BonusExp` pattern list in `PickupPatterns` for the wording from Step 0, and
  `PickupKind.ExpBonus`.
- **Tracker:** `PickupLogTracker` pairs a bonus line with the EXP line one row above it.
  `KillTracker.Kill(share, bonus, map)` credits the bar with share + bonus. A bonus with no EXP line is a
  missed kill.
- `ScreenshotPolicy`: a new reason (`exp-bonus-unread`) when the bar shows party-like extra EXP but no bonus
  line was read, so reader gaps show up in diagnostics.
- Fix `ExactMob` rounding (2.5).
- Tests: parser cases, plus a test that party kills leave no unexplained bar EXP and no phantom missed kills.

### Step 2: Regime per kill
Per-kill records and the classifier in 3.2: signal 1, then 3, then 4. Use the hysteresis there. Log the regime per
counted EXP message in `diag.log` (`read.PickupCounted`: `Exp 40+4 shared`).
Tests use a **simulator** built on the formula in section 1. It generates a duo session with random damage
splits, an AFK stretch and an away stretch, with the bonus line read, sometimes missed, and never read. Assert the counts (always
exact), the regimes (per stretch, allowing ~4 kills of lag at each switch) and that solo stretches name mobs exactly.

### Step 3: Missed kills from recent amounts
As 3.3. Test: a simulated solo → party → solo session with ~5% of messages dropped. The estimated missed
kills come within ±1 of the truth per stretch. Today's whole-map median fails this.

### Step 4: Kill list and overlay
`KillLine` gets a regime and average/range fields. Update `MergeLines`, `StatsContent` and the README *Kills* section
as in 3.5.

### Step 5: Naming party kills
Floors, ratios, bands and episodes as in 3.4, all in `KillTracker.Identify`. It can be built and tested now with the
simulator and made-up mob lists, but it is only useful once meowdb is approved (mob EXP per map).
Remove `PartyShareLimit`.

### Step 6: Saved data and docs
`SessionLog` as in 3.6. Add a README note on what "Kills" means in a party and that party names are always "≈".

## 5. Open questions for the user

1. ~~Is the bonus shown separately?~~ Yes, a yellow line. Still needed: a screenshot with its exact text.
2. Do kills by a partner on the same map show up in your log? (Expected: yes.)
3. Should "Kills" stay "mobs that gave you EXP" (today), or should the tracker also try to show "mobs you hit"?
4. Is 3-member and larger parties worth testing, or is duo the main case?
