// The maple-tracker Worker: the shared-data upload API (docs/shared-data/CONTRACT.md sections 1-3).
// Everything outside /api/* is static assets (the website and its /data/v1/ files) and never reaches this code.

import { handleExport, handleListInstalls, handleSetStatus, isAdmin } from "./admin";
import { type Env, error, json, utcDay } from "./http";
import { dropOldLimits, handleDeleteInstall, handleUpload } from "./ingest";

export type { Env } from "./http";

const SCHEMA = 1;

function methodNotAllowed(allow: string): Response {
  return error(405, "method not allowed", { Allow: allow });
}

/**
 * Headers on every answer of the API (the website's own come from public/_headers, see static/_headers). The API is for
 * the app and the aggregator, never for other websites: no CORS headers, so a browser on another origin can't read an
 * answer or send a JSON upload (that needs a preflight, which gets 405). Nothing of it may be cached anywhere.
 */
export const API_HEADERS: Readonly<Record<string, string>> = {
  "Cache-Control": "no-store",
  "X-Content-Type-Options": "nosniff",
  "Referrer-Policy": "no-referrer",
  "X-Frame-Options": "DENY",
  "Content-Security-Policy": "default-src 'none'; frame-ancestors 'none'",
  "Cross-Origin-Resource-Policy": "same-origin",
};

/** The answer with {@link API_HEADERS} set, whatever the handler put there; CORS headers removed should one slip in. */
export function withApiHeaders(response: Response): Response {
  const headers = new Headers(response.headers);
  for (const [k, v] of Object.entries(API_HEADERS)) headers.set(k, v);
  for (const k of [...headers.keys()]) if (k.toLowerCase().startsWith("access-control-")) headers.delete(k);
  return new Response(response.body, { status: response.status, statusText: response.statusText, headers });
}

/** Routes one request. `now` is the server's time (tests pass their own). */
export async function route(request: Request, env: Env, now: Date): Promise<Response> {
  return withApiHeaders(await dispatch(request, env, now));
}

async function dispatch(request: Request, env: Env, now: Date): Promise<Response> {
  const url = new URL(request.url);
  const path = url.pathname;
  const method = request.method;

  if (path === "/api/health") {
    return method === "GET" ? json(200, { ok: true, schema: SCHEMA }) : methodNotAllowed("GET");
  }
  if (path === "/api/v1/contributions") {
    return method === "POST" ? handleUpload(request, env, now) : methodNotAllowed("POST");
  }
  const install = /^\/api\/v1\/installs\/([^/]+)$/.exec(path);
  if (install) {
    return method === "DELETE" ? handleDeleteInstall(request, env, install[1]!) : methodNotAllowed("DELETE");
  }

  if (path.startsWith("/api/v1/admin/")) {
    if (!(await isAdmin(request, env))) return error(401, "admin token required");
    if (path === "/api/v1/admin/export") return method === "GET" ? handleExport(url, env) : methodNotAllowed("GET");
    if (path === "/api/v1/admin/installs") return method === "GET" ? handleListInstalls(env) : methodNotAllowed("GET");
    const status = /^\/api\/v1\/admin\/installs\/([^/]+)\/status$/.exec(path);
    if (status) return method === "POST" ? handleSetStatus(request, env, status[1]!) : methodNotAllowed("POST");
  }
  return error(404, "not found");
}

export default {
  async fetch(request, env): Promise<Response> {
    try {
      return await route(request, env, new Date());
    } catch (e) {
      // The details go to the Worker's log only; the answer says nothing about the code or the database.
      console.error("unhandled", e instanceof Error ? e.message : e);
      return withApiHeaders(error(500, "internal error"));
    }
  },

  async scheduled(controller, env): Promise<void> {
    await dropOldLimits(env.DB, utcDay(new Date(controller.scheduledTime)));
  },
} satisfies ExportedHandler<Env>;
