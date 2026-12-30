# Shared data: going live

The owner's checklist. Every command is for **Windows PowerShell**, run from the repository folder unless a step says
`cd`. Background: [../SHARED-DATA-PLAN.md](../SHARED-DATA-PLAN.md). Running it all on this PC first:
[LOCAL-RUN.md](LOCAL-RUN.md).

The site is **public**: anyone with the address can see the totals. That is the plan (CC BY 4.0).

| What | Value |
|---|---|
| Cloudflare account subdomain | `maple-tracker.workers.dev` |
| Worker name | `stats` (`server/wrangler.jsonc`, `"name"`) |
| Address of the site, the data and the upload API | **https://stats.maple-tracker.workers.dev** |
| Database (D1) | `maple-tracker-stats`, id `a510bb5d-d42a-4b58-a548-f02383b724b7` (in `wrangler.jsonc`; an id is not a secret) |
| Rules for the totals | `small`: a pool of a few friends, every number shows (contract §4.9) |

## Part 1: the first deploy, from this PC

Done already (2026-12-30):

- [x] A free Cloudflare account. Its workers.dev subdomain is `maple-tracker`.
- [x] The Worker name: `stats`. A Worker's address is `<name>.<subdomain>.workers.dev`, so `stats.maple-tracker.workers.dev`.
- [x] `npx wrangler login` (in `server\`). `npx wrangler whoami` shows the account.
- [x] `npx wrangler d1 create maple-tracker-stats`. The id is in `server\wrangler.jsonc`.

Still to do, in this order. The branch with these changes must be on `main` first.

### 1. Packages

```powershell
cd server
npm ci
cd ..\web
npm ci
cd ..
```

### 2. Make the database's tables

```powershell
cd server
npx wrangler d1 migrations apply maple-tracker-stats --remote
cd ..
```

It asks to confirm. Say yes. It applies `0001_init.sql`.

### 3. Build the website without any data

The first deploy has no data: nobody has shared yet. The site then says "Nobody has shared anything yet".
Remove any local data first: the fixture and dummy data must never go online.

```powershell
Remove-Item -Recurse -Force web\public\data, web\public\img -ErrorAction SilentlyContinue
cd web
npm run build
cd ..\server
npm run site
cd ..
Test-Path server\public\data    # must say False
```

### 4. Deploy

```powershell
cd server
npx wrangler deploy
cd ..
```

It prints the address, `https://stats.maple-tracker.workers.dev`. The first time, a new workers.dev address can take a
minute or two to answer.

### 5. The admin token

The aggregator and the `review` command use it to read the uploads. Make a long random one, and keep it in your password
manager. This puts a new one on the clipboard:

```powershell
$bytes = New-Object byte[] 32
[Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
Set-Clipboard (-join ($bytes | ForEach-Object { $_.ToString('x2') }))
```

Paste it into your password manager. Then give it to the Worker:

```powershell
cd server
npx wrangler secret put ADMIN_TOKEN
cd ..
```

Paste the token when it asks. It never goes into a file or the repository. Clear the clipboard afterwards
(`Set-Clipboard ' '`).

Before this step the admin endpoints refuse everyone (401), so nothing is open in the meantime.

### 6. Check it

- Open https://stats.maple-tracker.workers.dev/api/health. It says `{"ok":true,"schema":1}`.
- Open https://stats.maple-tracker.workers.dev. The site shows, and says "Nobody has shared anything yet".
- Check the token (it asks for it, so it isn't in your history):

  ```powershell
  $s = Read-Host 'Admin token' -AsSecureString
  $t = [Runtime.InteropServices.Marshal]::PtrToStringAuto([Runtime.InteropServices.Marshal]::SecureStringToBSTR($s))
  Invoke-RestMethod https://stats.maple-tracker.workers.dev/api/v1/admin/installs -Headers @{ Authorization = "Bearer $t" }
  Remove-Variable s, t
  ```

  It answers with nothing (an empty list) and no error. A 401 means the token differs from the one you put.

## Part 2: the daily run on GitHub

`.github/workflows/shared-data.yml` runs every day at 03:30 UTC. It exports the uploads, makes the totals, builds the
website and deploys it. Until the variable `SHARED_DATA_HOST` exists, every run is skipped.

### 7. A Cloudflare API token for GitHub

On https://dash.cloudflare.com: your profile (top right) → **API Tokens** → **Create Token** → **Create Custom Token**.

- Name: `MapleTracker GitHub deploy`.
- Permissions, exactly these two:
  - **Account** · **Workers Scripts** · **Edit** (deploy the Worker, its website files and its daily cron)
  - **Account** · **D1** · **Edit** (apply new database migrations)
- Account Resources: **Include** · your account. No zone is needed (workers.dev).
- Leave the rest. **Continue to summary** → **Create Token**. Copy it; Cloudflare shows it only once.

If a deploy ever fails with an authorization error, make a token from the template **Edit Cloudflare Workers** instead
(it allows more).

Your **account id**: `npx wrangler whoami` (in `server\`) prints it, or the dashboard's Workers page shows it on the right.

### 8. GitHub settings

In the repository: **Settings** → **Secrets and variables** → **Actions**.

Tab **Variables** → **New repository variable**:

| Name | Value |
|---|---|
| `SHARED_DATA_HOST` | `stats.maple-tracker.workers.dev` (no `https://`, no `/`) |
| `SHARED_DATA_PROFILE` | `small` |

Tab **Secrets** → **New repository secret**:

| Name | Value |
|---|---|
| `SHARED_DATA_ADMIN_TOKEN` | the admin token from step 5 |
| `CLOUDFLARE_API_TOKEN` | the token from step 7 |
| `CLOUDFLARE_ACCOUNT_ID` | your account id |

Secrets are never shown again, also not in a run's log. The workflow passes them to the tools as environment variables,
never on a command line.

### 9. Run it once by hand

**Actions** → **Shared data (daily totals and website)** → **Run workflow** → **Run workflow**.

A good run is green and its log shows, in order: `Host: stats.maple-tracker.workers.dev, rules: small`, the health
answer, `No records on the server yet: nothing written.` (until someone shares) or `Exported N records`, the build,
`wrangler deploy`'s address, and the site answering. From then on it runs every night by itself.

### Switching the rules later

`small` shows every number, also one player's (greyed, with "1 player · 3 h"). When more people share:
set `SHARED_DATA_PROFILE` to `standard`, or delete it. From the next run a number needs 3 players on 2 days, one
player counts for at most a quarter, and outliers are left out until checked. Numbers with less data then disappear
from the site; nothing is lost from the database.

## Part 3: the app starts sharing (a new release)

Only after the first good deploy (Part 1) and the first good run (Part 2). One commit, then a release.

1. `src/MapleTracker.Core/Network/PoolEndpoint.cs`:

   ```csharp
   public const string? Host = "stats.maple-tracker.workers.dev";
   ```

2. `src/MapleTracker.Core/Network/AllowedHosts.cs`, in `Hosts`:

   ```csharp
   // Shared totals (docs/SHARED-DATA-PLAN.md §7): the app's daily GET of drop-rates.json. Uploads and "Delete what I
   // shared" don't go through GatedHttpClient: PoolClient.cs sends them, to PoolEndpoint.Host only.
   ["stats.maple-tracker.workers.dev"] = "/data/v1/drop-rates.json",
   ```

   The exact requests to that host, and nothing else:

   | Request | Sent by | When |
   |---|---|---|
   | `POST /api/v1/contributions` | `PoolClient` | after a saved session, only while sharing is on |
   | `DELETE /api/v1/installs/{id}` | `PoolClient` | "Delete what I shared" |
   | `GET /data/v1/drop-rates.json` | `GatedHttpClient` | at most once a day, sharing on or off (when phase 3 builds it) |

3. Tests:
   - `PoolSharingTests.A_host_comes_only_with_the_allowlist_and_a_new_promise` turns to its "live" branch by itself: it
     then needs the host in `AllowedHosts` (step 2) and the README without "It never uploads anything" (step 4).
   - Add, beside `UpdateTests.Only_this_projects_releases_on_GitHub`, a theory for the new host:
     allowed `https://stats.maple-tracker.workers.dev/data/v1/drop-rates.json`; refused
     `http://stats.maple-tracker.workers.dev/data/v1/drop-rates.json`,
     `https://stats.maple-tracker.workers.dev/api/v1/contributions` (GET-only client, wrong path),
     `https://stats.maple-tracker.workers.dev/data/v1/meta.json`,
     `https://stats.maple-tracker.workers.dev/data/v1/../../api/v1/admin/export`,
     `https://maple-tracker.workers.dev/data/v1/drop-rates.json`,
     `https://other.maple-tracker.workers.dev/data/v1/drop-rates.json`,
     `https://stats.maple-tracker.workers.dev:8443/data/v1/drop-rates.json`.
   - `PoolEndpoint.Resolve(PoolEndpoint.Host, null)` is `https://stats.maple-tracker.workers.dev/`.
   - `NetworkIsolationTests` stay as they are: still only `PoolClient.cs` sends, with exactly its POST and DELETE.

4. `README.md`, "What it never does": replace the line "It never uploads anything. …" and the paragraph under
   "Two tests enforce this" with the draft below.

5. The Privacy tab (`src/MapleTracker.App/SettingsWindow.cs`, `PrivacyPage`): replace the bullet that starts
   "upload anything: it only downloads …" with:
   "upload anything you didn't choose to share. Sharing (the Sharing tab) is off until you switch it on, shows the exact
   upload first, and sends only counts, never names. It downloads game data from maplestory.io (Settings → Game data;
   can be switched off), Free Market prices from cozy.markets with your own key (Prices tab), and new versions of
   itself from GitHub (Settings → Updates; only when you choose to update)".

6. `docs/shared-data/APP-CLIENT.md`: the status line becomes "**Live** at `stats.maple-tracker.workers.dev`".

7. Release with the text below.

### README draft ("What it never does")

```markdown
- It never uploads anything you didn't choose to share. **Sharing with other players is off until you switch it on**
  (main window → *Sharing*), and before it is on you see the exact upload. While it is on, after each saved session it
  sends one small upload (gzipped JSON, a few KB) to `stats.maple-tracker.workers.dev`:
  - what is sent: per map and 10-minute stretch, the monsters you killed, the items and mesos you picked up, EXP and
    play time, potion cost, your level as a band of 5 (35 means 35–39), your class, whether you were in a party, the
    day (never the time), the tracker's and the game data's version, and a random install id made only for sharing;
  - what is never sent: character names or anyone else's name, guild, world or server, chat, screenshots, the time of
    day, anything about your PC or Windows account, your Cozy Markets key, or anything from the game's memory or files.
  Switching it off stops at once and deletes what was waiting to be sent. *Delete what I shared* removes everything
  this install ever sent from the server. What everyone shared is public, as totals only, at
  https://stats.maple-tracker.workers.dev (CC BY 4.0).
- The only network code in use is in `src/MapleTracker.Core/Network/`. `GatedHttpClient.cs` can only send GET requests
  over HTTPS to hosts in `AllowedHosts.cs`: `maplestory.io` (game data, see [Data sources](#data-sources); can be
  switched off), `cozy.markets` (Free Market prices, only with your own API key), `api.github.com`, only to ask which is
  this project's newest release ([Updates](#updates)), and `stats.maple-tracker.workers.dev`, only for the shared drop
  rates (`/data/v1/drop-rates.json`, at most once a day, whether you share or not, with nothing about you). Only when
  you choose to update does it download that release's own files from `github.com` (which sends them on from
  `release-assets.githubusercontent.com` or `objects.githubusercontent.com`), and nothing else from GitHub.
  `PoolClient.cs` is the only code that can send anything: `POST /api/v1/contributions` and
  `DELETE /api/v1/installs/{id}` to `stats.maple-tracker.workers.dev`, over HTTPS, only while sharing is on (the delete
  also after switching it off).

Two tests enforce this on every build:
- `NetworkIsolationTests` fails if any other file uses networking APIs, or if any file but `PoolClient.cs` can send
  anything, or if `PoolClient.cs` sends more than its upload and its delete
  ([docs/shared-data/APP-CLIENT.md](docs/shared-data/APP-CLIENT.md)).
```

(Keep the `NoGameInteractionTests` bullet as it is. Until the app's daily download of `drop-rates.json` is built
(plan, phase 3), leave out the sentence on it and the `stats…` entry in the GatedHttpClient list, but keep the
`AllowedHosts` entry: the test needs it, and it allows only that one file.)

Also add a line to **Use at your own risk**: "Sharing sends counts the tracker read from the screen to our own server;
it holds nothing that names you or your characters."

### Release note

```markdown
**Share your counts with other players (off by default).** A new *Sharing* tab can send what MapleTracker counted
(kills, drops, EXP and mesos per map, your level band and class; never names) to the shared totals at
https://stats.maple-tracker.workers.dev. Nothing is sent until you switch it on, you see the exact upload first, and
*Delete what I shared* removes it all from the server.
```

## What it costs, and what to watch

All of it runs on free plans; nothing is billed unless you choose a paid plan. At a limit, Cloudflare refuses instead
of charging (D1 queries fail until 00:00 UTC).

| Resource | Free limit | 3 players, 2 hours a day each | 500 players |
|---|---|---|---|
| Worker requests (uploads, API) | 100,000 a day | ~10 | ~500 |
| D1 rows written | 100,000 a day | ~100 | ~16,000 |
| D1 rows read | 5,000,000 a day | the daily export, a few thousand | ~1.3 M after 6 months |
| D1 storage | 500 MB per database | ~20 KB a day | full after ~6 months (plan §6: archive then) |
| Website and data files | unlimited, free | | |
| GitHub Actions | free for a public repository; 2,000 minutes a month for a private one | one run of ~5 minutes a day | same |

Watch, now and then:

- **The site's footer date** ("Data from …"): older than a day means the workflow failed. GitHub also e-mails you
  when a scheduled run fails.
- **Cloudflare dashboard → Workers & Pages → stats → Metrics**: requests, errors and CPU time. Errors should be near 0.
- **Storage & Databases → D1 → maple-tracker-stats → Metrics**: rows written and read a day, and the size.
- **The workflow log**, step "How many installs are held": installs whose numbers are far from the others'.

A deploy went wrong? `npx wrangler rollback` (in `server\`) puts the previous version back.

## Held installs

The aggregator tests every player's numbers against everyone else's. With the `small` rules it only lists those that
stand out (they still count); with `standard` it leaves them out until you look.

The list, `held.json`, never goes on the site. A **private** repository keeps it a week with each run (the run's page →
**Artifacts** → `held-installs`). A **public** repository doesn't, because anyone signed in to GitHub could download
it; then make the list on your own PC, which also shows the server's status of each install:

```powershell
$s = Read-Host 'Admin token' -AsSecureString
$env:SHARED_DATA_ADMIN_TOKEN = [Runtime.InteropServices.Marshal]::PtrToStringAuto([Runtime.InteropServices.Marshal]::SecureStringToBSTR($s))
dotnet run --project tools/MapleTracker.Aggregate -- run --from https://stats.maple-tracker.workers.dev --profile small --out $env:TEMP\mct-review\data\v1 --no-icons
dotnet run --project tools/MapleTracker.Aggregate -- review --held $env:TEMP\mct-review\held.json --from https://stats.maple-tracker.workers.dev
```

Each line names an install id and why it stands out. Then, in the same window:

```powershell
dotnet run --project tools/MapleTracker.Aggregate -- review --from https://stats.maple-tracker.workers.dev --ban <install>      # refuse its uploads, leave out what it sent
dotnet run --project tools/MapleTracker.Aggregate -- review --from https://stats.maple-tracker.workers.dev --release <install>  # undo a ban or a hold
Remove-Item Env:SHARED_DATA_ADMIN_TOKEN
```

`review` reads the token only from `SHARED_DATA_ADMIN_TOKEN`, never from the command line, so it stays out of your
history. A new token: `npx wrangler secret put ADMIN_TOKEN` again, and the same value in the GitHub secret.

## Option for later, not used: a login in front of the site

The site is public. With a few friends, its pages describe their play (maps, hours, levels, classes; no names). Should
that ever be unwanted: Cloudflare Access (Zero Trust, free for up to 50 users) can ask for a login on the site, while
leaving `/api/v1/contributions`, `/api/v1/installs/*` and `/data/v1/drop-rates.json` open for the app (the admin
endpoints have their own token). Not built; it would be a dashboard setting, not code.
