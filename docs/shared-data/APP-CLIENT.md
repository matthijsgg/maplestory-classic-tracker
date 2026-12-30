# Shared data: the app's side

For developers. How the tracker builds, previews, queues and sends what it shares, and downloads everyone's totals back
([../SHARED-DATA-PLAN.md](../SHARED-DATA-PLAN.md), sections 4 and 7; the shapes are in [CONTRACT.md](CONTRACT.md), sections 1,
4.2 and 4.8).

**Status: not live.** `PoolEndpoint.Host` is `null`, so there is no client, the switch on the Sharing tab is disabled
("Sharing isn't live yet") and nothing is built, queued, sent or downloaded. The README's "It never uploads anything" still
holds. In Debug builds `MAPLETRACKER_POOL_DEV` points both at a local Worker.

## Files

| File | What |
|---|---|
| `Core/Network/PoolEndpoint.cs` | `Host` (the one host; `null` = not live). Debug builds only: `MAPLETRACKER_POOL_DEV` |
| `Core/Network/PoolClient.cs` | The only code that can POST or DELETE: `POST /api/v1/contributions`, `DELETE /api/v1/installs/{id}`. HTTPS, gzip, 256 KB / 64 KB caps, 20 s timeout, no redirects, no cookies. Also the one GET of everyone's totals: `GET /data/v1/{drop-rates.json,training.json}` (`GetDataAsync`, nothing else), 8 MB cap, no secret |
| `Core/Sharing/Pool/ContributionBuilder.cs` | `SessionRecord` → upload bodies, from an explicit field list |
| `Core/Sharing/Pool/PoolUpload.cs` | One body: its bytes, serialized once; `Pretty()` for the preview |
| `Core/Sharing/Pool/PoolQueue.cs` | Bodies waiting in `<data folder>/pool-queue/`, retries, `log.txt` |
| `Core/Sharing/Pool/PoolSharing.cs` | Opt-in, preview, the one-time question, enqueue, send, delete |
| `Core/Sharing/Pool/PoolSettings.cs` | `settings.json` → `Pool`: `Enabled`, `Asked`, `InstallId`, `ProtectedSecret`, `SessionKey`, `SentThrough` |
| `Core/Sharing/Totals/SharedTotals.cs` | Downloads and keeps everyone's totals: daily, ETag, cache, nothing without a host |
| `Core/Sharing/Totals/SharedDropRates.cs` | `drop-rates.json`: per monster, its kills, players, `fullLoot` and drops; `StrongDropsOf` for the vocabulary |
| `Core/Sharing/Totals/SharedTraining.cs` | `training.json`: `Compare(map, level, job)` for "You vs everyone" |
| `App/MainWindow.Sharing.cs` | The Sharing tab (and its "Everyone's totals" card) |
| `App/SharingQuestionWindow.cs` | The one-time question |
| `App/ApiKeyProtection.cs` | `PoolSecret`: the install secret, DPAPI-encrypted like the Cozy Markets key |

## How it works

- **Off by default.** While off nothing is built into the queue or sent. The only thing that happens is the one-time question
  (after the first saved session that has something to send, shown without taking the focus), built in memory.
- **Identity**: on first use, a random install id (32 hex), a secret (64 hex, `RandomNumberGenerator`, kept DPAPI-encrypted),
  and a session key (64 hex, never sent). Nothing is derived from the PC or a character. "Delete what I shared" forgets all
  three; sharing again starts with new ones.
- **What is built**: `DropData` stretches (level → band of 5, `Tracker`/`GameData` to the envelope, ids as
  `<session>-<index>`, the contract's form, not `DropStretch.Id`'s), and `ByMap` lines as mapStats (`<session>-m<index>`).
  Map lines go with `SessionRecord.GameData` (the build the session was saved with); lines from older versions have none,
  and then the stretches' build is used, and without either they aren't sent.
- **Map names**: saved as the minimap read them ("Dunoeon: Ant Tunnel I", "Victoria Road: The Rain-Forest East of He"); sent
  as the build's bare name (CONTRACT §0) by `GameMapNames.Canonical` (`GameDataStore.MapNameIndex`): the street split off
  (a misread one, or a missing colon, tolerated), a name equal by `MapNames.Key`, else the closest within one letter in six
  unless another is only one letter further and the closest needed a letter added or lost ("Ant Tunnel": I or II), the street telling equally close names apart, else for 8+ letters the one name
  a cut-off reading starts. Anything else, "Unknown map", and records of a build other than the loaded one are left out and
  counted: the preview says "2 stretches left out: map not recognised", the queue's log the same for later sessions. Until
  the game data has loaded nothing is built (sessions wait; the preview says it is loading); once it loads, sharing runs
  again. A map line's `party` and `expMultiplier` take the session's records whose reading names the same map.
