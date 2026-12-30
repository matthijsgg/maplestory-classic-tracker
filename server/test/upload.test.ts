// POST /api/v1/contributions and DELETE /api/v1/installs/{install} against a real local D1.
import { createScheduledController } from "cloudflare:test";
import { env, exports } from "cloudflare:workers";
import { describe, expect, it } from "vitest";
import worker from "../src/index";
import { IP_DAILY_LIMIT, INSTALL_DAILY_LIMIT, lastWrite } from "../src/ingest";
import {
  addDays, admin, bigUpload, count, deleteInstall, gzip, hexId, INSTALL, mapStat, NOW, post, SECRET, secretFor, stretch,
  TODAY, upload,
} from "./helpers";

const answer = (r: Response) => r.json() as Promise<Record<string, unknown>>;

describe("storing", () => {
  it("stores every record with its columns and the record as received", async () => {
    const r = await post(upload());
    expect(r.status).toBe(200);
    expect(await answer(r)).toEqual({ accepted: 2, duplicates: 0, rejected: [] });

    const rows = (await env.DB.prepare("SELECT * FROM records ORDER BY seq").all()).results;
    expect(rows).toHaveLength(2);
    expect(rows[0]).toMatchObject({
      id: stretch().id, kind: "stretch", install_id: INSTALL, received_day: TODAY, game_data: "3.1", tracker: "0.5.0",
      job: "spearman", day: TODAY, map: "Forest Up North IX", level_band: 35, party: "solo",
    });
    expect(JSON.parse(rows[0]!.body as string)).toEqual(stretch());
    expect(rows[1]).toMatchObject({ id: mapStat().id, kind: "mapStat" });

    const install = await env.DB.prepare("SELECT * FROM installs").first();
    expect(install).toMatchObject({ id: INSTALL, first_day: TODAY, last_day: TODAY, days: 1, uploads: 1, status: "ok" });
  });

  it("stores job null and level band null as NULL", async () => {
    await post(upload({ job: null, stretches: [stretch({ levelBand: null })], maps: [] }));
    const row = await env.DB.prepare("SELECT job, level_band FROM records").first();
    expect(row).toEqual({ job: null, level_band: null });
  });

  it("counts a record sent twice once, and says so", async () => {
    await post(upload());
    const again = await post(upload({ maps: [mapStat(), mapStat({ id: `${"e".repeat(32)}-m1` })] }));
    expect(await answer(again)).toEqual({ accepted: 1, duplicates: 2, rejected: [] });
    expect(await count("records")).toBe(3);
  });

  it("stores the good records of an upload with refused ones", async () => {
    const bad = stretch({ id: `${"1".repeat(32)}-1`, drops: [{ item: "A", times: 999, quantity: 999 }] });
    const r = await post(upload({ stretches: [stretch(), bad] }));
    expect(await answer(r)).toEqual({ accepted: 2, duplicates: 0, rejected: [{ id: bad.id, reason: "drops exceed kills" }] });
    expect(await count("records")).toBe(2);
  });

  it("writes nothing when every record is refused", async () => {
    const r = await post(upload({ stretches: [stretch({ version: 9 })], maps: [] }));
    expect(await answer(r)).toEqual({ accepted: 0, duplicates: 0, rejected: [{ id: stretch().id, reason: "bad version" }] });
    expect(await count("installs")).toBe(0);
    expect(await count("limits")).toBe(0);
  });

  it("counts upload days once per UTC day and keeps the first day", async () => {
    const tomorrow = new Date(NOW.getTime() + 86_400_000);
    await post(bigUpload(1, 1, 0));
    await post(bigUpload(2, 1, 0));
    await post(bigUpload(3, 1, 0), { now: tomorrow });
    await post(bigUpload(4, 1, 0), { now: tomorrow });
    const install = await env.DB.prepare("SELECT first_day, last_day, days, uploads FROM installs").first();
    expect(install).toEqual({ first_day: TODAY, last_day: addDays(TODAY, 1), days: 2, uploads: 4 });
  });

  it("works through the Worker's own fetch handler", async () => {
    const body = await gzip(JSON.stringify(upload()));
    const self = (exports as unknown as { default: Fetcher }).default;
    const r = await self.fetch("https://pool.test/api/v1/contributions", {
      method: "POST",
      headers: { "Content-Type": "application/json", "Content-Encoding": "gzip", "X-Install-Secret": SECRET },
      body,
    });
    expect(r.status).toBe(200);
    expect(await answer(r)).toEqual({ accepted: 2, duplicates: 0, rejected: [] });
  });
});

