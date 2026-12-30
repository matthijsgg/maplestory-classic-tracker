# Shared data: plan

Players who opt in send what their tracker counted (kills, pickups, EXP, mesos per map) to one database. Everyone gets back
totals: drop rates per monster, the best maps to train at by level and class, and more, on a public website and in the app.

This plan replaces the design part of [tasks/06-drop-sharing.md](tasks/06-drop-sharing.md) and keeps its rules. The exact data
shapes are in [shared-data/CONTRACT.md](shared-data/CONTRACT.md): every layer builds against that file.

Status (2026-12-30): **phase 2 ready; the first deploy waits on the owner** ([shared-data/DEPLOY.md](shared-data/DEPLOY.md)).
The Cloudflare account exists (Worker `stats`, https://stats.maple-tracker.workers.dev, D1 `maple-tracker-stats`), the
daily workflow is in place and inert until its repository variable is set, and the app's launch change is a listed step.

Before that: **phase 1 done on localhost.** The Worker, aggregator, website, app client and job reader are merged on
`claude/shared-data` and run end to end on this PC ([shared-data/LOCAL-RUN.md](shared-data/LOCAL-RUN.md)): dummy uploads
seeded into the local Worker give the same totals as the aggregator's own server rules, and the site serves them with real
icons. Nothing is deployed; a Release build sends nothing (`PoolEndpoint.Host` is null).

---

## 1. Decisions

| # | Question | Decision | By |
|---|---|---|---|
| 1 | Whose pool? | **Our own** (Cloudflare Worker + D1). Leafline can be offered our totals later. | owner, 2026-12-30 |
| 2 | How does the tracker know the class? | **Read from the screen**: the status bar shows it above the character's name (seen: "Fighter", "Swordsman"), so no stat window is needed. Each read is bound to the name in the same frame; an upload carries the job of the session's character, `null` when not read (then it counts only under "all classes"). | owner |
| 3 | Licence of the shared totals | **CC BY 4.0**, shown before opting in. | owner |
| 4 | Website | **Angular** (newest stable: 22.3), public at a URL. | owner |
| 5 | Database | **Cloudflare D1** on the Workers Free plan (section 6). | research, see 6 |
| 6 | Opt-in | Off by default, asked once, with a preview of the exact bytes (from task 06). | task 06 |
| 7 | Where totals are computed | A **.NET tool** (`tools/MapleTracker.Aggregate`) reusing `DropRates.cs`, run daily by GitHub Actions. | plan |
| 8 | How totals reach people | **Static JSON files** deployed with the website. A page view never touches the database. | plan |
| 9 | Does the app's download need the opt-in? | **No.** Every player gets the totals once a host exists; uploading stays opt-in. Until then Debug/localhost only. | owner, 2026-12-30 |

### Questions still open (none blocks building against the dummy data)

1. **Cloudflare account**: made 2026-12-30. Worker `stats` → https://stats.maple-tracker.workers.dev; D1
   `maple-tracker-stats`. The site stays public. First pool: the owner and one or two friends (`small` rules, §5).
2. **Icons**: decided 2026-12-30: **the site may show monster and item art.** The aggregator fetches each icon once per game
   build and serves it from our own site (`/img/mob/{id}.png`, `/img/item/{id}.png`), so players never load maplestory.io.
3. **Job names** beyond Swordsman and Fighter are to be confirmed on real frames as players reach them (contract §7).
4. **Who reviews held data** (a player whose numbers are far from everyone else's)? The owner, with
   `MapleTracker.Aggregate review` ([DEPLOY.md](shared-data/DEPLOY.md), "Held installs").
5. **Is the repository public?** GitHub Actions is free without limits for public repositories; a private one gets
   2,000 minutes a month, still plenty for a daily run of a few minutes.

---

## 2. What players want to see

Ordered by how much it helps a player decide what to do next. "Ours" means our shared data; "io" means maplestory.io game
data (monster level, HP and EXP, map spawns, NPC sell prices); "app" means only the player's own app can show it.

### Phase 1: on the website at launch

| Page | The one question it answers | Data |
|---|---|---|
| **Training maps** | "Where do I get the most EXP an hour at my level, as my class?" Ranked maps, filtered by level band, class, solo/party. | ours + io (map names, streets, monsters) |
| **Map** | "What is this map like?" EXP/h by level, kills/h, mesos/h, profit/h, its monsters, and what drops there per hour. | ours + io |
| **Monster** | "What does it drop, and how often?" Drop table with "1 in N" and its range, mesos per kill, value per kill. | ours + io (level, HP, EXP, NPC prices) |
| **Item** | "Where do I farm this?" Monsters ranked by rate, maps ranked by drops an hour. | ours + io |
| **About** | What is collected, the licence, how to opt in or delete. | |

### Phase 2: needs more data or a second reader

| Feature | Question | Data | Status |
|---|---|---|---|
| **Leveling route** | "Which maps, in which order, from my level to 70, and how long?" Best map per level band, hours per level from the EXP table. | ours + EXP table | **Built** 2026-12-30: `/route`, computed in the browser from `training.json` and `meta.expTable`. |
| **Meso farming** | "Where do I make the most mesos an hour (net of potions)?" Same table as training, sorted by profit. | ours + io (NPC prices) | Built in phase 1 as the training table's "Rank by: Profit". |
| **Potion cost** | "How much do I burn on potions here?" Potion cost per hour by map and class. | ours | **Built** 2026-12-30, small: on each map's facts line (lowest–highest over its levels) and in its table view; by class not shown. |
| **Party vs solo** | "Is it worth partying here?" EXP/h solo vs in a party, per map. | ours | **Built** 2026-12-30, small: one line on the map page ("In a party: 1.4× the EXP an hour of solo here"). |
| **Potion value** | "Which potion heals the most per meso?" HP/MP per meso at NPC prices. | io only | Not yet. |
| **EXP per HP** | "Which monster at my level gives the most EXP for its HP?" Explains the training table; useful where we have little data. | io only | **Built** 2026-12-30: sort "EXP for its HP" and "Near my level (±5)" on `/monsters`. |
| **Event check** | "Is an EXP event on right now?" Share of today's uploads with a multiplier above 1. | ours | Not yet. |

### In the app (uses the shared totals, adds what only the player has)

Built 2026-12-30 (Debug against the local Worker; [shared-data/APP-CLIENT.md](shared-data/APP-CLIENT.md), "Downloading the
totals"):

- **Better drop names and expectations** (built): items everyone gets from the map's monsters, with 1,000+ kills and a range
  not reaching 0, are expected there like learned drops, so uncertain readings may resolve to them. Same game data build
  only; never over a clear reading. The v83 `DropTable` stays as it is.
- **Drop rates beside yours** (built): the Drop rates card shows "Everyone: 1 in 3.6" per item (≈ when not from full-loot
  play), the player count, and items only others got.
- **"You vs everyone"** (built): one line on the Maps tab for the map you're on: everyone's median EXP/h at your level band
  as your class (else its branch, else all classes) next to yours, the 25–75% range on hover.
- **FM value per hour** (not built): the shared drops per hour times the player's own Cozy Markets prices. The key stays on the
  player's PC (Cozy Markets' rules), so the website can only show NPC values.

### What we leave out on purpose

- Anything about who played: names, guilds, world, exact time of day, exact level (bands of 5 only).
- Map crowding by hour: it would describe other players' habits, and needs exact times.
- Rates for any cell with fewer than 3 players or only one day of data (section 5).

---

## 3. Architecture

```
 Player's PC                         Cloudflare (free)                          GitHub Actions (daily)
 ┌──────────────────┐  POST, gzip   ┌──────────────────────────────┐            ┌──────────────────────────┐
 │ MapleTracker     │ ────────────▶ │ Worker  /api/v1/contributions│            │ MapleTracker.Aggregate   │
 │  opt-in, preview │   once per    │   checks every field         │  export    │  DropRates.cs (EM)       │
 │  queue on disk   │   session     │   ─▶ D1 (SQLite): raw records│ ─────────▶ │  EXP/h medians per cell  │
 │                  │               │                              │  (token)   │  + maplestory.io joins   │
 │                  │  GET, ETag    │ Static assets (same Worker)  │            │  ─▶ JSON files           │
 │  shared rates  ◀─┼────────────── │   Angular site + /data/v1/*  │ ◀───────── │  ─▶ build site, deploy   │
 └──────────────────┘   once a day  └──────────────────────────────┘   deploy   └──────────────────────────┘
                                          ▲  browsers: static files only
```

One host serves the website, the data files and the upload API. The app's allow-list grows by **exactly one host**, with
one POST path, one DELETE path and one GET path.

### Layers and where they live

| Layer | Folder | Language | Built by |
|---|---|---|---|
| Contract (shapes, rules) | `docs/shared-data/` | | this plan |
| Ingest API + database | `server/` | TypeScript, Cloudflare Worker, D1 | agent A |
| Dummy data + aggregation | `tools/MapleTracker.Aggregate/` | C# (.NET 10), reuses Core | agent B |
| Website | `web/` | Angular 22 | agent C |
| App: opt-in, preview, queue, upload | `src/MapleTracker.Core/Sharing/Pool/`, `Network/`, App settings page | C# | agent D |
| App: class reader | `src/MapleTracker.Vision/Readers/` | C# | agent E |
| Deploy pipeline | `.github/workflows/` | YAML | after the owner's Cloudflare account |

---

## 4. Data shape

Principles:

1. **Counts, never rates.** Raw counts can be added up across any number of players and re-divided. `DropStretch` already
   does this; we reuse it unchanged (task 06: "don't make a second format").
2. **Each record stands alone and has a fixed random ID.** Sending twice counts once (`INSERT OR IGNORE`).
3. **Everything that decides whether two records may be compared travels with them**: game data build, tracker version,
   party or solo, EXP event multiplier, full loot. Totals are only ever made inside one game data build.
4. **Names, not IDs, from the client.** The tracker knows the names it reads; the aggregator joins them to maplestory.io IDs.
   Map names repeat in the game data (three "Mushroom Town"s), so maps are keyed by name.
5. **Nothing about the person.** A random install ID (not derived from the PC or character) lets the server cap one
   player's weight and delete on request. Level is sent as a band of 5. The day, never the time.

Two record kinds go up (full field lists in the contract):

- **stretch**: a `DropStretch` (10 minutes on one map: kills per monster, pickups per item, mesos). Source of drop rates.
- **mapStat**: a `SessionMapRecord` cut down (one map at one level band in one session: minutes, EXP, kills, mesos, NPC
  value of items, potion cost). Source of EXP/h, kills/h, mesos/h, profit/h.

Both carry the contribution's `job` (null until the class reader exists).

### Database (D1)

Three tables, kept small because the free plan counts rows written:

- `installs`: install ID, hash of its secret, first and last day, number of uploads, status (ok / held / banned).
- `records`: one row per stretch or mapStat. Indexed columns for what the aggregator filters on, and the rest as compact
  JSON in `body`. A sequence number is the export cursor.
- `limits`: upload counts per install and per daily-salted hash of the IP. The IP itself is never stored.

### Static files (what the website and the app download)

Under `/data/v1/`: `meta.json`, `training.json`, `maps/{key}.json`, `monsters.json`, `monsters/{key}.json`,
`items.json`, `items/{key}.json`, and `drop-rates.json` for the app. Each page loads one or two small files.

---

## 5. Turning counts into numbers people can trust

- **Drop rates**: `DropRates.Build` over all players' solo stretches of one game build, **without** the v83 drop table
  (the rates come from the data alone), EXP-event stretches (`expMultiplier` ≠ 1) left out. Only `fullLoot` stretches
  when there are enough; otherwise all solo stretches, marked "≈ picked up, not dropped". Shown as "1 in N" with the 95%
  range; a drop whose range reaches 0 is not published (on a map with several monsters, the others may explain it).
- **EXP/h per cell** (map × level band × class × solo/party, events left out): first each player's own EXP/h
  (their EXP ÷ their hours in that cell), then the **median across players**, with the 25th–75th percentile as the range.
  A median of players means one player who AFKs, or plays for 100 hours, doesn't move the number. EXP worked out from the
  bar's percentage (levels 57+, where the bar shows no number) counts too; a cell where it is more than half of the hours
  is marked and shown with "≈".
- **Publishing threshold**: a cell, a drop rate or an item shows only with **3 or more players and 2 or more days**.
  Below that the site says "not enough data yet". (The repo rule: never show a guess as a fact; "≈" where unsure.)
- **One player's weight**: at most 25% of a cell's hours or kills count from one install, but never less than an equal
  share (1 ÷ players: with fewer than 4 players 25% each can't be reached); the rest is left out.
- **Outliers**: a player whose drop counts are far outside what the others' rate allows (Poisson test per player, at
  p < 0.001 ÷ the number of items tested for that player, Bonferroni) or whose EXP/h is over 3× the cell's median is held
  for review and left out meanwhile.
- **New installs**: an install counts from its second day of uploads, so a burst of fresh fake installs does nothing at once.
- **Names**: kills, items and maps must exist in the game data build, else the record is left out (and counted, so a
  reader bug shows up).
- **Small pools** (decided 2026-12-30): the first live pool is the owner and one or two friends, for the fun of it. With
  the rules above almost nothing would ever show, so they are settings of the aggregator, with the values above as the
  **standard** profile and a **small** profile for friends: a number shows with 1 player on 1 day, an install counts at
  once, outliers are listed for review but not left out, and there is no 25% cap. A number resting on fewer than 2
  players is greyed as thin, and every number still says what it rests on ("1 player · 3 h"). `meta.json` carries the
  values used, and the website reads them from there (contract §4.9). The daily workflow takes the profile from the
  repository variable `SHARED_DATA_PROFILE`; switching to the standard rules later is changing that variable.

---

## 6. Database: research and choice

Need: free, in the cloud, no hardware, no idle pause, a few thousand small writes a day, and an HTTPS endpoint the app can
reach.

| Option | Free plan | For us |
|---|---|---|
| **Cloudflare D1 + Workers** | 5 GB storage (500 MB per database), 5 M rows read and 100 k rows written per day; Workers 100 k requests/day; static files unlimited and free | **Chosen.** API, database and website on one host. Local dev is plain SQLite (`wrangler dev`). Never pauses. Leafline runs the same for the same job. |
| Supabase (Postgres) | 500 MB, 5 GB egress, 2 projects | Pauses after a week without activity; the API is its own host anyway. |
| Neon (Postgres) | 1 GB per project, 100 compute-hours a month | Needs a separate API host (a Worker or Vercel); more moving parts. |
| Turso (SQLite) | ~5 GB, 500 M rows read a month | Fine database, but we'd still need an API host. |
| Firebase / MongoDB Atlas | Generous | Proprietary query model, harder to aggregate in C#. |

Since 2026-09-01 D1 queries on the free plan **fail** once a day's limit is reached (reset 00:00 UTC), so the budget below
matters.

### Budget at 500 players, one 2-hour session a day each

| Resource | Use | Free limit |
|---|---|---|
| Upload requests | 500 a day | 100,000 a day |
| Rows written | ~14 records × 2 (row + unique index) + 3 = ~31 per upload → **~16 k a day** | 100,000 a day |
| Storage | ~400 B per record → ~3 MB a day → **500 MB in ~6 months** | 500 MB per database |
| Rows read | daily full export, ~1.3 M after 6 months | 5,000,000 a day |
| Website and data files | static assets | unlimited |
| Worker CPU per upload | gzip + JSON parse of ≤ 64 KB, ~2–5 ms | 10 ms |

Before the 500 MB mark: move records older than 90 days to an R2 file per month (gzip NDJSON, R2 free: 10 GB), and make the
export incremental. At ~3,000 daily players, Workers Paid ($5 a month) raises every limit by 100× or more.

---

## 7. Uploading and downloading, with as little as possible

### The app

- **Off until switched on.** The question comes once, after the first session that would have something to send, beside a
  preview of exactly that upload. Turning it off stops at once; "Delete what I shared" sends one DELETE.
- **When**: once, after a session is saved (reset or exit), never while playing. Built from `sessions.jsonl` lines, so a
  crashed session is sent when it is recovered.
- **How**: one gzipped JSON POST (~1–3 KB). At most 64 KB; larger sessions go in several.
- **Queue**: built uploads wait as files in the data folder; failures are retried at the next session start with backoff,
  and given up after 30 days. A body is built once and never rebuilt, so what was previewed is what is sent.
- **Download**: `drop-rates.json` and `training.json` at most once a day, with `If-None-Match`, so usually a bodiless 304.
  **No opt-in needed** (owner, 2026-12-30): it sends nothing about the player; switching sharing off stops uploads only.
  Until a host exists, Debug/localhost only.
- **Separate client**: `PoolClient` in `Core/Network`, one host, three fixed paths, HTTPS only, size-capped.
  `GatedHttpClient` stays GET-only. The network tests grow by exactly this.
- **Field whitelist**: the body is built from an explicit list of fields, and a test fails when `DropStretch` or
  `SessionMapRecord` gets a field that isn't on the list (so nothing new leaks out by accident).

### The server

- Validates every field itself (the contract lists the rules), refuses unknown fields, rate-limits per install and per
  daily-salted IP hash, and writes rows. Nothing else happens on upload: no aggregation, no reads beyond the install row.
- Totals are computed once a day, outside Cloudflare (GitHub Actions), so the Worker stays within 10 ms.

### The website

- Static files only. Angular, lazy-loaded pages, one or two data files per page (5–50 KB gzipped), cached by the CDN
  and the browser for an hour, with a `generatedAt` stamp on every page.

---

## 8. The website: rules for every page

Readable first, then few things on a page.

1. **One question per page**, written as the page's title in the player's words ("Where should I train?").
2. **At most one chart and one table per page**, and **at most three filters**. Anything else goes on its own page, a
   click away.
3. **Plain units**: "1 in 25" not "4%"; "152k EXP/h"; "≈" when uncertain; never more digits than the data supports.
4. **Every number shows how much data it rests on** ("7 players, 31 h"). Thin data is greyed, not hidden silently.
5. **Ranges, not just averages**: medians with a light 25–75% band; drop rates with their 95% range.
6. **Filters live in the URL** (`/training?level=35&job=spearman`), so a link shares the exact view.
7. **The same chart types everywhere**: horizontal bars with a range for rankings, dots with a range over level bands.
   No pies, no 3-D, no dual axes. Colours follow the dataviz skill's palette and work in light and dark mode.
8. **Fast**: initial download under 300 KB; works on a phone.

Page list and layouts: section 2, Phase 1. Navigation: Training · Route · Monsters · Items · About, with a search box for
monsters, items and maps.

---

## 9. Building it now, without a real database

Every layer runs locally against the contract:

1. **Dummy data** (`MapleTracker.Aggregate dummy`): 80 fake installs over 30 days, real map/monster/item names from the
   maplestory.io MCW cache on this PC, kills and EXP from the real monster stats, drops from a hidden "true" rate table
   written next to it (`truth.json`), so the aggregator can be checked: the rates it finds must cover the true ones.
2. **Local server**: `wrangler dev` runs the Worker with D1 as a local SQLite file. `MapleTracker.Aggregate seed` posts the
   dummy uploads to it.
3. **Aggregate**: `MapleTracker.Aggregate run --from http://localhost:8787` (or `--from-file` an export) writes
   `web/public/data/v1/`.
4. **Website**: `npm run build`, then `npm run site` in `server/` serves it from the Worker at http://localhost:8787 (or `ng serve`
   alone). Without step 3 it uses the hand-made fixture (`web/fixture/`, `npm run fixture`). All steps: `tools/run-local.ps1`.

Branches: each layer in its own worktree and branch off `claude/shared-data`; merged back there; one pull request to main
once the local pipeline runs end to end.

---

## 10. Phases

| Phase | What | Waits on |
|---|---|---|
| 0 | This plan and the contract | done |
| 1 | Layers A–E against the local stack and dummy data; end-to-end run | **done** 2026-12-30 (localhost) |
| 2 | Deploy: Cloudflare account, Worker + D1 + site live, daily GitHub Action, `AllowedHosts` + README promise updated, release with opt-in | **ready** 2026-12-30: account, Worker name and D1 made; workflow, `review` command, server headers and rule profiles built; waits on the owner's first deploy and GitHub settings ([DEPLOY.md](shared-data/DEPLOY.md)), then the app's release |
| 3 | App downloads shared drop rates and training (**built** on localhost 2026-12-30, live with phase 2); leveling route, party line, potion cost and EXP per HP (**built** on localhost 2026-12-30); meso farming is the training page's profit ranking | data volume |
| 4 | Archive to R2 and incremental export; offer totals to leafline (the review list for held installs is built: `MapleTracker.Aggregate review`) | data volume |

## 11. Risks

- **Nexon's rules.** Uploading what a screen reader saw is more visible than reading alone. The README's "use at your own
  risk" note gets a line about sharing; the data holds nothing that identifies a player.
- **Poisoned data**: section 5's rules, plus the tracker version in every record, so a version found to misread can be
  dropped from the totals after the fact.
- **Reader mistakes look like data**: names checked against the game data; per-version totals let a bad release be spotted
  as a step change.
- **Free plan changes**: D1 is plain SQLite and the totals are plain files; moving to Turso or Postgres is a day's work.
