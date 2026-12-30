# MapleTracker.Aggregate

Dummy data and the daily totals for shared data. The shapes are in
[docs/shared-data/CONTRACT.md](../../docs/shared-data/CONTRACT.md); the why in
[docs/SHARED-DATA-PLAN.md](../../docs/SHARED-DATA-PLAN.md).

```
dotnet run --project tools/MapleTracker.Aggregate -- <command> [options]
```

Game data comes from MapleTracker's maplestory.io cache on this PC
(`%LOCALAPPDATA%\maplestory-classic-tracker\cache\maplestory-io\MCW\<build>\`, or `--game-data <root>`), read through
Core's `GameDataClient`: anything not cached is fetched from maplestory.io, one request a second, and cached. Nothing
from maplestory.io is committed to the repository; the tests use a small made-up build.

## Commands

### `dummy --out <dir> [--installs 80] [--days 30] [--seed 1] [--end-day yyyy-mm-dd] [--maps 25] [--raw-maps 0.15] [--offline] [--max-requests 50]`

Writes `contributions.ndjson` (one upload body per line, with `_secret`) and `truth.json` (CONTRACT §5).

- **Maps**: a list of training-map names is looked up in the game data, and their spawn lists are read (fetched when not
  cached, at most `--max-requests`). Maps whose monsters give the same EXP keep only the commoner one (the tracker would
  call them "X or Y"). `--maps` of them are picked, spread over the levels. With other game data (tests) every map is a
  candidate.
- **Raw map names** (`--raw-maps`, `RawMapNames`): that share of records name their map as an older or other client might,
  "Street: Name" with now and then a misread street, l for I or lower case, only where the aggregator turns it back into the
  same map (`GameIndex.CanonicalMap`). `0` for clean names only. The app itself sends the bare name (CONTRACT §1).
- **True drop table** (`truth.json` `drops`): per monster, mesos (55–75%), the Etc items named after it (20–55%, a second
  4–12%), two potions for its level (≈1–3%), up to two equips of a fitting required level (0.3–1%), an ore from level 20.
- **Players**: a job path (no pirates; 15% send `job: null`), a start level (1–55), a skill factor, a play rhythm, full
  loot or not (65%), party-prone or not (30% of players party 45% of their sessions; in a party a map gives 1.4–3.0× the kills,
  fixed per map, and each player 55% of the EXP, so 0.8–1.6× solo's EXP an hour). They level by the real EXP table on maps fitting their level; kills an hour
  come from the map's spawns, the job, the level against the map's and the skill; EXP = kills × the monster's real EXP.
  10-minute stretches with a shifting mix of monsters, 3% missed kills, 1% unnamed; not full loot picks up 60–95%.
- **Special cases** (`truth.json` `cases`): duplicates (5 uploads sent twice), a stretch with more pickups than kills
  allow, an upload with an unknown field (on its own, as it refuses the whole upload), a drop cheater (10× rates, kept
  under the server's pickup bound), an EXP cheater (4×), an install with one day, party and EXP-event (×2, three days)
  records, `job: null` installs, and a misread monster name. `truth.json` `expPerHour` is a typical player's (skill 1)
  rate per `map|levelBand|job` at the band's level + 2.
- The same seed, end day and game data give the same files. `--end-day` defaults to today (UTC), so the days pass the
  server's 30-day window.

### `seed --to <url> --file <contributions.ndjson> [--allow-remote]`

Posts every line gzipped to `/api/v1/contributions`, the `_secret` moved to `X-Install-Secret`, and the upload's newest
record day as `X-Dev-Received-Day` (read only by a Worker with `DEV_SEED=1` in `.dev.vars`: then the IP limit is lifted
and installs get their real upload days, as `--from-contributions` assumes). Refuses any host but `localhost`/`127.0.0.1`
unless `--allow-remote`. Prints records accepted, duplicates and rejected, and uploads refused by status.

### `run --out <dir> (--from <url> [--page 5000] | --from-file <export.ndjson> | --from-contributions <file>) [--private <dir>] [--img <dir>] [--no-icons] [--offline] [--max-requests 1000] [rules]`

Writes every file of CONTRACT §4 under `--out` (e.g. `web/public/data/v1`), compact JSON, for the newest game data build
in the records.

- `--from` pages through `/api/v1/admin/export` with the admin token from the environment variable
  `SHARED_DATA_ADMIN_TOKEN` (or `--token <t>`, meant for a local Worker's `dev-admin-token`: a token on the command line
  ends up in the shell's history); `--from-file` reads export lines; `--from-contributions` applies the server's rules
  locally (below), so it runs without a server.
- Rules (CONTRACT §4.9): `--profile standard` (the default) or `--profile small` (a pool of a few friends), and single
  values on top: `--min-players`, `--min-days`, `--thin-players`, `--new-install-days`, `--outliers on|off`, `--cap on|off`.
  The values used go into `meta.json` (`profile` is `custom` when single values changed a profile), and the run prints them.
- `held.json` (held installs and why) and `report.json` (records used and left out, unknown names) go to `--private`:
  by default beside the data folder (for `…/data/v1` that is `…`), never inside it, and never in a `public` folder
  (for `web/public/data/v1` they go to `web/aggregate-private/`, which git ignores).
- A `--out` or `--img` folder holding the website fixture's `.fixture` marker is replaced whole.
- Icons: each monster's and item's icon in the output is written to `--img` (default `…/img`, beside `data/`, so
  `/img/mob/{id}.png` and `/img/item/{id}.png` on the site), unless already there. An item's comes with its details
  (fetched anyway for its NPC price); a monster's from `/api/MCW/{build}/mob/{id}/icon`. `--no-icons` skips them.
- `--offline` asks maplestory.io nothing: missing details give `null` (level, HP, NPC price), missing icons are skipped.

### `review [--held <held.json>] [--from <url>] [--release <install> | --hold <install> | --ban <install>]`

The installs held for review, in plain lines: from `held.json` (default `web/aggregate-private/held.json`; the daily
workflow keeps it as a private artifact, `gh run download -n held-installs`), each with its reasons and whether it was
left out or, with `--outliers off`, only listed as a warning. With `--from <url>` it also lists, from the Worker, the
installs set to `held` or `banned` and the server's status of each held one.

`--ban <install>` sets the server status `banned` (its uploads get 403 and the aggregator leaves out what it sent),
`--hold` sets `held` (stored, left out), `--release` sets `ok` again. All three call
`POST /api/v1/admin/installs/{id}/status` on `--from`. The aggregator's own holds are tested afresh at every run: releasing
doesn't make an outlier count; banning keeps it out for good.

The admin token is read **only** from the environment variable `SHARED_DATA_ADMIN_TOKEN`, never from the command line.
In PowerShell, for this window only, without it landing in the history:

```powershell
$env:SHARED_DATA_ADMIN_TOKEN = Read-Host -MaskInput 'Admin token'   # PowerShell 7; in Windows PowerShell 5.1: see DEPLOY.md
dotnet run --project tools/MapleTracker.Aggregate -- review --held held.json --from https://<worker>.workers.dev
Remove-Item Env:SHARED_DATA_ADMIN_TOKEN
```

`--from` must be `https://`, or `http://` to localhost (the token goes with every request).

## The rules (PLAN §5)

| Rule | What the code does |
|---|---|
| One build | Only records of the newest game data build. |
| New and blocked installs | Records of installs whose status isn't `ok`, or with uploads on fewer than `--new-install-days` days (standard 2, small 1), are left out. |
| Names | A record naming a map, monster (each part of "X or Y") or item the build doesn't have is left out; counted by name in `report.json`. |
| EXP outlier | Solo, no-event map records per map and level band: a player with ≥ 0.5 h there whose EXP/h is over 3× the median of at least 3 others is held. |
| Drop outlier | Rates from all solo, no-event stretches (capped); per player and item, the pickups expected from their own kills. Held when P(X ≥ seen) < 0.001 ÷ the items tested for that player (Bonferroni), and seen ≥ 2× expected. |
| Held | Left out of everything, listed in `held.json`. With `--outliers off`: listed in `held.json` with `leftOut: false`, and counted. The EXP test always needs 3 other players. |
| 25% cap | An install counts for at most 25% of a cell's hours and of a monster's kills, of the total before the cap, but never less than an equal share (below 4 players 25% can't be reached). Hours: its records oldest first, the one crossing the cap in part. Kills: its stretches oldest first, kept while no monster in them goes over. |
| Drop rates | `DropRates.Build` (expectation–maximisation where monsters share a map) over solo stretches with `expMultiplier` 1, no drop table (rates come from the data alone). Per monster: from full-loot stretches when those have 3 players and 2 days, else from all (`fullLoot: false`). A drop is shown with 3 players who picked it up on 2 days, and only when its 95% range doesn't reach 0 (on mixed maps the others may explain every one). |
| EXP/h and the rest | Per cell (map × band × all/group/job × solo/party): each player's own rate (EXP ÷ hours under the cap), then median and 25th/75th percentiles across players, 3 figures. Records with `expMultiplier` ≠ 1 or null are left out of the rows. `expPerHour` includes approximate EXP (levels 57+); a row or `byLevel` entry gets `expApproximate: true` when more than half of its hours (after the cap) are approximate. Null with fewer than 3 players. Party `unknown` is in no row. |
| Threshold | Rows, maps, monsters, drops and items need 3 players and 2 days. |
| Map drops | Pickups per kill over the map's solo no-event stretches × the map's solo kills an hour; items picked up by 3 players on 2 days. |
| Map extras | `byLevel` has `potionCostPerHour` (the cell's potion cost, as in the training rows). `party`: per band where the party and the solo cell (all jobs) both have EXP an hour, party median ÷ solo median, averaged weighted by party hours; null without such a band. |
| meta | `expTable` is Core's `ExpTable.ToNext` for levels 1–99. |
| Joins | Level, HP, EXP, ids from the monster spawning on the map (else the lowest id of that name); NPC price, category from the item; street and every id of the map name; monsters the map spawns but nobody killed have `killShare` 0. |

## Server rules for `--from-contributions`

Every field check of CONTRACT §1; an unknown field anywhere, or a bad envelope, refuses the whole upload; a bad record
only itself. First secret per install, 24 uploads per install per day, duplicates by record id. The server's day of an
upload is taken as the newest record day in it (the dummy uploads after each session), and `installDays` is the count
of those days. The limit per IP isn't simulated.

## Tests

`dotnet test tests/MapleTracker.Aggregate.Tests`: keys and collisions, potion cost per band, the party summary (weighting,
bands without solo left out, null), `meta.expTable`, medians and quartiles, rounding, the Poisson
tail, "1 in N" and its order, thresholds, the cap, the EXP hold, event/party records out of EXP/h, approximate EXP in it and marked, jobs (the same as Core's `JobNames`) and
groups, unknown names, the monster and map pages, the server rules, and end to end on made-up game data: dummy → server
rules → aggregator, where ≥ 90% of the 95% ranges (of drops expected ≥ 20 times) cover the true rate, both cheaters are
held, and the EXP/h medians are within 15% of the truth.

## Not tested

- `run --from` and `seed` against the Worker: run by hand on localhost with `DEV_SEED=1` (2026-12-30, see
  [LOCAL-RUN.md](../../docs/shared-data/LOCAL-RUN.md)); the totals matched `--from-contributions`. No automated test talks
  HTTP.
- Icons: fetched once by hand (148 of them); the tests don't fetch.
- Real players' data, the class reader's job names, and maplestory.io builds other than 3.1.
