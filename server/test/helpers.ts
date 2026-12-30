import { env } from "cloudflare:workers";
import { addDays, utcDay } from "../src/http";
import { route } from "../src/index";

export const NOW = new Date();
export const TODAY = utcDay(NOW);
export const ADMIN = "test-admin-token";
export const INSTALL = "3f1c9a0e5b7d4c2a8e6f1b3d5c7a9e0f";
export const SECRET = "5".repeat(64);
export const BASE = "https://pool.test";

/** A distinct 32-hex install id (or session id) for a number. */
export function hexId(n: number): string {
  return n.toString(16).padStart(32, "0");
}

export function secretFor(n: number): string {
  return n.toString(16).padStart(64, "0");
}

export function stretch(over: Record<string, unknown> = {}): Record<string, unknown> {
  return {
    id: "9b2f0c6e1d8a4f3b9c7e5a1d2f4b6c8e-3",
    version: 1,
    day: TODAY,
    map: "Forest Up North IX",
    levelBand: 35,
    expMultiplier: 1,
    party: "solo",
    fullLoot: true,
    kills: { "Curse Eye": 52 },
    unnamedKills: 2,
    missedKills: 3,
    drops: [{ item: "Curse Eye Tail", times: 20, quantity: 20 }],
    unidentifiedDrops: 1,
    mesoDrops: 30,
    mesos: 1450,
    ...over,
  };
}

export function mapStat(over: Record<string, unknown> = {}): Record<string, unknown> {
  return {
    id: "9b2f0c6e1d8a4f3b9c7e5a1d2f4b6c8e-m0",
    day: TODAY,
    map: "Forest Up North IX",
    levelBand: 35,
    expMultiplier: 1,
    party: "solo",
    playMinutes: 48.2,
    exp: 152340,
    expApproximate: false,
    kills: 640,
    mesos: 22410,
    itemsNpcValue: 18000,
    potionCost: 4200,
    ...over,
  };
}

export function upload(over: Record<string, unknown> = {}): Record<string, unknown> {
  return {
    schema: 1,
    install: INSTALL,
    tracker: "0.5.0",
    gameData: "3.1",
    job: "spearman",
    stretches: [stretch()],
    maps: [mapStat()],
    ...over,
  };
}

/** An upload of `stretches` stretches and `maps` mapStats with ids unique to `session`. */
export function bigUpload(session: number, stretches: number, maps: number, over: Record<string, unknown> = {}) {
  const sid = hexId(session);
  return upload({
    stretches: Array.from({ length: stretches }, (_, i) => stretch({ id: `${sid}-${i}` })),
    maps: Array.from({ length: maps }, (_, i) => mapStat({ id: `${sid}-m${i}` })),
    ...over,
  });
}

export async function gzip(data: string | Uint8Array): Promise<Uint8Array> {
  const bytes = typeof data === "string" ? new TextEncoder().encode(data) : data;
  const stream = new Blob([bytes]).stream().pipeThrough(new CompressionStream("gzip"));
  return new Uint8Array(await new Response(stream).arrayBuffer());
}

export interface PostOptions {
  secret?: string | null;
  ip?: string;
  /** Default true: an object or string body is gzipped; bytes are sent as they are, labelled gzip. */
  gzip?: boolean;
  headers?: Record<string, string>;
  now?: Date;
  env?: Partial<Cloudflare.Env>;
}

/** POSTs an upload (an object is JSON-encoded; a string or bytes is sent as is). */
export async function post(body: unknown, o: PostOptions = {}): Promise<Response> {
  let payload: string | Uint8Array = body instanceof Uint8Array || typeof body === "string" ? body : JSON.stringify(body);
  const headers: Record<string, string> = { "Content-Type": "application/json", "CF-Connecting-IP": o.ip ?? "203.0.113.7" };
  const secret = o.secret === undefined ? SECRET : o.secret;
  if (secret !== null) headers["X-Install-Secret"] = secret;
  if (o.gzip !== false) {
    if (!(payload instanceof Uint8Array)) payload = await gzip(payload);
    headers["Content-Encoding"] = "gzip";
  }
  const request = new Request(`${BASE}/api/v1/contributions`, {
    method: "POST",
    headers: { ...headers, ...o.headers },
    body: payload,
  });
  return route(request, { ...env, ...o.env }, o.now ?? NOW);
}

export async function call(
  method: string,
  path: string,
  init: { headers?: Record<string, string>; body?: string; now?: Date } = {},
): Promise<Response> {
  const request = new Request(`${BASE}${path}`, { method, headers: init.headers, body: init.body });
  return route(request, env, init.now ?? NOW);
}

export function admin(method: string, path: string, body?: unknown): Promise<Response> {
  return call(method, path, {
    headers: { Authorization: `Bearer ${ADMIN}`, "Content-Type": "application/json" },
    body: body === undefined ? undefined : JSON.stringify(body),
  });
}

export function deleteInstall(install: string, secret: string | null = SECRET): Promise<Response> {
  return call("DELETE", `/api/v1/installs/${install}`, { headers: secret === null ? {} : { "X-Install-Secret": secret } });
}

export async function count(table: string, where = "1"): Promise<number> {
  const row = await env.DB.prepare(`SELECT count(*) AS n FROM ${table} WHERE ${where}`).first<{ n: number }>();
  return row!.n;
}

export { addDays };
