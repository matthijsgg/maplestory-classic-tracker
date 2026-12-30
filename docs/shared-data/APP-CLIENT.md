# Shared data: the app's side

For developers. How the tracker builds, previews, queues and sends what it shares
([../SHARED-DATA-PLAN.md](../SHARED-DATA-PLAN.md), sections 4 and 7; the shapes are in [CONTRACT.md](CONTRACT.md), section 1).

**Status: not live.** `PoolEndpoint.Host` is `null`, so there is no client, the switch on the Sharing tab is disabled
("Sharing isn't live yet") and nothing is built, queued or sent. The README's "It never uploads anything" still holds.

## Files

| File | What |
|---|---|
| `Core/Network/PoolEndpoint.cs` | `Host` (the one host; `null` = not live). Debug builds only: `MAPLETRACKER_POOL_DEV` |
| `Core/Network/PoolClient.cs` | The only code that can POST or DELETE: `POST /api/v1/contributions`, `DELETE /api/v1/installs/{id}`. HTTPS, gzip, 256 KB / 64 KB caps, 20 s timeout, no redirects, no cookies |
| `Core/Sharing/Pool/ContributionBuilder.cs` | `SessionRecord` → upload bodies, from an explicit field list |
| `Core/Sharing/Pool/PoolUpload.cs` | One body: its bytes, serialized once; `Pretty()` for the preview |
| `Core/Sharing/Pool/PoolQueue.cs` | Bodies waiting in `<data folder>/pool-queue/`, retries, `log.txt` |
| `Core/Sharing/Pool/PoolSharing.cs` | Opt-in, preview, the one-time question, enqueue, send, delete |
| `Core/Sharing/Pool/PoolSettings.cs` | `settings.json` → `Pool`: `Enabled`, `Asked`, `InstallId`, `ProtectedSecret`, `SessionKey`, `SentThrough` |
| `App/MainWindow.Sharing.cs` | The Sharing tab |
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

## At deploy (phase 2)

The exact list, with the host (`stats.maple-tracker.workers.dev`), the tests and the README text:
[DEPLOY.md](DEPLOY.md), part 3. In short:

1. `PoolEndpoint.Host` = the Worker's host (e.g. `mapletracker.<account>.workers.dev`).
2. `AllowedHosts`: add the same host with path `/data/v1/` for the GET of `drop-rates.json` (POST/DELETE never go through
   `GatedHttpClient`). The test `A_host_comes_only_with_the_allowlist_and_a_new_promise` fails until this and step 3 are done.
3. README: replace "It never uploads anything" with the new promise (off unless switched on; every byte shown first; nothing
   about you), list the host, and describe `PoolClient` next to `GatedHttpClient`. The Privacy tab's "never uploads" line too.
4. Release notes: say sharing exists and is off by default.
