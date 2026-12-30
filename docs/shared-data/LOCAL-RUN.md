# Shared data: run it all on this PC

Everything runs on localhost. No Cloudflare account is needed. The Worker keeps its database in a local SQLite file.

You need: Node 24 with npm 11, and the .NET 10 SDK. The commands below run in PowerShell from the repository folder.

## The short way

```powershell
.\tools\run-local.ps1 -Seed -Fresh
```

This starts the Worker, fills it with dummy players, makes the totals, builds the website and serves it.
Then open http://localhost:8787. Press Ctrl+C to stop.

- `-Seed` makes a dummy set and sends it. Leave it out to use only what the app has sent.
- `-Fresh` starts with an empty database.
- `-DummyFile <path>` sends an existing `contributions.ndjson` instead of a new dummy set.

## Step by step

### 1. Start the Worker

```powershell
cd server
npm install
Copy-Item .dev.vars.example .dev.vars
Add-Content .dev.vars "DEV_SEED=1"
npm run dev
```

It runs at http://localhost:8787. Check http://localhost:8787/api/health: it says `{"ok":true,"schema":1}`.
Leave this window open. Use a second window for the next steps.

`DEV_SEED=1` is only for this PC. It lets the dummy players arrive on their own days.
To start over with an empty database: stop the Worker and delete `server\.wrangler\state`.

### 2. Put data in

Either dummy players:

```powershell
dotnet run --project tools/MapleTracker.Aggregate -- dummy --out $env:TEMP\mct-dummy
dotnet run --project tools/MapleTracker.Aggregate -- seed --to http://localhost:8787 --file $env:TEMP\mct-dummy\contributions.ndjson
```

The seeder prints how many records were accepted, sent twice, or refused. A few refusals are on purpose.

Or the app itself (a Debug build), with a data folder just for testing:

```powershell
$env:MAPLETRACKER_DATA_DIR = "$env:TEMP\mct-pool-dev"
$env:MAPLETRACKER_POOL_DEV = "http://localhost:8787"
dotnet run --project src/MapleTracker.App
```

Play a session, reset it, and switch sharing on in the **Sharing** tab. A Release build never sends here.
A player counts from their second day of uploads, and a number shows only with 3 players on 2 days.
So one player alone shows "not enough data yet" everywhere.

### 3. Make the totals

```powershell
dotnet run --project tools/MapleTracker.Aggregate -- run --from http://localhost:8787 --token dev-admin-token --out web/public/data/v1
```

Add `--profile small` to see what a pool of a few friends shows (every number, also one player's; the live site uses
it, [DEPLOY.md](DEPLOY.md)). The admin token can also come from the environment variable `SHARED_DATA_ADMIN_TOKEN`
instead of `--token`.

The data goes to `web\public\data\v1`, the monster and item pictures to `web\public\img`.
The list of held players goes to `web\aggregate-private`. Git ignores all three.

### 4. Build the website

```powershell
cd web
npm install
npm run build
cd ..\server
npm run site
```

`npm run site` copies the website, with its data and pictures, into `server\public`.

### 5. Open it

Stop the Worker (Ctrl+C) and start it again with `npm run dev`. Then open http://localhost:8787.

## Without the Worker

To work on the website alone: `npm run fixture` and `npm start` in `web\`, then open http://localhost:4200.
That shows the hand-made fixture. After step 3 it shows the real totals instead.

The totals can also be made without a Worker, straight from a dummy file:

```powershell
dotnet run --project tools/MapleTracker.Aggregate -- run --from-contributions $env:TEMP\mct-dummy\contributions.ndjson --out web/public/data/v1
```

It gives the same files as seeding and `--from`.
