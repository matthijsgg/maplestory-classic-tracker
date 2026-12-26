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
- **Messages** (seen in the duo session of 2026-12-04, Ant Tunnel I, frames `frame-20261204-*`). Each eligible
  member gets EXP for every mob the party kills:
  - **your kill:** a white `You received EXP (+23)`;
  - **a party member's kill:** the same wording in **yellow**, smaller (`+15`: without your damage only the level
    part, `round(Pool × 0.8 × r)`);
  - **the bonus**, for both kinds: a yellow `Bonus EXP for PARTY (+2)`, always directly under its EXP line.

  Duo numbers: a Horny Mushroom gives 41 solo, 23 + 2 for yours and 15 + 2 for your partner's, which fits the
  formula with r ≈ 0.45 (your level 27, your partner's about 33) and a 10% bonus. Yellow ink is (162, 162, 20) where
  white is (203, 203, 203): red = green, almost no blue, about 0.68 of white's brightness. The cave behind is as
  yellow, but orange or dull and without the text's shadow. Not seen yet: whether a mob you hit but a partner
  finished is white or yellow.
- **Party bonus per size** (meowdb [Leveling formulas](https://meowdb.com/msclassic/formulas/leveling), read
  2026-12-04): `Bonus = min(0.30, 0.10 × (EligibleMembers − 1)) + 0.05 × (MembersWhoDamagedIt − 1)`, so with one
  attacker 2/3/4/5/6 members give 10/20/30/30/30%, up to 55% when all 6 hit. meowdb's glossary gives
  12/30/40/50/60% for 2–6 instead. Learn b from what is seen; don't hard-code either.

### First party session (2026-12-02, 13:59–14:08)

A short session as a level 25 Swordsman ("Huismus", party leader) with diagnostics on. Source:
`samples/user/diag.log` (entries from 12:58 UTC) and the 13 `samples/user/diag-frames/frame-20261202-*.png`.
Times below are local (UTC+1). `samples/` is gitignored, so this data exists only on the user's machine.

**No kill was seen being shared.** Taken together:
- **ZapTax**, the other party member, is greyed out in every frame (grey name, empty grey HP bar). So they were never on
  the same map and channel, or were offline. As a result, the whole session was *solo while in a party*.
- **Senithz** joined and left the party between 14:01:30 and 14:03:14 (the chat lines appear in between). No
  saved frame shows them in the party panel.
- No yellow line in the pickup log in any frame. Every EXP line is white and repeats a fixed amount:
  Rain-Forest East 1, 13, 19; Forest East 2, 8, 12, 13, 15, 19; Blue Mushroom Forest 4, 7, 12, 35.
- The only odd amounts are **+20 and +5, once each, at 14:02:53** in the Blue Mushroom Forest, inside the
  Senithz window. The bar rose 42 there while those lines add up to 25. They could be duo shares of a
  35 and a 7 mob, but no frame covers that moment, so it stays unconfirmed. (The tracker counted the +20 and dropped the +5.)

So the yellow line's wording and colour are **still unknown**. This session did, however, turn up two signals the plan did not have:

- **The party panel** sits right under the minimap (at 1366×768: x 0–165, y ≈ 150–190 when the minimap
  is collapsed, ≈ 212–250 when it's expanded). It has one row per member: a star for the leader, the name, an HP bar.
  Your own row has a white name and a red bar. A member who can't share (another map or channel, or
  offline) has a **grey name and an empty grey bar**. It's still unknown how a member on your map looks;
  probably a white name and their own red bar. See 3.2, signal 0.
  (2026-12-26: two other projects say the names are **black** on a see-through light grey panel, and dark grey when away.
  To be settled by a screenshot; see P3 in [PARTY-STATS-PLAN.md](PARTY-STATS-PLAN.md).)
- **Chat system lines** `'Senithz' has joined the party.` / `'Senithz' have left the party.` (sic, "have")
  in salmon/pink in the chat box. They mark when the party changes, but the chat can scroll or be hidden.

Two things limit what this session can tell us. After the switch to 1920×1080 at ~14:03:45, no pickup line
was read; those reading problems are being handled separately, so only the 1366×768 part counts here. Also,
diagnostic frames are saved only on triggers, about one every 20 s at most, and they missed the only party
moment completely. Step 0 needs a continuous recording.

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

0. **The party panel** (seen 2026-12-02, see section 1). No panel, or no member besides you with a
   lit name ⇒ `Solo`, with certainty: nobody can be eligible. This covers the common case of being in a party
   with a partner who is away, which was the whole of the first session. A lit partner doesn't mean
   `Shared`: an AFK partner on the same map isn't eligible but still shows. Signal 1 decides that.
   The panel is cheap to read: find the rows below the minimap and test name and bar pixels for grey versus colour.
   Read it every 1–2 s. The number of rows changing marks a new party episode (3.4), as do the chat
   lines "has joined / have left the party" when they're visible.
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
4. **Pattern, without mob data.** Solo amounts on a map are a fixed set of values that repeat exactly. Shared
   amounts spread. Don't cap the number of distinct values: the first session had **6 solo values on Forest
   East** (2, 8, 12, 13, 15, 19) and 4 in the Blue Mushroom Forest. Test instead whether new kills repeat
   amounts already seen on the map. Over the last ~10 kills on the map, ≥ 8 that equal an earlier solo-like amount ⇒
   `Solo`. Mostly new values ⇒ `Shared`. The first session's 1366×768 stretch is the solo baseline to tune this on. Switch only after ~4 kills agree (hysteresis), and label the kills in
   between `Unknown`. Weak spot: in a party, mobs you didn't hit at all give a fixed "floor" amount (see
   3.4) that also repeats, so a partner doing all the killing looks solo. Signal 1 resolves this. Signal 4 is only a fallback for stretches where the yellow line can't be read.
   Without them, show such stretches as unknown rather than guess.
(The earlier idea of a party marker on screen is now signal 0.)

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
- A small "solo / party" indicator, so the user sees when the partner dropped out. It comes from the party
  panel (signal 0) when the panel is readable, and otherwise from the regime of the last kills.
- *(Optional, once floors are reliable)* "mobs you hit" vs "kills by others": amounts above the floor mean you
  did damage. This says nothing about who got the last hit, so label it as hits.

### 3.6 Saved data

`sessions.jsonl`: split `expAmountsByMap` into solo and shared (`soloAmountsByMap`, `partyAmountsByMap`). Add
per-episode info (bonus %, floor values, kills). Old lines keep their current shape and read as `Unknown`.
Shared kills from earlier sessions can then be named once meowdb data arrives.

## 4. Steps

### Step 0: Real party data (**needs the user**)
A first attempt on 2026-12-02 had no partner on the map, so no shared kill (see section 1). It did give a solo-in-party
baseline and the party panel. For the next attempt:
- Stay at one resolution for the whole recording. Use 1366×768 until the 1920×1080 reading fixes are in.
- Check that the partner's name in the party panel is **lit**, not grey, before starting phase 1.
- Keep the chat box showing the *All* tab, so the join/leave lines are captured.
- Use a continuous recording. The trigger-based diag frames missed the only party moment last time.

A duo session of ~10–15 min with diagnostics on, using *Record pickup log* (make its length a setting, or
run it several times). Write down the times of each phase:
1. both fighting on one map;
2. partner AFK on the same map for > 30 s;
3. partner on another map;
4. partner back and fighting;
5. *(if possible)* a third member.

From it we need: frames with the yellow bonus line (its exact wording, colour and whether it is always
directly under its EXP line), the party panel with a lit partner, with an AFK partner and with an away partner (is AFK
visible there at all?), confirmation that partner kills give you a message, and the bar-vs-message totals (`kills.Exp`,
`exp.GainedSession`, `OtherExp`, `EstimatedMissed`) per phase. Label `truth.json` as for the pickup replay,
with the regime per message. That recording becomes the regression test for everything below.

### Step 1: Read the yellow bonus line
- **Vision:** let `InkMask.ShadowedText` also accept yellow ink (high R and G, low B, with the same shadow and
  contrast test), or build a second yellow mask and merge the lines. Keep a colour tag per line
  (`PickupLogLine.Yellow`). Check that grass, hay and leaves (yellow-green) don't turn into text: the samples in
  `samples/user` plus the Step 0 frames. `frame-20261202-140102-pickup.png` is a hard case: yellow and olive
  leaves sit right behind the EXP lines, and about 900 of their pixels pass a plain R, G > 200, B < 120 test. Add any glyphs the yellow line uses that the font lacks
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
A **party panel reader** (signal 0): find the rows under the minimap, and read each row's name and whether it's lit. Use the
2026-12-02 frames (1366×768, minimap collapsed and expanded, and 1920×1080) as the first test images.
Then per-kill records and the classifier in 3.2: signal 0, then 1, then 3, then 4. Use the hysteresis there. Log the regime per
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

### Progress (2026-12-02)

Built and tested with the simulator (`tests/MapleTracker.Core.Tests/PartySimulator.cs`), not yet with a real duo
session. Everything below still needs checking against Step 0.

- **Step 1**, the tracker side: `PickupKind.ExpBonus` with a *guessed* default pattern (`PickupPatterns.BonusExp`:
  "Bonus EXP (+4)", "Party Bonus (+4)", "(+4) Party Bonus"). `PickupLogTracker` counts a bonus line right after the
  EXP line above it, and reports EXP lines with another message right under them (`ExpWithoutBonus`).
  `KillTracker.Bonus` pairs it with its kill, and a bonus line without an EXP line becomes a missed shared kill that
  takes its bar EXP. The `exp-bonus-unread` screenshot reason and the rounding fix (2.5) are in. **Not done:** the
  yellow ink mask and glyphs. They need real yellow lines to check against leaves and grass, so the reader doesn't
  see the line yet.
- **Step 2**: `PartyPanelReader` finds the panel by its HP bars, without OCR, and reads each row as lit or grey. It
  is right on all nine 2026-12-01/02 frames tried (both minimap sizes, 1920×1080), and returns nothing under the
  inventory or a loading screen. Each kill gets a regime (`KillRegimes`) and is logged as `Exp 40+4 shared`. One
  signal is new beyond 3.2: the bar works both ways. Bar EXP the size of a bonus right after a kill is its unread
  bonus line (shared). A kill whose message the bar matched exactly, with nothing left over, had no bonus (solo).
  With the yellow line never read, that alone gets every simulated stretch right after the switch (AFK partner
  included). No panel means no party (confirmed by the user, question 6), so solo; the panel isn't read while
  the inventory is open or on a loading screen, which can cover it. A bonus line read always means a party (user,
  2026-12-02): read while no panel is found, the panel counts as covered, for the kills since it went too, until
  it is seen again. The line-under evidence is only trusted once
  a bonus line has been read.
- **Step 3**: missed kills use the last 15 kills on the map within 3 min, of the regime current then. A count is
  only taken if the recent min and max kill can add up to the missing EXP; of those counts, the one nearest
  EXP ÷ average wins. The median overcounted shares. Two older faults came up in the simulator and are fixed: a
  message could explain a missed kill's bar EXP, or a bonus left over from the kill before. Each double-counted
  a missed kill. A message now only takes bar EXP from the last 2 s, at least its own size.
- **Step 4**: `KillLine` has `Regime`, `Min`, `Max`, `Map` and `Average`. Party lines show as `23× party kills ·
  Forest East, avg 7.4 (5–11)` or `≈ Slime (party)`, with a "Party:" row in the Kills panel. The README is updated.
- **Step 5**: `PartyNaming` uses floors, bands and episodes, and `PartyShareLimit` is gone. Small shares leave r
  loose (0.50 and 0.55 both fit), so every r that scores close to the best is kept. A kill is named only from
  what all of them allow, and episodes with mostly 1–2 EXP shares aren't named at all. Over 5 party setups ×
  40 seeds no kill was named wrong. 21–78% were named one mob (none with 3–8 EXP mobs), most of the rest "X or Y".
- **Step 6**: `sessions.jsonl` keeps `expAmountsByMap` (all kills), plus `soloAmountsByMap`, `partyAmountsByMap`
  and `partyEpisodes` (bonus %, floors, members).

## 5. Open questions for the user

Answered 2026-12-04 unless marked otherwise:

1. **Yellow line:** settled by the 2026-12-04 frames, see section 1.
2. **Partner kills on your map show up in your log:** yes, as a yellow line.
3. **"Kills" stays "mobs that gave you EXP".** No "mobs you hit" view (drop the optional item in 3.5).
4. **Test every party size, 2 to 6.** The simulator runs each size, with the bonus table from section 1.
5. **Senithz was on your map at 14:02:50** on 2026-12-02, so the +20 and +5 at 14:02:53 were most likely
   party EXP (probably one of them a yellow partner-kill line). **ZapTax was a friend who was offline**, which
   matches the grey row in the panel.
6. ~~Can the party panel be closed or minimised?~~ No (2026-12-02): no panel means no party. Only other windows
   can cover it (the inventory, seen 2026-12-01).

### Progress (2026-12-04)

Built from the duo session of 2026-12-04 (7 minutes, Ant Tunnel I). Before it, the tracker counted only your 70
kills; your partner's ~100 became 98 estimated "missed" kills, and the bonus came only from the bar (169 EXP).

- **Reading yellow:** `InkMask.ShadowedText(yellow: true)` takes min(red, green) × 1.47 as brightness and needs
  red ≈ green and little blue; the shadow test is the same, so the letters come out pixel for pixel as in white and
  the pickup font reads them. `PickupLogReader` reads both colours and keeps the colour per line
  (`PickupLogLine.Yellow`); where both find a line on one row, the one that parses wins. Test: the 12 log frames of
  2026-12-04 (`SampleReadingTests.Reads_yellow_party_lines`): every clear line in the right colour, none in the
  wrong one. Faded lines and lines with the cave or a mob in front are missed in a single read, as white ones are.
  "PARTY" reads as "PAR?" ("TY" touch); the bonus pattern doesn't need it.
- **Counting:** a yellow EXP line counts as `PickupKind.ExpPartner`: one kill (`KillTracker.Kill(partner: true)`),
  always shared, and proof of a party. Its bonus line pairs with it as with yours.
- **Shown:** the EXP panel's "Party bonus" (`KillStats.PartyBonusExp`: bonus lines read, bar bonus for unread ones,
  and bonus lines whose EXP line was missed), the Kills panel's "By your party" (`PartnerKills`). Both are saved in
  `sessions.jsonl`.
