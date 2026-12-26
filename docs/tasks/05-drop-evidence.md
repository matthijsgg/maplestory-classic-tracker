# 05: Drop rates, collected locally

**Goal.** Record what is needed to say "Horny Mushroom drops its cap about 1 in 3 kills (412 kills, 28–38%)". Everything stays on
this PC in this task, in a form that task 06 can share without converting or guessing.

## What we can and can't measure

We see *pickups*, not drops. The honest name is **picked up per kill**. It is below the real drop rate when loot is left lying, someone else takes it
or a line isn't read. And a pickup doesn't say which monster it came from. So record evidence with its quality, and filter when
calculating. Never throw context away at recording time.

## The record

One line per **stretch** in `drop-evidence.jsonl` (new, next to `sessions.jsonl`). A new stretch starts when any of these changes: map, party
size, EXP multiplier, character level band, game data version, or after 30 minutes.

| Field | Note |
|---|---|
| `schema` | 1 |
| `id` | random, so a stretch counts once |
| `day` | date only, no time |
| `app`, `gameData` | versions |
| `mapId`, `levelBand` | map as id; level in bands of 5 |
| `party` | 1 = solo; else members on the map |
| `multiplier` | EXP event multiplier; a drop event can't be seen, so null = unknown |
| `minutes` | active only |
| `kills` | per monster id: own, by the party, probable; plus kills not named |
| `drops` | per item id: count of pickups, total quantity |
| `mesos` | pickups, total |
| `quality` | estimated missed kills, unidentified drops, unread log lines, seconds the log was covered |

No character name, no party names, no exact level, no clock time.

## Files

- New in `Core/Drops/`: `DropEvidence.cs` (record), `DropEvidenceRecorder.cs`, `DropEvidenceLog.cs` (write like `SessionLog`),
  `DropRates.cs` (calculation).
- `Core/Tracking/TrackerSession.cs`: `FeedPickupLog` is where kills and drops arrive. Keep the hook there to a line or two.
- Look at `KillTracker`/`KillStats` (names, probable, own and party), `LearnedDrops.cs`, `GameData/DropTable.cs`, `DropVocabulary.cs`.

## Do

1. **Record.** Kills are named afterwards and names can still change, so take them when the stretch closes, not when the kill is
   read. Drops first in a stretch may belong to kills of the previous map: leave out pickups in the first seconds after a map change
   that come before any kill. Only sure item names (`known`) count; others go to `quality`. Exclude quest rewards and items a player dropped where the log tells them apart; note it where it doesn't.
2. **Calculate**, per monster and item:
   - Use an item only where **one** monster of that map can drop it. `DropTable` is from v83, not Classic, so it can wrongly say
     "only one". Maps with a single kind of monster are the best evidence; keep these two classes apart.
   - Rate = pickups ÷ all kills whose loot you could have taken. Solo: own kills + estimated missed. Party stretches are recorded but not used for
     the rate, since loot goes to others.
   - Leave out stretches with poor quality (start: over 5% missed kills or unread lines, or under 50 kills).
   - Show pickups, kills and a 95% Wilson interval. No rate under 100 kills; then only "seen".
   - Quantity per pickup apart from the chance (arrows, potions, mesos come in stacks).
3. **Show**: a table in the main window (monster → items, chance, kills it rests on), and "Export" to a JSON file of the records.
4. **Settings**: on/off (on: it is local) and "Delete collected drops".
5. README: what is recorded, where, and that it isn't sent.

**Tests:** simulated sessions with known rates come back within the interval in about 95 of 100 seeds; two monsters sharing an item gives no rate; party
stretches don't change the rate; map change; a crash halfway loses at most the open stretch (see `SessionLog`'s autosave); a scan that no
player name or clock time can reach the file.

**Done when** those pass and a stretch can be re-read by a newer version (unknown fields ignored).