describe("encoding and size", () => {
  it("accepts plain JSON only when ALLOW_PLAIN is set", async () => {
    expect((await post(upload(), { gzip: false })).status).toBe(200);
    const r = await post(upload(), { gzip: false, env: { ALLOW_PLAIN: "" } });
    expect(r.status).toBe(400);
    expect(await answer(r)).toEqual({ error: "Content-Encoding: gzip required" });
    expect((await post(upload(), { env: { ALLOW_PLAIN: "" } })).status).toBe(200);
  });

  it("refuses other encodings, bad gzip, bad JSON, bad UTF-8", async () => {
    expect((await post(upload(), { headers: { "Content-Encoding": "br" } })).status).toBe(400);
    expect(await answer(await post(new Uint8Array([1, 2, 3, 4])))).toEqual({ error: "bad gzip" });
    expect(await answer(await post("{not json"))).toEqual({ error: "bad JSON" });
    expect(await answer(await post(new Uint8Array([0x7b, 0xff, 0x7d]), { gzip: false }))).toEqual({ error: "body is not UTF-8" });
    const full = await gzip(JSON.stringify(upload()));
    expect(await answer(await post(full.slice(0, full.length - 6)))).toEqual({ error: "bad gzip" });
  });

  it("refuses a missing secret or content type", async () => {
    expect(await answer(await post(upload(), { secret: null }))).toEqual({ error: "missing or bad X-Install-Secret" });
    expect((await post(upload(), { secret: "A".repeat(64) })).status).toBe(400);
    expect((await post(upload(), { headers: { "Content-Type": "text/plain" } })).status).toBe(400);
    expect((await post(upload(), { headers: { "Content-Type": "application/json; charset=utf-8" } })).status).toBe(200);
  });

  it("413: more than 64 KB compressed", async () => {
    const random = crypto.getRandomValues(new Uint8Array(45_000));
    let noise = "";
    for (const b of random) noise += b.toString(16).padStart(2, "0") + b.toString(16).padStart(2, "0").split("").reverse().join("");
    const body = await gzip(JSON.stringify(upload({ junk: noise }))); // 180 KB of hex, ~90 KB gzipped
    expect(body.length).toBeGreaterThan(64 * 1024);
    const r = await post(body);
    expect(r.status).toBe(413);
  });

  it("413: more than 256 KB once decompressed (a gzip bomb stops at the cap)", async () => {
    const bomb = await gzip(`{"schema":1,"x":"${" ".repeat(10_000_000)}"}`);
    expect(bomb.length).toBeLessThan(64 * 1024);
    expect((await post(bomb)).status).toBe(413);
  });

  it("413: plain JSON over 256 KB, and a declared Content-Length over the cap", async () => {
    expect((await post(" ".repeat(256 * 1024 + 1), { gzip: false })).status).toBe(413);
    expect((await post(upload(), { headers: { "Content-Length": String(64 * 1024 + 1) } })).status).toBe(413);
  });

  it("400 with 'unknown field' for a field the contract doesn't list", async () => {
    const r = await post(upload({ maps: [mapStat({ character: "Someone" })] }));
    expect(r.status).toBe(400);
    expect(await answer(r)).toEqual({ error: "unknown field: maps[0].character" });
    expect(await count("records")).toBe(0);
  });
});

