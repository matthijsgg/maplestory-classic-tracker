// /api/v1/admin/*: export for the aggregator, install list, install status. Bearer ADMIN_TOKEN.

import { BodyError, readSmallJson } from "./body";
import { type Env, error, json, sameSecret } from "./http";

export const EXPORT_MAX = 5_000;

const INSTALL_RE = /^[0-9a-f]{32}$/;
const SETTABLE = new Set(["ok", "held", "banned"]);

/** True when the request carries `Authorization: Bearer {ADMIN_TOKEN}`. Compared in constant time. */
export async function isAdmin(request: Request, env: Env): Promise<boolean> {
  const token = env.ADMIN_TOKEN;
  const header = request.headers.get("Authorization") ?? "";
  if (!token || !header.startsWith("Bearer ")) return false;
  return sameSecret(header.slice(7), token);
}

function nonNegativeInt(text: string | null, fallback: number): number | null {
  if (text === null) return fallback;
  if (!/^\d{1,15}$/.test(text)) return null;
  return Number(text);
}

interface ExportRow {
  seq: number;
  kind: string;
  install_id: string;
  days: number | null;
  status: string | null;
  received_day: string;
  game_data: string;
  tracker: string;
  job: string | null;
  body: string;
}

/** NDJSON of records with seq > after, oldest first (contract section 3), then {"next", "more"}. */
export async function handleExport(url: URL, env: Env): Promise<Response> {
  const after = nonNegativeInt(url.searchParams.get("after"), 0);
  const limit = nonNegativeInt(url.searchParams.get("limit"), EXPORT_MAX);
  if (after === null) return error(400, "bad after");
  if (limit === null || limit < 1 || limit > EXPORT_MAX) return error(400, `limit must be 1 to ${EXPORT_MAX}`);

  const { results } = await env.DB.prepare(
    `SELECT r.seq, r.kind, r.install_id, i.days, i.status, r.received_day, r.game_data, r.tracker, r.job, r.body
     FROM records r LEFT JOIN installs i ON i.id = r.install_id
     WHERE r.seq > ?1 ORDER BY r.seq LIMIT ?2`,
  )
    .bind(after, limit + 1)
    .all<ExportRow>();

  const more = results.length > limit;
  const rows = more ? results.slice(0, limit) : results;
  const lines: string[] = [];
  for (const r of rows) {
    // The body is already compact JSON: spliced in, not parsed and re-serialised.
    const head = JSON.stringify({
      seq: r.seq,
      kind: r.kind,
      install: r.install_id,
      installDays: r.days,
      installStatus: r.status,
      receivedDay: r.received_day,
      gameData: r.game_data,
      tracker: r.tracker,
      job: r.job,
    });
    lines.push(`${head.slice(0, -1)},"record":${r.body}}`);
  }
  const next = rows.length > 0 ? rows[rows.length - 1]!.seq : after;
  lines.push(JSON.stringify({ next, more }));
  return new Response(lines.join("\n") + "\n", {
    headers: { "Content-Type": "application/x-ndjson; charset=utf-8", "Cache-Control": "no-store" },
  });
}

export async function handleListInstalls(env: Env): Promise<Response> {
  const { results } = await env.DB.prepare(
    `SELECT id, first_day AS firstDay, last_day AS lastDay, days, uploads, status
     FROM installs ORDER BY first_day, id`,
  ).all();
  return json(200, results);
}

export async function handleSetStatus(request: Request, env: Env, install: string): Promise<Response> {
  if (!INSTALL_RE.test(install)) return error(400, "bad install");
  let body: unknown;
  try {
    body = await readSmallJson(request);
  } catch (e) {
    if (e instanceof BodyError) return e.status === 413 ? new Response(null, { status: 413 }) : error(400, e.message);
    throw e;
  }
  if (typeof body !== "object" || body === null || Array.isArray(body)) return error(400, "body must be a JSON object");
  for (const k in body) if (k !== "status") return error(400, `unknown field: ${k}`);
  const status = (body as { status?: unknown }).status;
  if (typeof status !== "string" || !SETTABLE.has(status)) return error(400, "status must be ok, held or banned");

  const row = await env.DB.prepare("SELECT status FROM installs WHERE id = ?1").bind(install).first<{ status: string }>();
  if (row === null) return error(404, "no such install");
  if (row.status === "deleted") return error(409, "install was deleted by its player");
  const updated = await env.DB.prepare(
    `UPDATE installs SET status = ?2 WHERE id = ?1
     RETURNING id, first_day AS firstDay, last_day AS lastDay, days, uploads, status`,
  )
    .bind(install, status)
    .first();
  return json(200, updated);
}