- **Job**: the envelope's `job` is the job of the character the session belongs to: `book.Get(session.Character)?.Job`,
  looked up when the body is built (so a job confirmed after the session, by two agreeing reads, is used if the body isn't
  built yet; a built body is never rebuilt). Null when the session has no one character or the job isn't read. A session
  is one character's, so other characters' sessions are other bodies. The Sharing tab says which class goes with the
  preview. `party` per map comes from the
  session's solo/party EXP amounts on that map with `DropStretch.Party`'s rule; `expMultiplier` per map is the one all the
  session's stretches on that map had, else null. The session id is the one its stretches have, or else
  HMAC-SHA256(session key, start), so it never changes. Records the contract would refuse are left out, not changed.
  Bodies are split to stay within 60 stretches, 30 maps, 256 KB and 64 KB gzipped; a session with two game data builds
  gets one body per build.
- **The field list**: `ContributionBuilder.StretchFields`, `DropFields` and `MapFields` name every property of
  `DropStretch`, `DropCount` and `SessionMapRecord`, sent or not. A test fails when one of those records gets a property the
  lists don't mention.
- **Preview = what is sent**: switching on (on the tab or in the question) queues exactly the bodies shown. While on, the
  tab shows the queued bodies themselves.
- **When**: sessions saved since `SentThrough` are built at start-up and after a reset, then sent in the background.
  Exiting only queues (sent at the next start). Sessions older than 29 days are skipped.
