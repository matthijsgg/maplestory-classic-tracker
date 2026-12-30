# Shared data: contract (v1)

The exact shapes every layer builds against: the app (sender), the Worker (ingest), the aggregator, and the website. Why
each choice was made: [../SHARED-DATA-PLAN.md](../SHARED-DATA-PLAN.md). Change this file first, in its own commit, when a
shape has to change; a field's meaning never changes within a version.

## 0. Conventions

- JSON, UTF-8, camelCase field names. Numbers are JSON numbers; counts are integers.
- **Day**: UTC date `"2026-12-29"`. Never a time of day.
- **Level band**: `floor(level / 5) * 5`, so `35` means levels 35–39 and `0` means 1–4. Null when the level isn't known.
- **Game data build**: maplestory.io's MCW version as the app's `GameDataStore` knows it, e.g. `"3.1"`. Totals are made per
  build and never mixed. Records without a known build are not sent.
- **Names** are the English names in that build, as the tracker writes them (`DropStretch`). A kill can be `"X or Y"` when
  both give exactly the same EXP. A **map** is the build's `name` alone, without its street (`streetName`): `"Ant Tunnel I"`,
  never `"Dungeon: Ant Tunnel I"` (see `map` in section 1).
- **Keys** (aggregates and URLs): the name lowercased, every run of characters other than `a–z0–9` turned into one `-`,
  trimmed of `-`. `"Forest Up North IX"` → `forest-up-north-ix`, `"Curse Eye or Cold Eye"` → `curse-eye-or-cold-eye`.
  When two names give the same key within one file, the later one gets `-2`, `-3`, … in name order.