describe("install secret and status", () => {
  it("403 when the secret isn't the install's first one", async () => {
    await post(upload());
    const r = await post(bigUpload(2, 1, 0), { secret: "6".repeat(64) });
    expect(r.status).toBe(403);
    expect(await count("records")).toBe(1 + 1);
    const stored = await env.DB.prepare("SELECT uploads FROM installs").first();
    expect(stored).toEqual({ uploads: 1 });
  });

  it("403 for a banned install; a held one is still stored", async () => {
    await post(upload());
    await admin("POST", `/api/v1/admin/installs/${INSTALL}/status`, { status: "held" });
    expect((await post(bigUpload(2, 1, 0))).status).toBe(200);
    await admin("POST", `/api/v1/admin/installs/${INSTALL}/status`, { status: "banned" });
    const r = await post(bigUpload(3, 1, 0));
    expect(r.status).toBe(403);
    expect(await answer(r)).toEqual({ error: "install is banned" });
  });
});

describe("limits", () => {
  it(`429 after ${INSTALL_DAILY_LIMIT} uploads of one install in a day, with Retry-After until midnight UTC`, async () => {
    for (let i = 0; i < INSTALL_DAILY_LIMIT; i++) expect((await post(bigUpload(i, 1, 0))).status).toBe(200);
    const r = await post(bigUpload(99, 1, 0));
    expect(r.status).toBe(429);
    const midnight = Date.UTC(NOW.getUTCFullYear(), NOW.getUTCMonth(), NOW.getUTCDate() + 1);
    expect(Number(r.headers.get("Retry-After"))).toBe(Math.max(1, Math.ceil((midnight - NOW.getTime()) / 1000)));
    expect(await count("records")).toBe(INSTALL_DAILY_LIMIT);
    // The next UTC day starts afresh.
    expect((await post(bigUpload(100, 1, 0), { now: new Date(midnight + 1000) })).status).toBe(200);
  });

  it(`429 after ${IP_DAILY_LIMIT} uploads from one IP in a day, whatever the install`, async () => {
    for (let i = 0; i < IP_DAILY_LIMIT; i++) {
      const install = hexId(1000 + Math.floor(i / 20));
      const r = await post(bigUpload(i, 1, 0, { install }), { secret: secretFor(Math.floor(i / 20)) });
      expect(r.status).toBe(200);
    }
    const r = await post(bigUpload(500, 1, 0, { install: hexId(2000) }), { secret: secretFor(77) });
    expect(r.status).toBe(429);
    expect(Number(r.headers.get("Retry-After"))).toBeGreaterThan(0);
    // Another IP is not affected.
    expect((await post(bigUpload(501, 1, 0, { install: hexId(2000) }), { secret: secretFor(77), ip: "198.51.100.1" })).status).toBe(200);
  });

  it("never stores the IP, only a salted hash", async () => {
    await post(upload(), { ip: "203.0.113.7" });
    const keys = (await env.DB.prepare("SELECT key FROM limits").all<{ key: string }>()).results.map((r) => r.key);
    expect(keys).toHaveLength(2);
    expect(keys.join()).not.toContain("203.0.113.7");
    expect(keys.find((k) => k.startsWith("ip:"))).toMatch(new RegExp(`^ip:[0-9a-f]{64}:${TODAY}$`));
  });

  it("a flood of 200 bogus uploads writes no rows", async () => {
    const bodies: (() => Promise<Response>)[] = [
      () => post("{bad json"),
      () => post(upload({ extra: 1 })),
      () => post(upload({ schema: 2 })),
      () => post(upload({ stretches: [stretch({ drops: [{ item: "A", times: 999, quantity: 999 }] })], maps: [] })),
      () => post(new Uint8Array([9, 9, 9])),
      () => post(upload(), { secret: null }),
      () => post(upload({ tracker: "0.0.0" })),
      () => post(upload({ stretches: [], maps: [] })),
    ];
    for (let i = 0; i < 200; i++) {
      const r = await bodies[i % bodies.length]!();
      expect(r.status === 400 || r.status === 200).toBe(true); // 200 only for "every record refused"
    }
    expect(await count("records")).toBe(0);
    expect(await count("installs")).toBe(0);
    expect(await count("limits")).toBe(0);
    expect(await count("salts")).toBeLessThanOrEqual(1);
  });

  it("a flood of 200 valid uploads from one IP stores at most the IP's daily limit", async () => {
    const statuses: number[] = [];
    for (let i = 0; i < 200; i++) {
      const r = await post(bigUpload(i, 1, 0, { install: hexId(5000 + i) }), { secret: secretFor(i + 1) });
      statuses.push(r.status);
    }
    expect(statuses.filter((s) => s === 200)).toHaveLength(IP_DAILY_LIMIT);
    expect(statuses.filter((s) => s === 429)).toHaveLength(200 - IP_DAILY_LIMIT);
    expect(await count("records")).toBe(IP_DAILY_LIMIT);
    expect(await count("installs")).toBe(IP_DAILY_LIMIT);
  });
});

