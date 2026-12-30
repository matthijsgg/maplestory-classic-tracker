// Every check of CONTRACT.md section 1, each with a passing and a failing case, on validateUpload directly.
import { describe, expect, it } from "vitest";
import { EnvelopeError, validateUpload } from "../src/validate";
import { addDays, mapStat, stretch, TODAY, upload } from "./helpers";

const opts = { today: TODAY, allowDevBuilds: false };
const check = (body: unknown, o = opts) => validateUpload(body, o);

function envelopeError(body: unknown, o = opts): string {
  try {
    check(body, o);
  } catch (e) {
    if (e instanceof EnvelopeError) return e.message;
    throw e;
  }
  return "(accepted)";
}

/** The reason one stretch / mapStat gets, or null when accepted. */
function stretchReason(over: Record<string, unknown>): string | null {
  const r = check(upload({ stretches: [stretch(over)], maps: [] }));
  return r.rejected[0]?.reason ?? null;
}
function mapReason(over: Record<string, unknown>): string | null {
  const r = check(upload({ stretches: [], maps: [mapStat(over)] }));
  return r.rejected[0]?.reason ?? null;
}

const many = <T>(n: number, f: (i: number) => T) => Array.from({ length: n }, (_, i) => f(i));

describe("the example upload", () => {
  it("is accepted whole, with the record stored as compact JSON", () => {
    const r = check(upload());
    expect(r.rejected).toEqual([]);
    expect(r.records.map((x) => x.kind)).toEqual(["stretch", "mapStat"]);
    expect(JSON.parse(r.records[0]!.body)).toEqual(stretch());
    expect(r.records[0]!.body).toBe(JSON.stringify(stretch()));
    expect(r).toMatchObject({ install: upload().install, tracker: "0.5.0", gameData: "3.1", job: "spearman" });
  });
});

describe("envelope (whole upload refused)", () => {
  const cases: [string, Record<string, unknown>, Record<string, unknown>, string][] = [
    ["schema", { schema: 1 }, { schema: 2 }, "bad schema"],
    ["install", { install: "0123456789abcdef0123456789abcdef" }, { install: "0123456789ABCDEF0123456789ABCDEF" }, "bad install"],
    ["install length", { install: "a".repeat(32) }, { install: "a".repeat(31) }, "bad install"],
    ["tracker", { tracker: "12.345.6789" }, { tracker: "1.2" }, "bad tracker"],
    ["tracker length", { tracker: "1234567.123.1234" }, { tracker: "1234567.1234.1234" }, "bad tracker"],
    ["gameData", { gameData: "3.1.2.4" }, { gameData: "3.1.2.4.5" }, "bad gameData"],
    ["gameData text", { gameData: "3" }, { gameData: "v3" }, "bad gameData"],
    ["job key", { job: "swordsman" }, { job: "warrior" }, "bad job"],
    ["job null", { job: null }, { job: 7 }, "bad job"],
    ["stretches size", { stretches: many(60, (i) => stretch({ id: `${"a".repeat(32)}-${i}` })) }, { stretches: many(61, () => stretch()) }, "too many stretches"],
    ["maps size", { maps: many(30, (i) => mapStat({ id: `${"a".repeat(32)}-m${i}` })) }, { maps: many(31, () => mapStat()) }, "too many maps"],
    ["one list may be empty", { stretches: [] }, { stretches: [], maps: [] }, "nothing to store"],
    ["stretches type", { stretches: [stretch()] }, { stretches: {} }, "stretches must be an array"],
    ["record type", { maps: [mapStat()] }, { maps: [1] }, "maps[0] must be an object"],
  ];
  for (const [name, good, bad, message] of cases) {
    it(name, () => {
      expect(envelopeError(upload(good))).toBe("(accepted)");
      expect(envelopeError(upload(bad))).toBe(message);
    });
  }

  it("refuses tracker 0.0.0 unless ALLOW_DEV_BUILDS", () => {
    expect(envelopeError(upload({ tracker: "0.0.0" }))).toBe("development builds can't upload");
    expect(envelopeError(upload({ tracker: "0.0.0" }), { ...opts, allowDevBuilds: true })).toBe("(accepted)");
  });

  it("refuses a missing envelope field", () => {
    const { job: _, ...noJob } = upload();
    expect(envelopeError(noJob)).toBe("missing job");
    const { maps: __, ...noMaps } = upload();
    expect(envelopeError(noMaps)).toBe("missing maps");
  });

  it("refuses a body that isn't an object", () => {
    expect(envelopeError([upload()])).toBe("body must be a JSON object");
    expect(envelopeError(null)).toBe("body must be a JSON object");
  });

  it("refuses an unknown field anywhere", () => {
    expect(envelopeError(upload({ server: "Zenith" }))).toBe("unknown field: upload.server");
    expect(envelopeError(upload({ stretches: [stretch({ character: "x" })] }))).toBe("unknown field: stretches[0].character");
    expect(envelopeError(upload({ maps: [mapStat(), mapStat({ time: "12:00" })] }))).toBe("unknown field: maps[1].time");
    expect(envelopeError(upload({ stretches: [stretch({ drops: [{ item: "A", times: 1, quantity: 1, at: 3 }] })] }))).toBe(
      "unknown field: stretches[0].drops[0].at",
    );
  });
});