- **Kill list never split by map** (the user, 2026-12-04: "by monster"): one line per monster, solo and party kills
  together; unnamed, one per amount ("40× 23 EXP · party"), party amounts seen fewer than 3 times in one
  "party kills" line. Saved lines no longer have a map.
- **Larger parties:** an unread bonus may be as big as the party's size allows (`KillTracker.MaxBonusFor`, from the
  panel's member count), not just 10% over recent ones. The simulator runs 2–6 members with partner kills
  (`PartySimulator.PartnerKills`) and the bonus table; every kill is counted once and the bonus adds up exactly,
  with bonus lines read, sometimes missed or never read.
- **Naming:** once a partner's kill is read in an episode, only partners' amounts can be floors (yours took your
  damage). Without that, a run of your own 23s could pass for another mob's floor and name its kills wrongly.
  Tried and dropped: "a partner's repeated amount must be a floor" (wrong names with small shares, where kills you
  helped with repeat too). Shares under 4 EXP are named against bands 1 EXP wider at each end (rounding; a wrong
  name in a party of 4 before). Over 100 seeds × 2, 3, 4 and 6 members no kill was named wrong. Bigger parties give
  small shares and few names.
- **Still open:** amounts alone often leave your own kills "X or Y": in the Ant Tunnel example a partner of about
  level 88 with a Zombie Mushroom's floor at 15 fits the numbers too. The partner's level (not on screen) or a
  level-range rule for party EXP would rule that out.