describe("rows written per upload (free plan: 100,000 a day)", () => {
  it("is the install, the records and the two counters, as D1 counts them", async () => {
    const sizes: string[] = [];
    for (const [i, [s, m]] of [[0, 1], [10, 4], [60, 30]].entries()) {
      // First upload of an install (new install + counter rows), then a second one (updates).
      await post(bigUpload(100 + i, s!, m!, { install: hexId(300 + i) }), { secret: secretFor(i + 1) });
      const first = lastWrite.rowsWritten;
      await post(bigUpload(200 + i, s!, m!, { install: hexId(300 + i) }), { secret: secretFor(i + 1) });
      const second = lastWrite.rowsWritten;
      sizes.push(`${s! + m!} records: ${first} rows (new install), ${second} rows (returning)`);
      expect(lastWrite.statements).toBe(3);
      // Measured with local D1: 1 record 9 / 6, 14 records 34 / 32, 90 records 186 / 184 (each record is its row,
      // its unique-id index entry; the rest is the install row and the two counters, plus their keys when new).
      expect(first).toBeLessThanOrEqual(2 * (s! + m!) + 7);
      expect(second).toBeLessThanOrEqual(2 * (s! + m!) + 4);
    }
    expect(sizes).toHaveLength(3);
  });
});

describe("DEV_SEED (local seeding only)", () => {
  const seed = { DEV_SEED: "1" };
  const dayHeader = (day: string) => ({ "X-Dev-Received-Day": day });

  it("ignores X-Dev-Received-Day without DEV_SEED", async () => {
    const r = await post(upload(), { headers: dayHeader(addDays(TODAY, -5)) });
    expect(r.status).toBe(200);
    const row = await env.DB.prepare("SELECT received_day FROM records LIMIT 1").first();
    expect(row).toEqual({ received_day: TODAY });
    const install = await env.DB.prepare("SELECT first_day, last_day, days FROM installs").first();
    expect(install).toEqual({ first_day: TODAY, last_day: TODAY, days: 1 });
  });

  it("keeps the IP limit without DEV_SEED, even with the header", async () => {
    for (let i = 0; i < IP_DAILY_LIMIT; i++) await post(bigUpload(i + 1, 1, 0, { install: hexId(1000 + i) }), { secret: secretFor(i + 1) });
    const r = await post(bigUpload(999, 1, 0, { install: hexId(5000) }), { secret: secretFor(5000), headers: dayHeader(addDays(TODAY, -3)) });
    expect(r.status).toBe(429);
  });

  it("with DEV_SEED, takes the header as the received day for records, install days and limits", async () => {
    const d1 = addDays(TODAY, -6), d2 = addDays(TODAY, -4);
    await post(bigUpload(1, 1, 0), { env: seed, headers: dayHeader(d2) });
    await post(bigUpload(2, 1, 0), { env: seed, headers: dayHeader(d2) });
    await post(bigUpload(3, 1, 0), { env: seed, headers: dayHeader(d1) }); // older day, sent later: first_day moves back
    const install = await env.DB.prepare("SELECT first_day, last_day, days, uploads FROM installs").first();
    expect(install).toEqual({ first_day: d1, last_day: d2, days: 1, uploads: 3 });
    const days = (await env.DB.prepare("SELECT DISTINCT received_day AS d FROM records ORDER BY d").all()).results;
    expect(days).toEqual([{ d: d1 }, { d: d2 }]);
    expect(await count("limits", `key = 'i:${INSTALL}:${d2}'`)).toBe(1);
    expect(await count("limits", "key LIKE 'ip:%' AND key NOT LIKE 'ip:dev-seed:%'")).toBe(0);
  });

  it("with DEV_SEED, counts a later day as a new upload day", async () => {
    await post(bigUpload(1, 1, 0), { env: seed, headers: dayHeader(addDays(TODAY, -6)) });
    await post(bigUpload(2, 1, 0), { env: seed, headers: dayHeader(addDays(TODAY, -2)) });
    const install = await env.DB.prepare("SELECT days FROM installs").first();
    expect(install).toEqual({ days: 2 });
  });

  it("with DEV_SEED, lifts the IP limit but keeps the install's", async () => {
    for (let i = 0; i < IP_DAILY_LIMIT + 5; i++) {
      const r = await post(bigUpload(i + 1, 1, 0, { install: hexId(1000 + i) }), { secret: secretFor(i + 1), env: seed });
      expect(r.status).toBe(200);
    }
    for (let i = 0; i < INSTALL_DAILY_LIMIT; i++) await post(bigUpload(3000 + i, 1, 0), { env: seed });
    expect((await post(bigUpload(4000, 1, 0), { env: seed })).status).toBe(429);
  });

  it("with DEV_SEED, refuses a malformed day header", async () => {
    const r = await post(upload(), { env: seed, headers: dayHeader("2026-02-30") });
    expect(r.status).toBe(400);
    expect(await count("records")).toBe(0);
  });
});