describe("stretch (that record refused)", () => {
  const cases: [string, Record<string, unknown>, Record<string, unknown>, string][] = [
    ["id", { id: `${"0".repeat(32)}-9999` }, { id: `${"0".repeat(32)}-10000` }, "bad id"],
    ["id form", { id: `${"0".repeat(32)}-0` }, { id: `${"0".repeat(32)}-m0` }, "bad id"],
    ["version", { version: 1 }, { version: 2 }, "bad version"],
    ["day valid", { day: TODAY }, { day: "2026-02-30" }, "bad day"],
    ["day format", { day: TODAY }, { day: "2026-1-05" }, "bad day"],
    ["day 30 days back", { day: addDays(TODAY, -30) }, { day: addDays(TODAY, -31) }, "day out of range"],
    ["day 1 ahead", { day: addDays(TODAY, 1) }, { day: addDays(TODAY, 2) }, "day out of range"],
    ["map length", { map: "M".repeat(60) }, { map: "M".repeat(61) }, "bad map"],
    ["map empty", { map: "M" }, { map: "" }, "bad map"],
    ["map printable", { map: "Ellinia: Tree Dungeon" }, { map: "Ellinia\nTree" }, "bad map"],
    ["map code points", { map: "🍄".repeat(60) }, { map: "🍄".repeat(61) }, "bad map"],
    ["levelBand null", { levelBand: null }, { levelBand: 37 }, "bad levelBand"],
    ["levelBand range", { levelBand: 200 }, { levelBand: 205 }, "bad levelBand"],
    ["levelBand zero", { levelBand: 0 }, { levelBand: -5 }, "bad levelBand"],
    ["expMultiplier", { expMultiplier: 1.5 }, { expMultiplier: 0.5 }, "bad expMultiplier"],
    ["expMultiplier max", { expMultiplier: 5 }, { expMultiplier: 5.01 }, "bad expMultiplier"],
    ["party", { party: "unknown" }, { party: "guild" }, "bad party"],
    ["fullLoot", { fullLoot: false }, { fullLoot: "yes" }, "bad fullLoot"],
    ["kills empty", { kills: { A: 1 }, mesoDrops: 0, mesos: 0 }, { kills: {} }, "no kills"],
    ["kills entries", { kills: Object.fromEntries(many(40, (i) => [`M${i}`, 1])) }, { kills: Object.fromEntries(many(41, (i) => [`M${i}`, 1])) }, "too many monsters"],
    ["kill name length", { kills: { ["N".repeat(80)]: 50 } }, { kills: { ["N".repeat(81)]: 50 } }, "bad monster name"],
    ["kill name printable", { kills: { "Curse Eye or Cold Eye": 50 } }, { kills: { "Curse\u0000Eye": 50 } }, "bad monster name"],
    ["kill count", { kills: { A: 1 }, mesoDrops: 0, mesos: 0 }, { kills: { A: 0 } }, "bad kill count"],
    ["kill count integer", { kills: { A: 2 }, mesoDrops: 0, mesos: 0 }, { kills: { A: 1.5 } }, "bad kill count"],
    ["kill sum", { kills: { A: 600, B: 600 }, drops: [] }, { kills: { A: 600, B: 601 }, drops: [] }, "too many kills"],
    ["unnamedKills", { unnamedKills: 0 }, { unnamedKills: -1 }, "bad unnamedKills"],
    ["unnamedKills bound", { kills: { A: 10 }, unnamedKills: 40 }, { kills: { A: 10 }, unnamedKills: 41 }, "too many unnamed kills"],
    ["missedKills null", { missedKills: null }, { missedKills: -1 }, "bad missedKills"],
    ["missedKills bound", { missedKills: 1200 }, { missedKills: 1201 }, "bad missedKills"],
    ["drops entries", { kills: { A: 1000 }, drops: many(80, (i) => ({ item: `I${i}`, times: 1, quantity: 1 })) }, { kills: { A: 1000 }, drops: many(81, (i) => ({ item: `I${i}`, times: 1, quantity: 1 })) }, "too many drop entries"],
    ["drop item unique", { drops: [{ item: "A", times: 1, quantity: 1 }, { item: "B", times: 1, quantity: 1 }] }, { drops: [{ item: "A", times: 1, quantity: 1 }, { item: "A", times: 1, quantity: 1 }] }, "item listed twice"],
    ["drop item name", { drops: [{ item: "I".repeat(80), times: 1, quantity: 1 }] }, { drops: [{ item: "", times: 1, quantity: 1 }] }, "bad item name"],
    ["drop times", { drops: [{ item: "A", times: 1, quantity: 1 }] }, { drops: [{ item: "A", times: 0, quantity: 0 }] }, "bad drop times"],
    ["drop quantity >= times", { drops: [{ item: "A", times: 3, quantity: 3 }] }, { drops: [{ item: "A", times: 3, quantity: 2 }] }, "bad drop quantity"],
    ["drop quantity <= times x 300", { drops: [{ item: "A", times: 2, quantity: 600 }] }, { drops: [{ item: "A", times: 2, quantity: 601 }] }, "bad drop quantity"],
    ["drop not an object", { drops: [] }, { drops: ["A"] }, "bad drop"],
    // kills read 52 + 2 unnamed, missed 3: 57 kills -> at most 57 * 3 + 5 = 176 pickups.
    ["drops exceed kills", { drops: [{ item: "A", times: 176, quantity: 176 }] }, { drops: [{ item: "A", times: 100, quantity: 100 }, { item: "B", times: 77, quantity: 77 }] }, "drops exceed kills"],
    ["drops bound, missed null", { missedKills: null, drops: [{ item: "A", times: 167, quantity: 167 }] }, { missedKills: null, drops: [{ item: "A", times: 168, quantity: 168 }] }, "drops exceed kills"],
    ["unidentifiedDrops", { unidentifiedDrops: 0 }, { unidentifiedDrops: -1 }, "bad unidentifiedDrops"],
    ["unidentifiedDrops bound", { unidentifiedDrops: 176 }, { unidentifiedDrops: 177 }, "unidentified drops exceed kills"],
    ["mesoDrops", { mesoDrops: 0, mesos: 0 }, { mesoDrops: -1 }, "bad mesoDrops"],
    ["mesoDrops bound", { mesoDrops: 62 }, { mesoDrops: 63 }, "meso drops exceed kills"],
    ["mesos", { mesos: 0 }, { mesos: 1.5 }, "bad mesos"],
    ["mesos bound", { mesoDrops: 2, mesos: 100_000 }, { mesoDrops: 2, mesos: 100_001 }, "mesos exceed meso drops"],
  ];
  for (const [name, good, bad, reason] of cases) {
    it(name, () => {
      expect(stretchReason(good)).toBeNull();
      expect(stretchReason(bad)).toBe(reason);
    });
  }

  it("refuses a missing field by name", () => {
    const { missedKills: _, ...rest } = stretch();
    const r = check(upload({ stretches: [rest], maps: [] }));
    expect(r.rejected).toEqual([{ id: stretch().id, reason: "missing missedKills" }]);
  });
});