- **Jobs**: the keys in section 7. `null` = not known.
- **Party**: `"solo"`, `"party"` (any kill's EXP was shared) or `"unknown"`, as `DropStretch.Party`.

## 1. Upload

`POST /api/v1/contributions`

Headers:

| Header | Value |
|---|---|
| `Content-Type` | `application/json` |
| `Content-Encoding` | `gzip` (required in production; plain JSON accepted when the Worker's `ALLOW_PLAIN` is set, for local dev) |
| `X-Install-Secret` | 64 lowercase hex characters, made once per install with a cryptographic RNG, kept DPAPI-encrypted by the app |
| `X-Dev-Received-Day` | Local seeding only: a day (`"2026-12-21"`). Read only when the Worker's `DEV_SEED` is set (`.dev.vars`, never `wrangler.jsonc`); then it is the upload's received day for the limits, `installs.first_day`/`last_day`/`days` and `records.received_day`, and the per-IP limit is lifted. Without `DEV_SEED` it is ignored. A malformed day with `DEV_SEED` gives 400. `MapleTracker.Aggregate seed` sends each upload's newest record day. |

Body (decompressed at most 256 KB, compressed at most 64 KB):

```json
{
  "schema": 1,
  "install": "3f1c9a0e5b7d4c2a8e6f1b3d5c7a9e0f",
  "tracker": "0.5.0",
  "gameData": "3.1",
  "job": "spearman",
  "stretches": [
    {
      "id": "9b2f0c6e1d8a4f3b9c7e5a1d2f4b6c8e-3",
      "version": 1,
      "day": "2026-12-29",
      "map": "Forest Up North IX",
      "levelBand": 35,
      "expMultiplier": 1,
      "party": "solo",
      "fullLoot": true,
      "kills": { "Curse Eye": 52 },
      "unnamedKills": 2,
      "missedKills": 3,
      "drops": [ { "item": "Curse Eye Tail", "times": 20, "quantity": 20 } ],
      "unidentifiedDrops": 1,
      "mesoDrops": 30,
      "mesos": 1450
    }
  ],
  "maps": [
    {
      "id": "9b2f0c6e1d8a4f3b9c7e5a1d2f4b6c8e-m0",
      "day": "2026-12-29",
      "map": "Forest Up North IX",
      "levelBand": 35,
      "expMultiplier": 1,
      "party": "solo",
      "playMinutes": 48.2,
      "exp": 152340,
      "expApproximate": false,
      "kills": 640,
      "mesos": 22410,
      "itemsNpcValue": 18000,
      "potionCost": 4200
    }
  ]
}
```

### Fields and server checks

- A field not listed **anywhere** (envelope, a record, a drop entry) refuses the **whole upload** (400,
  `unknown field: maps[0].x`).
- Every listed field must be present. Nullable fields are sent as `null`, **never left out** (a record missing one is
  refused: `missing levelBand`).
- Every other check failing on a record rejects that record only; a check on the envelope rejects the whole upload.

**Envelope**

| Field | Type | Check |
|---|---|---|
| `schema` | int | `1` |
| `install` | string | `^[0-9a-f]{32}$` |
| `tracker` | string | `^\d+\.\d+\.\d+$`, ≤ 16 chars. `0.0.0` (development builds) refused unless `ALLOW_DEV_BUILDS` is set |
| `gameData` | string | `^\d+(\.\d+){0,3}$` |
| `job` | string or null | a key from section 7 |
| `stretches` | array | 0–60 items |
| `maps` | array | 0–30 items; `stretches` and `maps` not both empty |

**stretch** (a `DropStretch`; the app sends `Level` as `levelBand` and drops `Tracker`/`GameData`, which the envelope carries)

| Field | Type | Check |
|---|---|---|
| `id` | string | `^[0-9a-f]{32}-\d{1,4}$`: `<session>-<index in the session's stretches>`. The app's own `DropStretch.Id` is `<session>-<window>-<n>`; the app sends the contract's form instead (`ContributionBuilder`). **Both sides are right as they are: don't "fix" either.** |
| `version` | int | `1` |
| `day` | string | a valid date, from 30 days before the server's UTC day to 1 day after |
| `map` | string | 1–60 printable chars. The build's map `name`, spelled as the build spells it, without the street: the app saves what the minimap shows ("Dunoeon: Ant Tunnel I", cut off or misread) and turns it into the build's name before sending (`ContributionBuilder`, `GameMapNames.Canonical`): street split off, the name matched allowing OCR mistakes, the street only to tell equally close names apart, a cut-off reading only when it is the start of exactly one name. Several maps of one name (in different streets) are one `map`. **A record whose map can't be matched for sure is not sent**, nor one on `"Unknown map"`; the preview counts them. The server doesn't check names; the aggregator also takes `"Street: Name"` and names equal but for spaces, case and l/I/1 (`MapNames.Key`), and counts any other name as unknown (section 4) |
| `levelBand` | int or null | multiple of 5, 0–200 |
| `expMultiplier` | number | 1–5 |
| `party` | string | `solo` / `party` / `unknown` |
| `fullLoot` | bool | |
| `kills` | object name → int | 1–40 entries, names 1–80 chars, each count ≥ 1; sum ≤ 1,200 (2 a second for 10 minutes) |
| `unnamedKills` | int | ≥ 0, ≤ sum of `kills` × 4 |
| `missedKills` | int or null | ≥ 0, ≤ 1,200 |
| `drops` | array of `{item, times, quantity}` | ≤ 80 entries, unique items, `item` 1–80 printable chars, `times` ≥ 1, `quantity` ≥ `times`, `quantity` ≤ `times` × 300 |
| | | **sum of `times` ≤ (kills read + missed) × 3 + 5** (no more pickups than kills allow) |
| `unidentifiedDrops` | int | ≥ 0, same bound as `times` |
| `mesoDrops` | int | ≥ 0, ≤ (kills read + missed) + 5 |
| `mesos` | int | ≥ 0, ≤ `mesoDrops` × 50,000 |

**mapStat** (a `SessionMapRecord`, cut down)

| Field | Type | Check |
|---|---|---|
| `id` | string | `^[0-9a-f]{32}-m\d{1,3}$` (session id, `m`, index in `byMap`) |
| `day`, `map`, `levelBand`, `party` | | as in stretch |
| `expMultiplier` | number or null | 1–5; null when the session can't tell (kept out of EXP/h) |
| `playMinutes` | number | > 0, ≤ 1,440 |
| `exp` | int | ≥ 0; `exp / playMinutes` ≤ 200,000 (12 M EXP/h ceiling) |
| `expApproximate` | bool | true when from the bar's percentage |
| `kills` | int | ≥ 0, ≤ `playMinutes` × 120 |
| `mesos` | int | ≥ 0, ≤ `playMinutes` × 100,000 |
| `itemsNpcValue` | int | ≥ 0, the items looted at NPC sell price, potions and food included |
| `potionCost` | int | ≥ 0, `SessionMapRecord.PotionCost` |

### Answers

| Status | When | Body |
|---|---|---|
| 200 | stored (some records may be refused) | `{"accepted": 7, "duplicates": 1, "rejected": [{"id": "...", "reason": "drops exceed kills"}]}` |
| 400 | envelope wrong, unknown field, missing secret or content type, bad JSON | `{"error": "..."}` |
| 401 | admin endpoints without the right `Authorization: Bearer` token | `{"error": "admin token required"}` |
| 403 | the secret doesn't match the install's first secret, or the install is banned | `{"error": "..."}` |
| 413 | too large | |
| 429 | over a limit; `Retry-After` in seconds | |

Limits: 24 uploads per install per UTC day; 100 per IP hash per UTC day (lifted with `DEV_SEED`, local only). The IP hash is
`SHA-256(daily salt + IP)`, the salt changing every UTC day and kept only in the Worker's memory/D1 for that day.

### Other endpoints

| Method and path | What | Auth |
|---|---|---|
| `DELETE /api/v1/installs/{install}` | Deletes every record of the install and marks it deleted (its ID can't be used again). 204. An install never stored: 204, and nothing is written. | `X-Install-Secret` |
| `GET /api/v1/admin/export?after={seq}&limit={n}` | NDJSON of records with `seq > after`, oldest first, `n` ≤ 5,000 (default 5,000). Last line `{"next": seq, "more": bool}`. | `Authorization: Bearer {ADMIN_TOKEN}` |
| `GET /api/v1/admin/installs` | JSON list of installs: id, firstDay, lastDay, days (distinct upload days), uploads, status. | Bearer |
| `POST /api/v1/admin/installs/{install}/status` | `{"status": "ok" \| "held" \| "banned"}` | Bearer |
| `GET /api/health` | `{"ok": true, "schema": 1}` | none |

## 2. Database (D1)

```sql
CREATE TABLE installs (
  id            TEXT PRIMARY KEY,           -- 32 hex
  secret_hash   TEXT NOT NULL,              -- hex SHA-256 of the secret
  first_day     TEXT NOT NULL,
  last_day      TEXT NOT NULL,
  days          INTEGER NOT NULL DEFAULT 1, -- distinct UTC days with an upload
  uploads       INTEGER NOT NULL DEFAULT 0,
  status        TEXT NOT NULL DEFAULT 'ok'  -- ok | held | banned | deleted
);

CREATE TABLE records (
  seq           INTEGER PRIMARY KEY AUTOINCREMENT,
  id            TEXT NOT NULL UNIQUE,       -- the record's own id
  kind          TEXT NOT NULL,              -- stretch | mapStat
  install_id    TEXT NOT NULL,
  received_day  TEXT NOT NULL,
  game_data     TEXT NOT NULL,
  tracker       TEXT NOT NULL,
  job           TEXT,
  day           TEXT NOT NULL,
  map           TEXT NOT NULL,
  level_band    INTEGER,
  party         TEXT NOT NULL,
  body          TEXT NOT NULL               -- the record as received, compact JSON
);

CREATE TABLE limits (
  key           TEXT PRIMARY KEY,           -- 'i:{install}:{day}' or 'ip:{hash}:{day}'
  count         INTEGER NOT NULL
);

CREATE TABLE salts (day TEXT PRIMARY KEY, salt TEXT NOT NULL);
```

No other index: every index is extra rows written. The aggregator reads by `seq`, which is the primary key. Old `limits` and
`salts` rows (other days) are deleted by the Worker's daily cron.

## 3. Export line

One JSON object per line, from `GET /api/v1/admin/export`, and the format of `--from-file` for the aggregator:

```json
{"seq": 812, "kind": "stretch", "install": "3f1c…", "installDays": 4, "installStatus": "ok", "receivedDay": "2026-12-29", "gameData": "3.1", "tracker": "0.5.0", "job": "spearman", "record": { …the stretch or mapStat as uploaded… }}
```

## 4. Static files (`/data/v1/`)

Made by the aggregator; read by the website and (only `drop-rates.json`) by the app. Every file starts with
`"generatedAt"` (ISO time, UTC) and `"gameData"`. Only cells that pass the threshold appear (standard: 3+ players,
2+ days; the values used are in `meta.json`, section 4.1); the website says "not enough data yet" for the rest. Numbers are rounded for display already where noted, so files stay small.

Rules the aggregator applies (the why: plan, section 5):

The rules below are the **standard** profile. For a pool of a few friends they would hide almost everything, so the
aggregator has a **small** profile too (`--profile small`, section 4.9); `meta.json` says which values were used.

- **One install's weight**: at most 25% of a cell's hours and of a monster's kills, but never less than an equal share
  (1 ÷ the number of players), so with fewer than 4 players nobody is cut.
- **Drop outliers**: per player and item, a Poisson upper-tail test of the player's pickups against what everyone's rates
  expect from their kills; held when p < 0.001 ÷ the number of items tested for that player (Bonferroni) and the pickups
  are at least twice the expected.
- **Drop rates**: `DropRates.Build` (expectation–maximisation where monsters share a map) over solo stretches with
  `expMultiplier` 1, **without** the v83 drop table: rates come from the data alone. EXP-event stretches are left out of
  drop rates too. A drop whose 95% range reaches 0 is not published.
- **EXP/h** includes EXP worked out from the bar's percentage (`expApproximate: true`, levels 57+); a row says so when
  more than half of its hours are such (`expApproximate` in 4.2 and 4.3).

### 4.1 `meta.json`

```json
{
  "generatedAt": "2026-12-30T04:00:00Z",
  "gameData": "3.1",
  "schema": 1,
  "licence": "CC BY 4.0",
  "profile": "standard",
  "minPlayers": 3,
  "minDays": 2,
  "thinPlayers": 5,
  "newInstallDays": 2,
  "holdOutliers": true,
  "maxShare": 0.25,
  "totals": { "players": 412, "hours": 5120.5, "kills": 3120000, "stretches": 30122, "days": 30 },
  "levelBands": [0, 5, 10, 15, 20, 25, 30, 35, 40, 45, 50, 55, 60, 65, 70],
  "jobs": [ { "key": "spearman", "name": "Spearman", "group": "warriors", "tier": 2 } ],
  "groups": [ { "key": "warriors", "name": "Warriors" } ],
  "expTable": [15, 34, 57, 92, 135, 372, 560, 840, 1242, 1716]
}
```

`levelBands` and `jobs` list only what has data. `tier`: 0 beginner, 1 first job, 2 second, 3 third.

`expTable`: the EXP each level needs to reach the next, as far as it is known (Core's `ExpTable`, from NiaDB's table;
levels 1–99 today): `expTable[0]` is level 1 → 2, `expTable[i]` is level `i + 1` → `i + 2`. The website's leveling route
divides these by EXP an hour (`training.json`) to give hours per level. Added 2026-12-30; a reader must treat a missing
`expTable` as "no route".

The rules the files were made with (section 4.9): `profile` (`"standard"`, `"small"`, or `"custom"` when single values were
changed), `minPlayers` and `minDays` (the threshold), `thinPlayers` (a number resting on fewer players is shown greyed as
thin), `newInstallDays` (an install counts from this many upload days), `holdOutliers` (false: outliers are only listed for
review, not left out), `maxShare` (one install's most share of a cell, null when there is no cap). The website reads these
rather than assuming them. Files made before these fields existed lack them: read them as the standard values.

### 4.2 `training.json`: the training table

```json
{
  "generatedAt": "…", "gameData": "3.1",
  "maps": {
    "forest-up-north-ix": { "name": "Forest Up North IX", "street": "Victoria Road", "monsters": ["curse-eye"] }
  },
  "rows": [
    {
      "map": "forest-up-north-ix",
      "levelBand": 35,
      "job": "all",
      "party": "solo",
      "players": 7,
      "days": 12,
      "hours": 31.2,
      "expPerHour":    { "median": 152000, "low": 120000, "high": 180000 },
      "expApproximate": false,
      "killsPerHour":  { "median": 820,    "low": 700,    "high": 910 },
      "mesosPerHour":  { "median": 24000,  "low": 18000,  "high": 30000 },
      "profitPerHour": { "median": 38000,  "low": 30000,  "high": 45000 },
      "potionCostPerHour": { "median": 4000, "low": 2500, "high": 6000 }
    }
  ]
}
```

- `job`: `"all"`, a group key (`"warriors"`) or a job key (`"spearman"`). A row exists for each that passes the threshold.
- `median`/`low`/`high`: the median and 25th/75th percentile **across players** of each player's own rate in the cell
  (plan, section 5). Rounded to 3 significant figures.
- `profitPerHour` = mesos + items at NPC value − potion cost, per hour.
- EXP rows leave out records with `expMultiplier` ≠ 1 or null; `expPerHour` is null when fewer than 3 players are behind it.
- `expApproximate`: true when more than half of the hours behind `expPerHour` (after the 25% cap) had EXP from the bar's
  percentage (levels 57+, where the bar shows no number). Such EXP counts all the same; the website writes "≈" before it.

### 4.3 `maps/{key}.json`: one map

```json
{
  "generatedAt": "…", "gameData": "3.1",
  "key": "forest-up-north-ix", "name": "Forest Up North IX", "street": "Victoria Road", "ids": [101040001],
  "players": 9, "hours": 44.0,
  "monsters": [
    { "key": "curse-eye", "name": "Curse Eye", "id": 3230100, "level": 32, "hp": 600, "exp": 37, "killShare": 0.83 }
  ],
  "byLevel": [
    { "levelBand": 30, "players": 4, "hours": 12.5, "expPerHour": { "median": 120000, "low": 100000, "high": 135000 },
      "expApproximate": false,
      "killsPerHour": { "median": 760, "low": 690, "high": 840 }, "profitPerHour": { "median": 30000, "low": 25000, "high": 36000 },
      "potionCostPerHour": { "median": 1100, "low": 800, "high": 1500 } }
  ],
  "party": { "ratio": 1.4, "players": 6, "hours": 20.1, "levelBands": [30, 35] },
  "byJob": [
    { "job": "spearman", "players": 3, "hours": 9.1, "expPerHour": { "median": 160000, "low": 140000, "high": 175000 } }
  ],
  "drops": [
    { "item": "curse-eye-tail", "name": "Curse Eye Tail", "id": 4000017, "perHour": 230, "perKill": 0.28, "npcPrice": 20, "players": 6 }
  ]
}
```

`byLevel` is solo, all jobs; `expApproximate` as in 4.2. `potionCostPerHour` (added 2026-12-30): mesos of potions an hour at
NPC prices, as in 4.2. `byJob` is solo, all levels.

`party` (added 2026-12-30): how the EXP an hour in a party compares with solo here, or null. Per level band where both
the party and the solo cell (all jobs, 4.2) pass the threshold and have `expPerHour`, the party median ÷ the solo median;
`ratio` is the mean of those, weighted by the party cell's hours, 2 significant figures (1.4 = 40% more EXP an hour for
each player in a party). `players`: distinct players behind those party cells; `hours`: their hours; `levelBands`: the
bands compared. `killShare`: the monster's share of the kills seen on this map
(monsters the game data spawns here but nobody killed have `killShare: 0`). `level`/`hp`/`exp`/`id` from maplestory.io;
null when not found.

### 4.4 `monsters.json`: the monster list

```json
{
  "generatedAt": "…", "gameData": "3.1",
  "monsters": [
    { "key": "curse-eye", "name": "Curse Eye", "id": 3230100, "level": 32, "hp": 600, "exp": 37,
      "kills": 41200, "players": 18, "maps": ["forest-up-north-ix"],
      "topDrops": [ { "item": "curse-eye-tail", "name": "Curse Eye Tail", "oneIn": 3.6 } ] }
  ]
}
```

`topDrops`: up to 3, items only (not mesos), most frequent first.

### 4.5 `monsters/{key}.json`: one monster

```json
{
  "generatedAt": "…", "gameData": "3.1",
  "key": "curse-eye", "name": "Curse Eye", "id": 3230100, "level": 32, "hp": 600, "exp": 37,
  "kills": 41200, "players": 18, "fullLoot": true,
  "mesos": { "oneIn": 1.6, "average": 48, "perKill": 30 },
  "valuePerKill": 41,
  "drops": [
    { "item": "curse-eye-tail", "name": "Curse Eye Tail", "id": 4000017,
      "oneIn": 3.6, "low": 3.4, "high": 3.9, "drops": 11400, "players": 17, "shared": false, "npcPrice": 20, "averageQuantity": 1.0 }
  ],
  "maps": [ { "map": "forest-up-north-ix", "name": "Forest Up North IX", "killShare": 0.62 } ]
}
```

- `oneIn` = 1 / rate (rate = pickups per kill read, as `DropRates`), 2 significant figures; `low`/`high` are the **95% range
  in the same "1 in N" form** (`low` is the more frequent end, the smaller number).
- `fullLoot`: true when only full-loot stretches were used; false means "rates of what was picked up" (shown as ≈).
- `shared`: some drops may have come from another monster in the same stretches (wider range).
- `valuePerKill`: mesos per kill + Σ rate × quantity × NPC price, rounded.
- `maps.killShare`: share of this monster's kills seen on each map.

### 4.6 `items.json`: the item list

```json
{
  "generatedAt": "…", "gameData": "3.1",
  "items": [
    { "key": "curse-eye-tail", "name": "Curse Eye Tail", "id": 4000017, "category": "Etc", "npcPrice": 20,
      "monsters": 1, "bestOneIn": 3.6 }
  ]
}
```

`category`: maplestory.io's `typeInfo.overallCategory` (`Equip`, `Use`, `Setup`, `Etc`), null when not found.

### 4.7 `items/{key}.json`: where to get one item

```json
{
  "generatedAt": "…", "gameData": "3.1",
  "key": "curse-eye-tail", "name": "Curse Eye Tail", "id": 4000017, "category": "Etc", "npcPrice": 20,
  "monsters": [
    { "monster": "curse-eye", "name": "Curse Eye", "id": 3230100, "level": 32, "oneIn": 3.6, "low": 3.4, "high": 3.9, "kills": 41200, "players": 17 }
  ],
  "maps": [
    { "map": "forest-up-north-ix", "name": "Forest Up North IX", "perHour": 230, "players": 6, "hours": 31.2 }
  ]
}
```

`monsters` most frequent first; their `id` is the maplestory.io mob id (as on the monster's own page, for its icon), null
when not found; `maps` by `perHour` (pickups per hour of solo play there, all levels), highest first.

### 4.8 `drop-rates.json`: for the app

Compact, names as the tracker writes them, rates as fractions:

```json
{
  "generatedAt": "…", "gameData": "3.1",
  "monsters": {
    "Curse Eye": { "kills": 41200, "players": 12, "fullLoot": true, "drops": [ ["Curse Eye Tail", 0.278, 0.256, 0.294], ["Mesos", 0.62, 0.61, 0.63] ] }
  }
}
```

Each drop: `[item, rate, low, high]`, rates per kill read.

Added 2026-12-30 (the app shows them beside the player's own rates; readers must accept files without them):

- `players`: how many players' kills the monster's rates rest on (as `players` in 4.5).
- `fullLoot`: as in 4.5: `false` when there weren't enough full-loot stretches and all solo stretches were used, so the
  rates are of what was picked up (the app writes "≈").

### 4.9 Rule profiles

`MapleTracker.Aggregate run --profile standard|small`, and single values on top of the profile:

| Setting | Option | standard | small |
|---|---|---|---|
| Players a number needs | `--min-players` | 3 | 1 |
| Days a number needs | `--min-days` | 2 | 1 |
| Below this many players a number is greyed "thin" | `--thin-players` | 5 | 2 |
| An install counts from its Nth upload day | `--new-install-days` | 2 | 1 (at once) |
| Outliers held and left out | `--outliers on\|off` | on | off: still tested and listed in `held.json` as a warning, but counted |
| One install's share of a cell capped at 25% | `--cap on\|off` | on | off |

`small` is for a pool of a few friends who trust each other: every number shows, even one player's, and the website
says what it rests on ("1 player · 3 h", greyed). The EXP outlier test always needs 3 other players, whatever
`--min-players` says. Installs an admin set to `held` or `banned` are left out in both profiles.

## 5. Dummy data

`MapleTracker.Aggregate dummy` writes, into its `--out` folder:

- `contributions.ndjson`: one upload body (section 1) per line, plus a `"_secret"` field the seeder moves to the header
  and removes;
- `truth.json`: the hidden rates and EXP/h it drew from: `{ "drops": { "Curse Eye": { "Curse Eye Tail": 0.28 } }, "expPerHour": { "forest-up-north-ix|35|spearman": 150000 } }`.

`MapleTracker.Aggregate seed --to http://localhost:8787 --file contributions.ndjson` posts them (gzip). The dummy set must
include, on purpose: duplicates (sent twice), a few records the server must refuse (pickups beyond kills, unknown field),
one cheating install (rates 10× everyone else's), one install with only one day, party and event (`expMultiplier` 2)
records, records with `job: null`, and one unknown monster name. Each case is listed in `truth.json` under `"cases"`, so
the server's and the aggregator's tests can check them.

## 6. Website fixture

A hand-made set following section 4 lives in `web/fixture/` (`data/v1/` and placeholder `img/`): ~8 maps, ~8 monsters,
~20 items, levels 10–55 (55 with approximate EXP), 9 jobs, with `expTable`, map `party` summaries and potion costs. `npm run fixture` in `web/` writes it and copies it into
`web/public/`, which the site serves and git ignores: the aggregator's output (dummy or real, with maplestory.io art) goes
there too and is never committed. A `.fixture` file marks the copied folders; the aggregator replaces such a folder whole.

## 7. Jobs

Keys and the names as the status bar writes them (the line above the character's name, right of the level boxes). The class
reader matches what it reads against **Name** and the **Also read as** spellings; text that matches none gives `null`, never
a guess. Seen on real frames (2026-12-30): **Swordsman**, **Fighter**. The rest follow Classic-era naming and are to be
confirmed as players reach them; the first-job names in particular (Archer/Bowman, Rogue/Thief) are uncertain, which is why
both spellings are accepted.

| Key | Name | Also read as | Group | Tier |
|---|---|---|---|---|
| `beginner` | Beginner | | — | 0 |
| `swordsman` | Swordsman | Swordman, Warrior | warriors | 1 |
| `fighter` | Fighter | | warriors | 2 |
| `page` | Page | | warriors | 2 |
| `spearman` | Spearman | | warriors | 2 |
| `crusader` | Crusader | | warriors | 3 |
| `white-knight` | White Knight | | warriors | 3 |
| `dragon-knight` | Dragon Knight | | warriors | 3 |
| `magician` | Magician | | magicians | 1 |
| `fp-wizard` | Wizard (Fire,Poison) | Wizard (F/P) | magicians | 2 |
| `il-wizard` | Wizard (Ice,Lightning) | Wizard (I/L) | magicians | 2 |
| `cleric` | Cleric | | magicians | 2 |
| `fp-mage` | Mage (Fire,Poison) | Mage (F/P) | magicians | 3 |
| `il-mage` | Mage (Ice,Lightning) | Mage (I/L) | magicians | 3 |
| `priest` | Priest | | magicians | 3 |
| `archer` | Archer | Bowman | bowmen | 1 |
| `hunter` | Hunter | | bowmen | 2 |
| `crossbowman` | Crossbowman | | bowmen | 2 |
| `ranger` | Ranger | | bowmen | 3 |
| `sniper` | Sniper | | bowmen | 3 |
| `rogue` | Rogue | Thief | thieves | 1 |
| `assassin` | Assassin | | thieves | 2 |
| `bandit` | Bandit | | thieves | 2 |
| `hermit` | Hermit | | thieves | 3 |
| `chief-bandit` | Chief Bandit | | thieves | 3 |
| `pirate` | Pirate | | pirates | 1 |
| `brawler` | Brawler | | pirates | 2 |
| `gunslinger` | Gunslinger | | pirates | 2 |
| `marauder` | Marauder | | pirates | 3 |
| `outlaw` | Outlaw | | pirates | 3 |

Groups: `warriors` Warriors, `magicians` Magicians, `bowmen` Bowmen, `thieves` Thieves, `pirates` Pirates. Pirates only if
Classic World has them; the dummy data leaves them out.
