# Shared data: ingest API and database

The server half of MapleTracker's shared data: a Cloudflare Worker (TypeScript) with a D1 (SQLite) database. Players who opt
in upload counts; the Worker checks every field and stores the records; a daily job (`tools/MapleTracker.Aggregate`) exports
them and turns them into the website's totals. Shapes, checks and SQL: [../docs/shared-data/CONTRACT.md](../docs/shared-data/CONTRACT.md)
sections 1–3. Why: [../docs/SHARED-DATA-PLAN.md](../docs/SHARED-DATA-PLAN.md).

The same Worker serves the website: everything outside `/api/*` comes from `public/` (static assets, single-page-app
fallback). `npm run site` fills it with the website build (`../web/dist/web/browser`, which holds the aggregator's
`/data/v1/` files and icons copied in by the web build). `public/` is never committed; without a build, `npm run dev`
puts `placeholder/index.html` there.

| Endpoint | What |
|---|---|
| `POST /api/v1/contributions` | One upload (gzip JSON, `X-Install-Secret`). 200 `{accepted, duplicates, rejected}`, 400, 403, 413, 429 + `Retry-After` |
| `DELETE /api/v1/installs/{install}` | Deletes the install's records and blocks its id. 204 |
| `GET /api/v1/admin/export?after=&limit=` | NDJSON for the aggregator, then `{"next", "more"}`. Bearer `ADMIN_TOKEN` |
| `GET /api/v1/admin/installs` | Installs with first/last day, days, uploads, status. Bearer |
| `POST /api/v1/admin/installs/{install}/status` | `{"status": "ok" \| "held" \| "banned"}`. Bearer |
| `GET /api/health` | `{"ok": true, "schema": 1}` |

## Run it locally

Node 24 and npm 11. No Cloudflare account needed: D1 is a SQLite file under `.wrangler/`.

```sh
cd server
npm install
cp .dev.vars.example .dev.vars   # ADMIN_TOKEN=dev-admin-token, plain JSON and 0.0.0 builds allowed
npm run dev                      # applies migrations to the local D1, then wrangler dev on http://127.0.0.1:8787
npm run site                     # after `npm run build` in ../web: copy the website into public/ (restart dev to serve it)
```

To seed dummy data (`MapleTracker.Aggregate seed`), add `DEV_SEED=1` to `.dev.vars`: the per-IP limit is lifted and the
seeder's `X-Dev-Received-Day` header is taken as the day each upload arrived, so dummy installs get their real number of
upload days (an install counts from its second day). Without `DEV_SEED` the header is ignored. Never in production.
The whole local chain: [../docs/shared-data/LOCAL-RUN.md](../docs/shared-data/LOCAL-RUN.md).

Try it:

```sh
curl http://127.0.0.1:8787/api/health
curl -X POST http://127.0.0.1:8787/api/v1/contributions \
  -H "Content-Type: application/json" -H "Content-Encoding: gzip" \
  -H "X-Install-Secret: $(printf '5%.0s' $(seq 64))" --data-binary @upload.json.gz
curl -H "Authorization: Bearer dev-admin-token" "http://127.0.0.1:8787/api/v1/admin/export?limit=100"
curl http://127.0.0.1:8787/cdn-cgi/handler/scheduled   # run the daily cron once
```

Start over with an empty database: stop the server and delete `.wrangler/state`.

```sh
npm test            # vitest: the Worker in the real Workers runtime with a real local D1, plus a CPU timing in Node
npm run typecheck   # tsc --noEmit
```

## Deploy

The Worker is `stats`, at https://stats.maple-tracker.workers.dev, with the D1 database `maple-tracker-stats` (both in
`wrangler.jsonc`). The owner's checklist, first deploy and the daily GitHub run:
[../docs/shared-data/DEPLOY.md](../docs/shared-data/DEPLOY.md).

`ALLOW_PLAIN`, `ALLOW_DEV_BUILDS` and `DEV_SEED` stay empty in production (`vars` in `wrangler.jsonc`, checked by
`test/config`); `.dev.vars` is only read locally. The cron (`5 0 * * *`, 00:05 UTC) deletes rate-limit counters and IP
salts of other days.

## Headers (what matters on the internet)

- **API** (`src/index.ts`, `API_HEADERS`): every answer, errors included, has `Cache-Control: no-store`,
  `X-Content-Type-Options: nosniff`, `Referrer-Policy: no-referrer`, `X-Frame-Options: DENY`, a deny-all CSP and
  `Cross-Origin-Resource-Policy: same-origin`. No CORS headers: the API is for the app and the aggregator, and the
  website is on the same origin, so other websites can't read answers or send a JSON upload (its preflight gets 405).
  Error bodies are `{"error": "..."}` with a short reason; an unexpected error is logged and answered "internal error".
