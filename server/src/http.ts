// Small helpers shared by the handlers: answers, days, hashing.

export interface Env {
  DB: D1Database;
  /** Bearer token for /api/v1/admin/*. A secret: `wrangler secret put ADMIN_TOKEN`. */
  ADMIN_TOKEN?: string;
  /** "1": accept uploads without Content-Encoding: gzip (local development only). */
  ALLOW_PLAIN?: string;
  /** "1": accept tracker "0.0.0" (development builds). */
  ALLOW_DEV_BUILDS?: string;
  /**
   * "1": local seeding of dummy data. The IP limit is lifted and the header X-Dev-Received-Day (a date) is taken as the
   * day the upload arrived (limits, installs' days, records' received_day). Only ever in .dev.vars; without it the header
   * is ignored.
   */
  DEV_SEED?: string;
}

export function flag(value: string | undefined): boolean {
  return value === "1" || value === "true";
}

export function json(status: number, body: unknown, headers?: Record<string, string>): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { "Content-Type": "application/json; charset=utf-8", "Cache-Control": "no-store", ...headers },
  });
}

export function error(status: number, message: string, headers?: Record<string, string>): Response {
  return json(status, { error: message }, headers);
}

/** The UTC day of a time: "2026-12-29". */
export function utcDay(time: Date): string {
  return time.toISOString().slice(0, 10);
}

/** A day plus (or minus) whole days. `day` must be a valid "YYYY-MM-DD". */
export function addDays(day: string, days: number): string {
  const t = Date.parse(`${day}T00:00:00Z`) + days * 86_400_000;
  return new Date(t).toISOString().slice(0, 10);
}

/** Seconds from `now` until the next UTC midnight (at least 1): when daily limits reset. */
export function secondsToNextUtcDay(now: Date): number {
  const next = Date.UTC(now.getUTCFullYear(), now.getUTCMonth(), now.getUTCDate() + 1);
  return Math.max(1, Math.ceil((next - now.getTime()) / 1000));
}

const encoder = new TextEncoder();

export async function sha256(text: string): Promise<Uint8Array> {
  return new Uint8Array(await crypto.subtle.digest("SHA-256", encoder.encode(text)));
}

export function hex(bytes: Uint8Array): string {
  let s = "";
  for (const b of bytes) s += b.toString(16).padStart(2, "0");
  return s;
}

export async function sha256Hex(text: string): Promise<string> {
  return hex(await sha256(text));
}

export function randomHex(bytes: number): string {
  return hex(crypto.getRandomValues(new Uint8Array(bytes)));
}

/** Compares two strings in time that doesn't depend on where they differ (both are hashed first, so lengths match). */
export async function sameSecret(a: string, b: string): Promise<boolean> {
  const [ha, hb] = await Promise.all([sha256(a), sha256(b)]);
  const subtle = crypto.subtle as SubtleCrypto & { timingSafeEqual?: (a: ArrayBufferView, b: ArrayBufferView) => boolean };
  if (typeof subtle.timingSafeEqual === "function") return subtle.timingSafeEqual(ha, hb);
  let diff = 0;
  for (let i = 0; i < ha.length; i++) diff |= ha[i]! ^ hb[i]!;
  return diff === 0;
}
