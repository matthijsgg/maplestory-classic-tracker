// POST /api/v1/contributions and DELETE /api/v1/installs/{install}.
//
// D1 use per accepted upload: one read batch (install row + both limit counters) and one write batch of three
// statements (install upsert, all records in one INSERT OR IGNORE, both limit counters). A refused upload (400, 403,
// 413, 429) writes nothing, so a flood of bad requests costs no rows written. The day's IP salt costs one more
// round trip once per isolate per day.

import { BodyError, readJsonBody } from "./body";
import { EnvelopeError, isValidDay, validateUpload } from "./validate";
import { type Env, error, flag, json, randomHex, sameSecret, secondsToNextUtcDay, sha256Hex, utcDay } from "./http";

export const INSTALL_DAILY_LIMIT = 24;
export const IP_DAILY_LIMIT = 100;

const SECRET_RE = /^[0-9a-f]{64}$/;
const INSTALL_RE = /^[0-9a-f]{32}$/;

/** Rows written by the last stored upload (D1's own count), for tests and the README's budget. */
export const lastWrite = { rowsWritten: 0, statements: 0 };

let saltCache: { day: string; salt: string } | null = null;

/** The day's IP salt: from memory, else from D1 (made by whichever isolate asks first that day). */
async function daySalt(db: D1Database, day: string): Promise<string> {
  if (saltCache?.day === day) return saltCache.salt;
  const [, read] = await db.batch<{ salt: string }>([
    db.prepare("INSERT OR IGNORE INTO salts (day, salt) VALUES (?1, ?2)").bind(day, randomHex(32)),
    db.prepare("SELECT salt FROM salts WHERE day = ?1").bind(day),
  ]);
  const salt = read!.results[0]!.salt;
  saltCache = { day, salt };
  return salt;
}

/** The IP's limit key for the day. The IP itself is never stored: only SHA-256(daily salt + IP). */
async function ipLimitKey(db: D1Database, request: Request, day: string): Promise<string> {
  const ip = request.headers.get("CF-Connecting-IP") ?? "none";
  return `ip:${await sha256Hex((await daySalt(db, day)) + ip)}:${day}`;
}

function secretHeader(request: Request): string | null {
  const s = request.headers.get("X-Install-Secret");
  return s !== null && SECRET_RE.test(s) ? s : null;
}

