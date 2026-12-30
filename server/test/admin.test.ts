// Admin endpoints, health and routing.
import { describe, expect, it } from "vitest";
import { admin, bigUpload, call, hexId, INSTALL, post, secretFor, TODAY, upload, deleteInstall } from "./helpers";

async function exportLines(query: string): Promise<Record<string, unknown>[]> {
  const r = await admin("GET", `/api/v1/admin/export${query}`);
  expect(r.status).toBe(200);
  expect(r.headers.get("Content-Type")).toContain("application/x-ndjson");
  const text = new TextDecoder().decode(await r.arrayBuffer());
  expect(text.endsWith("\n")).toBe(true);
  return text.trimEnd().split("\n").map((l) => JSON.parse(l));
}

describe("admin auth", () => {
  const paths: [string, string, unknown?][] = [
    ["GET", "/api/v1/admin/export"],
    ["GET", "/api/v1/admin/installs"],
    ["POST", `/api/v1/admin/installs/${INSTALL}/status`, { status: "held" }],
  ];
  for (const [method, path, body] of paths) {
    it(`${method} ${path}: 401 without the token or with a wrong one`, async () => {
      const b = body === undefined ? undefined : JSON.stringify(body);
      expect((await call(method, path, { body: b })).status).toBe(401);
      expect((await call(method, path, { body: b, headers: { Authorization: "Bearer wrong-token" } })).status).toBe(401);
      expect((await call(method, path, { body: b, headers: { Authorization: "test-admin-token" } })).status).toBe(401);
      expect((await call(method, path, { body: b, headers: { Authorization: "Bearer test-admin-tokenX" } })).status).toBe(401);
      expect((await admin(method, path, body)).status).not.toBe(401);
    });
  }
});

describe("export", () => {
  it("pages with after and limit and ends with {next, more}", async () => {
    // 12 records over 3 installs, one with 2 upload days.
    await post(bigUpload(1, 3, 1)); // 4
    await post(bigUpload(2, 2, 2, { install: hexId(2), job: null }), { secret: secretFor(2) }); // 4
    await post(bigUpload(3, 4, 0, { install: hexId(3) }), { secret: secretFor(3), now: new Date(Date.now() - 86_400_000) });
    await post(bigUpload(4, 0, 1, { install: hexId(3) }), { secret: secretFor(3) }); // 4 + 1 = 13

    const page1 = await exportLines("?limit=5");
    expect(page1).toHaveLength(6);
    expect(page1[5]).toEqual({ next: page1[4]!.seq, more: true });
    expect(page1[0]).toMatchObject({
      kind: "stretch", install: INSTALL, installDays: 1, installStatus: "ok", receivedDay: TODAY, gameData: "3.1",
      tracker: "0.5.0", job: "spearman",
    });
    expect(Object.keys(page1[0]!)).toEqual([
      "seq", "kind", "install", "installDays", "installStatus", "receivedDay", "gameData", "tracker", "job", "record",
    ]);
    expect(page1[0]!.record).toEqual((bigUpload(1, 3, 1).stretches as unknown[])[0]);

    const page2 = await exportLines(`?after=${page1[5]!.next}&limit=5`);
    const page3 = await exportLines(`?after=${page2[5]!.next}&limit=5`);
    expect(page3).toHaveLength(4);
    expect(page3[3]).toEqual({ next: page3[2]!.seq, more: false });
    const all = [...page1.slice(0, 5), ...page2.slice(0, 5), ...page3.slice(0, 3)];
    const seqs = all.map((l) => l.seq as number);
    expect(seqs).toEqual([...seqs].sort((a, b) => a - b));
    expect(new Set(seqs).size).toBe(13);
    expect(all.filter((l) => l.install === hexId(3)).every((l) => l.installDays === 2)).toBe(true);
    expect(all.filter((l) => l.install === hexId(2)).every((l) => l.job === null)).toBe(true);

    const end = await exportLines(`?after=${page3[3]!.next}`);
    expect(end).toEqual([{ next: page3[3]!.next, more: false }]);
    expect(await exportLines("")).toHaveLength(14); // default limit 5,000
  });

  it("shows held installs' status and leaves deleted installs' records out", async () => {
    await post(upload());
    await post(bigUpload(2, 1, 0, { install: hexId(2) }), { secret: secretFor(2) });
    await admin("POST", `/api/v1/admin/installs/${hexId(2)}/status`, { status: "held" });
    await post(bigUpload(3, 1, 0, { install: hexId(3) }), { secret: secretFor(3) });
    await deleteInstall(hexId(3), secretFor(3));
    const lines = await exportLines("");
    expect(lines.slice(0, -1).map((l) => [l.install, l.installStatus])).toEqual([
      [INSTALL, "ok"], [INSTALL, "ok"], [hexId(2), "held"],
    ]);
  });

  it("refuses a bad after or limit", async () => {
    for (const q of ["?limit=0", "?limit=5001", "?limit=abc", "?after=-1", "?after=1.5"]) {
      expect((await admin("GET", `/api/v1/admin/export${q}`)).status, q).toBe(400);
    }
    expect((await admin("GET", "/api/v1/admin/export?limit=5000&after=0")).status).toBe(200);
  });
});

describe("installs", () => {
  it("lists every install with its counts and status", async () => {
    await post(upload());
    await post(bigUpload(2, 1, 0));
    const r = await admin("GET", "/api/v1/admin/installs");
    expect(await r.json()).toEqual([{ id: INSTALL, firstDay: TODAY, lastDay: TODAY, days: 1, uploads: 2, status: "ok" }]);
  });

  it("sets a status, and refuses bad ones", async () => {
    await post(upload());
    const path = `/api/v1/admin/installs/${INSTALL}/status`;
    const r = await admin("POST", path, { status: "held" });
    expect(r.status).toBe(200);
    expect(await r.json()).toMatchObject({ id: INSTALL, status: "held" });
    expect((await admin("POST", path, { status: "ok" })).status).toBe(200);
    expect((await admin("POST", path, { status: "deleted" })).status).toBe(400);
    expect((await admin("POST", path, { status: "banned", why: "x" })).status).toBe(400);
    expect((await admin("POST", path, "banned")).status).toBe(400);
    expect((await admin("POST", `/api/v1/admin/installs/${hexId(1)}/status`, { status: "banned" })).status).toBe(404);
    expect((await admin("POST", "/api/v1/admin/installs/xyz/status", { status: "banned" })).status).toBe(400);
    await deleteInstall(INSTALL);
    expect((await admin("POST", path, { status: "ok" })).status).toBe(409);
  });
});

describe("routing", () => {
  it("health", async () => {
    const r = await call("GET", "/api/health");
    expect(r.status).toBe(200);
    expect(await r.json()).toEqual({ ok: true, schema: 1 });
  });

  it("404 for unknown API paths, 405 for wrong methods", async () => {
    expect((await call("GET", "/api/v2/contributions")).status).toBe(404);
    const r = await call("GET", "/api/v1/contributions");
    expect(r.status).toBe(405);
    expect(r.headers.get("Allow")).toBe("POST");
    expect((await call("POST", "/api/health")).status).toBe(405);
    expect((await call("GET", `/api/v1/installs/${INSTALL}`)).status).toBe(405);
    expect((await admin("DELETE", "/api/v1/admin/export")).status).toBe(405);
  });
});