describe("mapStat (that record refused)", () => {
  const cases: [string, Record<string, unknown>, Record<string, unknown>, string][] = [
    ["id", { id: `${"f".repeat(32)}-m999` }, { id: `${"f".repeat(32)}-m1000` }, "bad id"],
    ["id form", { id: `${"f".repeat(32)}-m1` }, { id: `${"f".repeat(32)}-1` }, "bad id"],
    ["day", { day: addDays(TODAY, -30) }, { day: addDays(TODAY, -31) }, "day out of range"],
    ["map", { map: "Ant Tunnel I" }, { map: 5 }, "bad map"],
    ["levelBand", { levelBand: 10 }, { levelBand: 12 }, "bad levelBand"],
    ["party", { party: "party" }, { party: "" }, "bad party"],
    ["expMultiplier null", { expMultiplier: null }, { expMultiplier: 6 }, "bad expMultiplier"],
    ["playMinutes", { playMinutes: 0.1, exp: 0, kills: 0, mesos: 0 }, { playMinutes: 0 }, "bad playMinutes"],
    ["playMinutes max", { playMinutes: 1440 }, { playMinutes: 1440.5 }, "bad playMinutes"],
    ["exp", { exp: 0 }, { exp: -1 }, "bad exp"],
    ["exp per minute", { playMinutes: 10, exp: 2_000_000 }, { playMinutes: 10, exp: 2_000_001 }, "exp per hour too high"],
    ["expApproximate", { expApproximate: true }, { expApproximate: 1 }, "bad expApproximate"],
    ["kills", { kills: 0 }, { kills: -1 }, "bad kills"],
    ["kills bound", { playMinutes: 10, kills: 1200 }, { playMinutes: 10, kills: 1201 }, "kills per hour too high"],
    ["mesos", { mesos: 0 }, { mesos: "5" }, "bad mesos"],
    ["mesos bound", { playMinutes: 10, mesos: 1_000_000 }, { playMinutes: 10, mesos: 1_000_001 }, "mesos per hour too high"],
    ["itemsNpcValue", { itemsNpcValue: 0 }, { itemsNpcValue: -3 }, "bad itemsNpcValue"],
    ["potionCost", { potionCost: 0 }, { potionCost: null }, "bad potionCost"],
  ];
  for (const [name, good, bad, reason] of cases) {
    it(name, () => {
      expect(mapReason(good)).toBeNull();
      expect(mapReason(bad)).toBe(reason);
    });
  }
});

describe("per-record rejection", () => {
  it("keeps the good records and lists the refused ones with their ids", () => {
    const good = stretch({ id: `${"1".repeat(32)}-1` });
    const bad = stretch({ id: `${"1".repeat(32)}-2`, drops: [{ item: "A", times: 500, quantity: 500 }] });
    const r = check(upload({ stretches: [good, bad], maps: [mapStat({ playMinutes: -1 })] }));
    expect(r.records.map((x) => x.id)).toEqual([good.id]);
    expect(r.rejected).toEqual([
      { id: bad.id, reason: "drops exceed kills" },
      { id: mapStat().id, reason: "bad playMinutes" },
    ]);
  });

  it("reports a record without a string id as id null", () => {
    const r = check(upload({ stretches: [stretch({ id: 5 })] }));
    expect(r.rejected).toEqual([{ id: null, reason: "bad id" }]);
  });
});