describe("delete", () => {
  it("removes the install's records, keeps others, and blocks the id", async () => {
    await post(upload());
    await post(bigUpload(7, 2, 0, { install: hexId(42) }), { secret: secretFor(42) });
    const r = await deleteInstall(INSTALL);
    expect(r.status).toBe(204);
    expect(await count("records", `install_id = '${INSTALL}'`)).toBe(0);
    expect(await count("records")).toBe(2);
    expect(await env.DB.prepare("SELECT status FROM installs WHERE id = ?").bind(INSTALL).first()).toEqual({ status: "deleted" });

    const again = await post(bigUpload(8, 1, 0));
    expect(again.status).toBe(403);
    expect(await answer(again)).toEqual({ error: "install was deleted" });
    expect((await deleteInstall(INSTALL)).status).toBe(204); // idempotent
  });

  it("403 with the wrong secret, 400 without one", async () => {
    await post(upload());
    expect((await deleteInstall(INSTALL, "7".repeat(64))).status).toBe(403);
    expect((await deleteInstall(INSTALL, null)).status).toBe(400);
    expect(await count("records")).toBe(2);
  });

  it("204 for an install never seen, writing nothing", async () => {
    expect((await deleteInstall(hexId(9))).status).toBe(204);
    expect(await count("installs")).toBe(0);
    expect((await deleteInstall("not-an-id")).status).toBe(400);
  });
});

describe("daily cron", () => {
  it("drops limit counters and salts of other days, keeps today's", async () => {
    await env.DB.batch([
      env.DB.prepare("INSERT INTO limits (key, count) VALUES (?1, 3), (?2, 4), (?3, 5)").bind(
        `i:${INSTALL}:${addDays(TODAY, -1)}`, `ip:${"a".repeat(64)}:${addDays(TODAY, -2)}`, `i:${INSTALL}:${TODAY}`,
      ),
      env.DB.prepare("INSERT INTO salts (day, salt) VALUES (?1, 'old'), (?2, 'new')").bind(addDays(TODAY, -1), TODAY),
    ]);
    await worker.scheduled(createScheduledController({ scheduledTime: NOW, cron: "5 0 * * *" }), env);
    const keys = (await env.DB.prepare("SELECT key FROM limits").all<{ key: string }>()).results.map((r) => r.key);
    expect(keys).toEqual([`i:${INSTALL}:${TODAY}`]);
    expect((await env.DB.prepare("SELECT day FROM salts").all()).results).toEqual([{ day: TODAY }]);
  });
});