export async function handleUpload(request: Request, env: Env, now: Date): Promise<Response> {
  const secret = secretHeader(request);
  if (secret === null) return error(400, "missing or bad X-Install-Secret");
  const type = (request.headers.get("Content-Type") ?? "").split(";")[0]!.trim().toLowerCase();
  if (type !== "application/json") return error(400, "Content-Type must be application/json");

  const today = utcDay(now);
  // DEV_SEED (local development only, never in wrangler.jsonc): the seeder says which day each upload "arrived", so
  // dummy installs get their real number of upload days, and one PC may send more than an IP's daily limit.
  const devSeed = flag(env.DEV_SEED);
  let received = today;
  if (devSeed) {
    const header = request.headers.get("X-Dev-Received-Day");
    if (header !== null) {
      if (!isValidDay(header)) return error(400, "bad X-Dev-Received-Day");
      received = header;
    }
  }
  let upload;
  try {
    const body = await readJsonBody(request, flag(env.ALLOW_PLAIN));
    upload = validateUpload(body, { today, allowDevBuilds: flag(env.ALLOW_DEV_BUILDS) });
  } catch (e) {
    if (e instanceof BodyError) return e.status === 413 ? new Response(null, { status: 413 }) : error(400, e.message);
    if (e instanceof EnvelopeError) return error(400, e.message);
    throw e;
  }

  const db = env.DB;
  const [secretHash, ipKey] = await Promise.all([
    sha256Hex(secret),
    devSeed ? Promise.resolve(`ip:dev-seed:${received}`) : ipLimitKey(db, request, received),
  ]);
  const installKey = `i:${upload.install}:${received}`;
  const [installRead, limitRead] = await db.batch<Record<string, unknown>>([
    db.prepare("SELECT secret_hash, status FROM installs WHERE id = ?1").bind(upload.install),
    db.prepare("SELECT key, count FROM limits WHERE key IN (?1, ?2)").bind(installKey, ipKey),
  ]);

  const install = installRead!.results[0] as { secret_hash: string; status: string } | undefined;
  if (install) {
    if (!(await sameSecret(install.secret_hash, secretHash))) return error(403, "secret doesn't match this install");
    if (install.status === "banned") return error(403, "install is banned");
    if (install.status === "deleted") return error(403, "install was deleted");
  }
  const counts = new Map((limitRead!.results as { key: string; count: number }[]).map((r) => [r.key, r.count]));
  if ((counts.get(installKey) ?? 0) >= INSTALL_DAILY_LIMIT || (!devSeed && (counts.get(ipKey) ?? 0) >= IP_DAILY_LIMIT))
    return new Response(null, { status: 429, headers: { "Retry-After": String(secondsToNextUtcDay(now)) } });

  if (upload.records.length === 0) return json(200, { accepted: 0, duplicates: 0, rejected: upload.rejected });

  const rows = JSON.stringify(upload.records.map((r) => [r.id, r.kind, r.day, r.map, r.levelBand, r.party, r.body]));
  const written = await db.batch([
    db
      .prepare(
        `INSERT INTO installs (id, secret_hash, first_day, last_day, days, uploads, status)
         VALUES (?1, ?2, ?3, ?3, 1, 1, 'ok')
         ON CONFLICT (id) DO UPDATE SET
           uploads = uploads + 1,
           days = days + (last_day < excluded.last_day),
           first_day = min(first_day, excluded.first_day),
           last_day = max(last_day, excluded.last_day)
         WHERE installs.secret_hash = excluded.secret_hash AND installs.status IN ('ok', 'held')`,
      )
      .bind(upload.install, secretHash, received),
    db
      .prepare(
        `INSERT OR IGNORE INTO records
           (id, kind, install_id, received_day, game_data, tracker, job, day, map, level_band, party, body)
         SELECT value ->> 0, value ->> 1, ?1, ?2, ?3, ?4, ?5, value ->> 2, value ->> 3, value ->> 4, value ->> 5, value ->> 6
         FROM json_each(?6) ORDER BY key`,
      )
      .bind(upload.install, received, upload.gameData, upload.tracker, upload.job, rows),
    db
      .prepare("INSERT INTO limits (key, count) VALUES (?1, 1), (?2, 1) ON CONFLICT (key) DO UPDATE SET count = count + 1")
      .bind(installKey, ipKey),
  ]);
  const accepted = written[1]!.meta.changes;
  lastWrite.rowsWritten = written.reduce((n, r) => n + (r.meta.rows_written ?? 0), 0);
  lastWrite.statements = written.length;
  return json(200, { accepted, duplicates: upload.records.length - accepted, rejected: upload.rejected });
}

export async function handleDeleteInstall(request: Request, env: Env, install: string): Promise<Response> {
  if (!INSTALL_RE.test(install)) return error(400, "bad install");
  const secret = secretHeader(request);
  if (secret === null) return error(400, "missing or bad X-Install-Secret");
  const db = env.DB;
  const row = await db
    .prepare("SELECT secret_hash, status FROM installs WHERE id = ?1")
    .bind(install)
    .first<{ secret_hash: string; status: string }>();
  // Never seen: nothing stored, nothing to block (writing a row here would let anyone spend rows written).
  if (row === null) return new Response(null, { status: 204 });
  if (!(await sameSecret(row.secret_hash, await sha256Hex(secret)))) return error(403, "secret doesn't match this install");
  if (row.status !== "deleted") {
    await db.batch([
      db.prepare("DELETE FROM records WHERE install_id = ?1").bind(install),
      db.prepare("UPDATE installs SET status = 'deleted' WHERE id = ?1").bind(install),
    ]);
  }
  return new Response(null, { status: 204 });
}

/** The daily cron: limit counters and IP salts of other days go. */
export async function dropOldLimits(db: D1Database, today: string): Promise<void> {
  await db.batch([
    db.prepare("DELETE FROM limits WHERE substr(key, -10) <> ?1").bind(today),
    db.prepare("DELETE FROM salts WHERE day <> ?1").bind(today),
  ]);
}
