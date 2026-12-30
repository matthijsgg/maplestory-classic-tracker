// What only matters on the internet: the API's headers (no CORS, nothing cached, no sniffing) and error bodies that
// say nothing about the code. The website's headers are in static/_headers (test/config/static.test.ts).
import { describe, expect, it } from "vitest";
import { API_HEADERS } from "../src/index";
import { admin, bigUpload, call, deleteInstall, hexId, INSTALL, post, secretFor, upload } from "./helpers";

function expectApiHeaders(r: Response): void {
  for (const [k, v] of Object.entries(API_HEADERS)) expect(r.headers.get(k), k).toBe(v);
  for (const k of r.headers.keys()) expect(k.toLowerCase().startsWith("access-control-"), k).toBe(false);
}

describe("API headers", () => {
  it("every kind of answer has them: 200, 204, 400, 401, 404, 405, 413, 429", async () => {
    const answers: Response[] = [
      await call("GET", "/api/health"),
      await post(upload()),
      await deleteInstall(INSTALL),
      await post(upload(), { secret: null }),
      await call("GET", "/api/v1/admin/installs"),
      await admin("GET", "/api/v1/admin/installs"),
      await admin("GET", "/api/v1/admin/export"),
      await call("GET", "/api/nothing-here"),
      await call("PUT", "/api/v1/contributions"),
      await post(new Uint8Array(70 * 1024)),
    ];
    expect(answers.map((r) => r.status)).toEqual([200, 200, 204, 400, 401, 200, 200, 404, 405, 413]);
    for (const r of answers) expectApiHeaders(r);

    let last: Response | undefined;
    // Another install than the one deleted above: its 25th upload of the day is over the limit.
    for (let i = 0; i < 25; i++)
      last = await post(bigUpload(100 + i, 1, 0, { install: hexId(500) }), { secret: secretFor(500), ip: "198.51.100.9" });
    expect(last!.status).toBe(429);
    expectApiHeaders(last!);
  });

  it("a cross-origin preflight gets no CORS headers, so other websites can't upload or read", async () => {
    const r = await call("OPTIONS", "/api/v1/contributions", {
      headers: {
        Origin: "https://evil.example",
        "Access-Control-Request-Method": "POST",
        "Access-Control-Request-Headers": "content-type, x-install-secret",
      },
    });
    expect(r.status).toBe(405);
    expectApiHeaders(r);
    const get = await call("GET", "/api/health", { headers: { Origin: "https://evil.example" } });
    expect(get.headers.get("Access-Control-Allow-Origin")).toBeNull();
  });

  it("admin answers are never cached, also the export", async () => {
    const r = await admin("GET", "/api/v1/admin/export?limit=1");
    expect(r.headers.get("Cache-Control")).toBe("no-store");
    expect(r.headers.get("Content-Type")).toContain("application/x-ndjson");
  });

  it("error bodies are short JSON without internals", async () => {
    for (const r of [
      await post("{not json", { gzip: false }),
      await call("GET", "/api/v1/admin/export"),
      await call("GET", "/api/x"),
    ]) {
      const text = await r.text();
      expect(r.headers.get("Content-Type")).toContain("application/json");
      expect(Object.keys(JSON.parse(text))).toEqual(["error"]);
      expect(text).not.toMatch(/at \w+ \(|\.ts:\d|SQLITE|D1_/);
    }
  });
});