- **Website** (`static/_headers`, copied into `public/` by `scripts/site.mjs`): a CSP with scripts only from the site
  itself (the Angular build has no inline script: `inlineCritical` is off in `web/angular.json`), styles from the site
  plus Angular's own `<style>` elements, images from the site and `data:`; framing denied; `/data/v1/*` cached an hour
  (Cloudflare adds an ETag, so the next check is a 304), `/img/*` a day, the hashed build files a year.
  A path with no file gets the website's page (single-page fallback) with status 200: the website tells a missing data
  file by its type, and icons are cached only a day so such an answer doesn't stick.
- Body caps: uploads 64 KB on the wire and 256 KB unpacked (`src/body.ts`); admin status bodies 1 KB.

Checked on 2026-12-30 with `wrangler dev` and headless Chromium: every page loads under the CSP with no violation.

## Free-plan budget

Workers Free: 100,000 requests and 10 ms CPU per request; D1 Free: 100,000 rows written and 5 M rows read a day, queries
fail once a limit is reached (reset 00:00 UTC).

**Rows written per stored upload** (D1's own count, measured by the tests on local D1): two per record (the row and its
unique-id index entry) plus four for the install row and the two limit counters, two or three more the first time an
install or counter is seen.

| Upload | New install | Returning install |
|---|---|---|
| 1 record | 9 | 6 |
| 14 records (a 2-hour session) | 34 | 32 |
| 90 records (the maximum) | 186 | 184 |

So 500 players with one 2-hour session a day write ~16,000 rows a day. An upload that is refused (400, 403, 413, 429) or
whose records are all refused writes **nothing**, so floods of bad requests can't use up the budget; valid uploads are capped
at 24 per install and 100 per IP a day, so one IP can write at most ~18,400 rows a day.

**D1 round trips per upload**: one read batch (the install row and both counters) and one write batch of three statements
(install upsert; all records in one `INSERT OR IGNORE … SELECT … FROM json_each(?)`; both counters). Plus, once per isolate
per day, one for the day's IP salt. The limit and secret checks happen between the two batches; folding them into one batch
would make refused requests write rows.

**CPU**: reading (gunzip, UTF-8, JSON) and checking an upload at the 256 KB cap takes ~2.5–4 ms in Node on the owner's PC
(the checks ~1.4 ms); a real upload is 1–3 KB, about 1% of that. The Workers runtime itself was not timed (it doesn't let a
request measure its own time).

**Rows read**: an upload reads 2–3 rows. The daily export reads each record and its install row. Deleting an install scans
`records` (there is no index on `install_id`, on purpose), so one delete reads the whole table: fine while deletes are rare.

## Choices the contract leaves open

- An unknown field anywhere (envelope, record, drop entry) refuses the **whole upload** (400 `unknown field: maps[0].x`).
- Every listed field must be present; nullable ones as `null` (a missing field gives that record `missing levelBand`).
- A drop's `item` follows the kill-name rule: 1–80 printable characters.
- `unidentifiedDrops` is bounded on its own by `(kills read + missed) × 3 + 5`, not added to the drops' `times`.
- Missing or malformed `X-Install-Secret`, wrong `Content-Type`, or plain JSON without `ALLOW_PLAIN`: 400. Plain JSON may be
  up to 256 KB.
- `accepted` counts records newly stored; a record already stored counts in `duplicates`. A retried upload of duplicates still
  counts toward the install's 24 a day.
- Deleting an install that was never stored answers 204 and writes nothing. A deleted install's uploads get 403.
- A `held` install's uploads are stored as usual (the aggregator leaves them out); `banned` gets 403.
- Admin: 401 without the right token; status of an unknown install 404, of a deleted one 409; the install list is a JSON array.

## Not tested here

- The real deploy (`wrangler deploy` to Cloudflare), and that Cloudflare's edge applies `_headers` as `wrangler dev` does.
- Real Cloudflare: D1's billed row counts (measured on local SQLite only), the 10 ms CPU limit inside the Workers runtime,
  `CF-Connecting-IP` behind Cloudflare's edge, the cron firing on schedule, static assets with a real website build.
- Concurrency: two uploads of one install at the same moment can both pass the limit check (the counter may overshoot by
  one or two); not worth a transaction.
