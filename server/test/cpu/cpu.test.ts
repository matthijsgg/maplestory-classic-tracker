// CPU time of one upload's body reading (gunzip + UTF-8 + JSON.parse) and every check, for a body at the 256 KB cap.
// The Workers Free plan allows 10 ms CPU per request. Runs in Node (same V8 engine): the Workers runtime doesn't let
// a request measure its own time.
import { gzipSync } from "node:zlib";
import { expect, it } from "vitest";
import { MAX_COMPRESSED, MAX_DECOMPRESSED, readJsonBody } from "../../src/body";
import { utcDay } from "../../src/http";
import { validateUpload } from "../../src/validate";

const today = utcDay(new Date());
const hex = (n: number, len: number) => n.toString(16).padStart(len, "0");

function stretch(i: number, drops: number) {
  return {
    id: `${hex(7, 32)}-${i}`, version: 1, day: today, map: `Forest Up North ${i % 9}`, levelBand: 35, expMultiplier: 1,
    party: "solo", fullLoot: true,
    kills: Object.fromEntries(Array.from({ length: 40 }, (_, k) => [`Monster Number ${k} of Stretch ${i}`, 30])),
    unnamedKills: 10, missedKills: 20,
    drops: Array.from({ length: drops }, (_, k) => ({ item: `Some Fairly Long Item Name ${k}-${i}`, times: 10, quantity: 25 })),
    unidentifiedDrops: 5, mesoDrops: 900, mesos: 400_000,
  };
}
function mapStat(i: number) {
  return {
    id: `${hex(7, 32)}-m${i}`, day: today, map: `Forest Up North ${i}`, levelBand: 35, expMultiplier: 1, party: "solo",
    playMinutes: 48.2, exp: 152340, expApproximate: false, kills: 640, mesos: 22410, itemsNpcValue: 18000, potionCost: 4200,
  };
}

/** The largest valid upload under the decompressed cap: 30 mapStats and 60 stretches, drops filled up to the cap. */
function maxBody(): string {
  let drops = 80;
  for (;;) {
    const body = JSON.stringify({
      schema: 1, install: hex(1, 32), tracker: "0.5.0", gameData: "3.1", job: "spearman",
      stretches: Array.from({ length: 60 }, (_, i) => stretch(i, drops)),
      maps: Array.from({ length: 30 }, (_, i) => mapStat(i)),
    });
    if (body.length <= MAX_DECOMPRESSED) return body;
    drops--;
  }
}

it("reads and checks a max-size upload well within 10 ms of CPU", async () => {
  const json = maxBody();
  const gz = gzipSync(json);
  expect(json.length).toBeGreaterThan(MAX_DECOMPRESSED - 4096);
  expect(gz.length).toBeLessThanOrEqual(MAX_COMPRESSED);

  const checkMs: number[] = [];
  const once = async () => {
    const request = new Request("https://pool.test/api/v1/contributions", {
      method: "POST",
      headers: { "Content-Type": "application/json", "Content-Encoding": "gzip" },
      body: gz,
    });
    const t = performance.now();
    const body = await readJsonBody(request, false);
    const t1 = performance.now();
    const upload = validateUpload(body, { today, allowDevBuilds: false });
    const ms = performance.now() - t;
    checkMs.push(performance.now() - t1);
    expect(upload.rejected).toEqual([]);
    expect(upload.records).toHaveLength(90);
    return ms;
  };
  for (let i = 0; i < 10; i++) await once(); // warm up
  const times: number[] = [];
  for (let i = 0; i < 50; i++) times.push(await once());
  times.sort((a, b) => a - b);
  checkMs.sort((a, b) => a - b);
  const median = times[25]!;
  const p90 = times[45]!;
  console.log(`max-size upload (${json.length} B, ${gz.length} B gzipped): min ${times[0]!.toFixed(2)} ms, median ${median.toFixed(2)} ms, p90 ${p90.toFixed(2)} ms, max ${times[49]!.toFixed(2)} ms; checks alone median ${checkMs[checkMs.length >> 1]!.toFixed(2)} ms`);
  // Wall time in Node: other processes only ever add to it, so the fastest run is the fair measure of the work itself.
  // On the owner's PC (2026-12-30): fastest ~2.5-4 ms, median 3-5 ms (more when the PC is busy), checks alone ~1.4-2 ms.
  // A real upload is 1-3 KB, about 1% of this.
  expect(times[0]!).toBeLessThan(6);
});