- **Queue**: failures wait 15 minutes, doubling, at most a day (a 429's `Retry-After` when given); 400, 403 and 413 drop the
  body at once; anything waiting 30 days is dropped. Why goes to `pool-queue/log.txt` (status and the server's `error`, never
  the secret). Switching off deletes the queue and cancels a send under way.

## Downloading the totals

**Decision (owner, 2026-12-30): downloading needs no opt-in.** Once a host exists every player gets everyone's totals;
uploading stays opt-in. Until a real host exists it is Debug/localhost only (`MAPLETRACKER_POOL_DEV`), and a Release build
with `PoolEndpoint.Host` null has no `PoolClient`, so `SharedTotals` asks nothing and doesn't even read its cache.

The trade-off: a download is a GET of two public files that carries only the User-Agent (no install id, no secret, nothing
about the player), like the update check, but the host does see the PC's IP address once a day. In return a player who
doesn't share still gets better drop names and "You vs everyone", and the totals are CC BY public anyway. Requiring the
opt-in would have hidden the benefit from most players and tied two different things (giving and taking) to one switch. The
Sharing tab says that switching sharing off stops uploads only.

- **What**: `drop-rates.json` (CONTRACT §4.8) and `training.json` (§4.2), through `PoolClient.GetDataAsync`: the pool's one
  host, GET only, these two names only (`PoolClient.DataFiles`), `If-None-Match` with the copy's ETag, `Accept-Encoding`
  gzip/br, redirects not followed, 8 MB cap. Not through `GatedHttpClient`.
- **When**: at start, then the 5-minute timer that checks Cozy Markets asks `SharedTotals.RefreshAsync`, which only sends
  when a file was last checked a day ago or more (usually a bodiless 304). A failure waits an hour.
- **Kept**: `%LOCALAPPDATA%\maplestory-classic-tracker\cache\shared\{file}` with the host, ETag and check time. A copy from
  another host (a local Worker) is never used with this one. An answer that isn't a totals file keeps the old copy.
- **Better drop names** (`DropVocabulary.Expected` / `ExpectedNames`, `TrackerSession.SharedDrops`): for the monsters on the
  current map, items everyone's totals have with at least 1,000 kills of the monster (`SharedDropRates.MinKillsToExpect`) and a
  range not reaching 0 are expected there too, like learned drops, so uncertain readings may resolve to them. Only when the
  file's `gameData` is the loaded build (`DropVocabulary.Build`), only names that build has, never mesos. They only widen what
  an uncertain reading may be; a sure reading is never overruled, and the letters still decide between names.
- **Drop rates tab**: an "Everyone" column ("1 in 3.6", "≈ 1 in 3.6" when the file says `fullLoot: false`, the 95% range and
  player count on hover), rows for items only others got, and a line with the monster's kills, players and the totals' date.
- **Maps tab**: one line above the list for the map you're on: "Everyone at level 35–39 as Fighter: 152K EXP/h (typical),
  you: 140K", the 25–75% range and what it rests on in a tooltip. The job is the status bar character's
  (`CharacterBook.CurrentJob`); without a row for it, its group ("as Warriors"), else "(all classes)". Solo rows only. Yours
  is the Maps list's own EXP/h on that map in the same level band (10 minutes or more). Nothing when there is no row.
- **Map names**: the minimap gives "Region: Map"; the totals name maps without the region, so `Compare` also tries the name
  after it.

## Trying it against the local Worker (Debug builds only)

1. Start the Worker (`server/`, layer A, branch `claude/pool-server`): `npm install`, copy `.dev.vars.example` to
   `.dev.vars`, `npm run dev` (port 8787). Its dev settings accept development builds (`tracker: "0.0.0"`).
2. Run the app with a throwaway data folder and the override:
   ```powershell
   $env:MAPLETRACKER_DATA_DIR = "$env:TEMP\mct-pool-dev"
   $env:MAPLETRACKER_POOL_DEV = "http://localhost:8787"
   dotnet run --project src/MapleTracker.App
   ```
   Only `http(s)://localhost|127.0.0.1|[::1]:<port>` is accepted; anything else is ignored. Release builds don't contain
   the code that reads the variable (a test checks the source).
3. Play a session (or put a `sessions.jsonl` with `dropData` in the data folder), reset it, and answer the question or use the
   Sharing tab. Check the Worker's D1 and `pool-queue/log.txt`.

Checked on 2026-12-30 against that Worker (a small console program over `PoolSharing`, not the app's window): a preview queued
on opt-in, a 70-stretch session split in two, all three uploads accepted with nothing rejected, a resend counted as
duplicates, a wrong secret answered 403, and "Delete what I shared" answered 204.

The download, checked on 2026-12-30 (a console over `SharedTotals`, Debug, the Worker seeded with dummy data on port 8790):
both files 200 on the first run (35 monsters, 305 training rows), nothing sent on a second run the same day, both 304 a
pretended day later; `Compare("Dangerous Croko I", 42, "fighter")` gave the warriors' 142K, "Swamp: Dangerous Croko I" at 47
as a magician fell back to all classes; the vocabulary for that map's four monsters grew from 66 to 76 names. The same
console built Release sent nothing and read no cache.

## Seeing the windows

`tools/MapleTracker.UiShots` draws the Sharing tab (not live, off, on), the one-time question, the Maps tab's "You vs
everyone" line and drop rates with the Everyone column, and the characters' jobs, with made-up data, as PNG files:
`dotnet run --project tools/MapleTracker.UiShots -- <folder>`. See its README. Looked at on 2026-12-30: the drop rates'
Everyone column was cut off at the window's first width (now "You" and "Everyone" side by side, both "1 in 3.6"), and
"What is sent" didn't mention the class.

## Known gaps

- Records of a game data build other than the loaded one (a session from before a build change) are left out, as their
  maps can't be named: the older build's lists are removed from the cache when a new one loads.

## At deploy (phase 2)

The exact list, with the host (`stats.maple-tracker.workers.dev`), the tests and the README text:
[DEPLOY.md](DEPLOY.md), part 3. In short:

1. `PoolEndpoint.Host` = the Worker's host (e.g. `mapletracker.<account>.workers.dev`).
2. `AllowedHosts`: add the same host (the list of every host the program may contact; the totals' GET goes through
   `PoolClient`, not `GatedHttpClient`, so its path there may stay `/data/v1/`). The test
   `A_host_comes_only_with_the_allowlist_and_a_new_promise` fails until this and step 3 are done.
3. README: replace "It never uploads anything" with the new promise (off unless switched on; every byte shown first; nothing
   about you; everyone's totals downloaded once a day without opt-in), list the host, and describe `PoolClient` next to
   `GatedHttpClient`. The Privacy tab's "never uploads" line too.
4. Release notes: say sharing exists and is off by default.
