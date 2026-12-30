// Every check of docs/shared-data/CONTRACT.md section 1, by hand (no schema library: 10 ms CPU per request).
// An unknown field anywhere, or a wrong envelope, refuses the whole upload (EnvelopeError -> 400).
// A failing check on one stretch or mapStat refuses that record only.

import { addDays } from "./http";
import { JOB_KEYS } from "./jobs";

export class EnvelopeError extends Error {}

export type Kind = "stretch" | "mapStat";

export interface ValidRecord {
  id: string;
  kind: Kind;
  day: string;
  map: string;
  levelBand: number | null;
  party: string;
  /** The record as received, compact JSON. */
  body: string;
}

export interface Rejection {
  id: string | null;
  reason: string;
}

export interface Upload {
  install: string;
  tracker: string;
  gameData: string;
  job: string | null;
  records: ValidRecord[];
  rejected: Rejection[];
}

export interface ValidateOptions {
  /** The server's UTC day. */
  today: string;
  allowDevBuilds: boolean;
}

const ENVELOPE_FIELDS = new Set(["schema", "install", "tracker", "gameData", "job", "stretches", "maps"]);
const STRETCH_FIELDS = new Set([
  "id", "version", "day", "map", "levelBand", "expMultiplier", "party", "fullLoot", "kills", "unnamedKills",
  "missedKills", "drops", "unidentifiedDrops", "mesoDrops", "mesos",
]);
const DROP_FIELDS = new Set(["item", "times", "quantity"]);
const MAP_FIELDS = new Set([
  "id", "day", "map", "levelBand", "expMultiplier", "party", "playMinutes", "exp", "expApproximate", "kills",
  "mesos", "itemsNpcValue", "potionCost",
]);
const PARTIES = new Set(["solo", "party", "unknown"]);

const INSTALL_RE = /^[0-9a-f]{32}$/;
const TRACKER_RE = /^\d+\.\d+\.\d+$/;
const GAME_DATA_RE = /^\d+(\.\d+){0,3}$/;
const STRETCH_ID_RE = /^[0-9a-f]{32}-\d{1,4}$/;
const MAP_ID_RE = /^[0-9a-f]{32}-m\d{1,3}$/;
const DAY_RE = /^(\d{4})-(\d{2})-(\d{2})$/;
// Printable: no control, format, surrogate, private-use or unassigned code points, no line/paragraph separators.
const PRINTABLE_RE = /^[^\p{C}\p{Zl}\p{Zp}]+$/u;

const MAX_STRETCHES = 60;
const MAX_MAPS = 30;
const MAX_KILL_ENTRIES = 40;
const MAX_KILLS = 1_200;
const MAX_DROP_ENTRIES = 80;
const MAX_NAME = 80;
const MAX_MAP_NAME = 60;

type Obj = Record<string, unknown>;

function isObject(v: unknown): v is Obj {
  return typeof v === "object" && v !== null && !Array.isArray(v);
}

function isInt(v: unknown): v is number {
  return typeof v === "number" && Number.isSafeInteger(v);
}

function isNumber(v: unknown): v is number {
  return typeof v === "number" && Number.isFinite(v);
}

/** 1..max printable characters (code points). */
export function isName(v: unknown, max: number): v is string {
  if (typeof v !== "string" || v.length === 0 || v.length > max * 2) return false;
  if (v.length > max) {
    let n = 0;
    for (const _ of v) if (++n > max) return false;
  }
  return PRINTABLE_RE.test(v);
}

export function isValidDay(v: unknown): v is string {
  if (typeof v !== "string") return false;
  const m = DAY_RE.exec(v);
  if (!m) return false;
  const y = Number(m[1]), mo = Number(m[2]), d = Number(m[3]);
  const t = new Date(Date.UTC(y, mo - 1, d));
  return t.getUTCFullYear() === y && t.getUTCMonth() === mo - 1 && t.getUTCDate() === d;
}

function bad(field: string, v: unknown): string {
  return v === undefined ? `missing ${field}` : `bad ${field}`;
}

function checkKeys(o: Obj, allowed: Set<string>, where: string): void {
  for (const k in o) {
    if (!allowed.has(k)) throw new EnvelopeError(`unknown field: ${where}.${k}`);
  }
}

interface Window {
  minDay: string;
  maxDay: string;
}

/** day, map, levelBand, party: the same in both record kinds. */
function checkCommon(r: Obj, w: Window): string | null {
  if (!isValidDay(r.day)) return bad("day", r.day);
  if (r.day < w.minDay || r.day > w.maxDay) return "day out of range";
  if (!isName(r.map, MAX_MAP_NAME)) return bad("map", r.map);
  const lb = r.levelBand;
  if (lb !== null && !(isInt(lb) && lb >= 0 && lb <= 200 && lb % 5 === 0)) return bad("levelBand", lb);
  if (typeof r.party !== "string" || !PARTIES.has(r.party)) return bad("party", r.party);
  return null;
}

function checkStretch(r: Obj, w: Window): string | null {
  if (typeof r.id !== "string" || !STRETCH_ID_RE.test(r.id)) return bad("id", r.id);
  if (r.version !== 1) return bad("version", r.version);
  const common = checkCommon(r, w);
  if (common) return common;
  const em = r.expMultiplier;
  if (!isNumber(em) || em < 1 || em > 5) return bad("expMultiplier", em);
  if (typeof r.fullLoot !== "boolean") return bad("fullLoot", r.fullLoot);

  const kills = r.kills;
  if (!isObject(kills)) return bad("kills", kills);
  let named = 0;
  let entries = 0;
  for (const name in kills) {
    if (++entries > MAX_KILL_ENTRIES) return "too many monsters";
    if (!isName(name, MAX_NAME)) return "bad monster name";
    const n = kills[name];
    if (!isInt(n) || n < 1) return "bad kill count";
    named += n;
  }
  if (entries === 0) return "no kills";
  if (named > MAX_KILLS) return "too many kills";

  const unnamed = r.unnamedKills;
  if (!isInt(unnamed) || unnamed < 0) return bad("unnamedKills", unnamed);
  if (unnamed > named * 4) return "too many unnamed kills";
  const missed = r.missedKills;
  if (missed !== null && !(isInt(missed) && missed >= 0 && missed <= MAX_KILLS)) return bad("missedKills", missed);

  const killsSeen = named + unnamed + (missed ?? 0); // kills read + missed
  const pickupCap = killsSeen * 3 + 5;

  const drops = r.drops;
  if (!Array.isArray(drops)) return bad("drops", drops);
  if (drops.length > MAX_DROP_ENTRIES) return "too many drop entries";
  const items = new Set<string>();
  let times = 0;
  for (const d of drops) {
    if (!isObject(d)) return "bad drop";
    if (!isName(d.item, MAX_NAME)) return "bad item name";
    if (items.has(d.item)) return "item listed twice";
    items.add(d.item);
    const t = d.times, q = d.quantity;
    if (!isInt(t) || t < 1) return "bad drop times";
    if (!isInt(q) || q < t || q > t * 300) return "bad drop quantity";
    times += t;
  }
  if (times > pickupCap) return "drops exceed kills";

  const unidentified = r.unidentifiedDrops;
  if (!isInt(unidentified) || unidentified < 0) return bad("unidentifiedDrops", unidentified);
  if (unidentified > pickupCap) return "unidentified drops exceed kills";
  const mesoDrops = r.mesoDrops;
  if (!isInt(mesoDrops) || mesoDrops < 0) return bad("mesoDrops", mesoDrops);
  if (mesoDrops > killsSeen + 5) return "meso drops exceed kills";
  const mesos = r.mesos;
  if (!isInt(mesos) || mesos < 0) return bad("mesos", mesos);
  if (mesos > mesoDrops * 50_000) return "mesos exceed meso drops";
  return null;
}

function checkMapStat(r: Obj, w: Window): string | null {
  if (typeof r.id !== "string" || !MAP_ID_RE.test(r.id)) return bad("id", r.id);
  const common = checkCommon(r, w);
  if (common) return common;
  const em = r.expMultiplier;
  if (em !== null && !(isNumber(em) && em >= 1 && em <= 5)) return bad("expMultiplier", em);
  const minutes = r.playMinutes;
  if (!isNumber(minutes) || minutes <= 0 || minutes > 1_440) return bad("playMinutes", minutes);
  const exp = r.exp;
  if (!isInt(exp) || exp < 0) return bad("exp", exp);
  if (exp / minutes > 200_000) return "exp per hour too high";
  if (typeof r.expApproximate !== "boolean") return bad("expApproximate", r.expApproximate);
  const kills = r.kills;
  if (!isInt(kills) || kills < 0) return bad("kills", kills);
  if (kills > minutes * 120) return "kills per hour too high";
  const mesos = r.mesos;
  if (!isInt(mesos) || mesos < 0) return bad("mesos", mesos);
  if (mesos > minutes * 100_000) return "mesos per hour too high";
  if (!isInt(r.itemsNpcValue) || r.itemsNpcValue < 0) return bad("itemsNpcValue", r.itemsNpcValue);
  if (!isInt(r.potionCost) || r.potionCost < 0) return bad("potionCost", r.potionCost);
  return null;
}

function recordList(env: Obj, field: "stretches" | "maps", max: number, allowed: Set<string>): Obj[] {
  const list = env[field];
  if (!Array.isArray(list)) throw new EnvelopeError(list === undefined ? `missing ${field}` : `${field} must be an array`);
  if (list.length > max) throw new EnvelopeError(`too many ${field}`);
  for (let i = 0; i < list.length; i++) {
    const r = list[i];
    if (!isObject(r)) throw new EnvelopeError(`${field}[${i}] must be an object`);
    checkKeys(r, allowed, `${field}[${i}]`);
    if (field === "stretches" && Array.isArray(r.drops)) {
      for (let j = 0; j < r.drops.length; j++) {
        const d = r.drops[j];
        if (isObject(d)) checkKeys(d, DROP_FIELDS, `${field}[${i}].drops[${j}]`);
      }
    }
  }
  return list as Obj[];
}

/** Checks a parsed upload body. Throws EnvelopeError when the whole upload is refused. */
export function validateUpload(value: unknown, options: ValidateOptions): Upload {
  if (!isObject(value)) throw new EnvelopeError("body must be a JSON object");
  checkKeys(value, ENVELOPE_FIELDS, "upload");
  const stretches = recordList(value, "stretches", MAX_STRETCHES, STRETCH_FIELDS);
  const maps = recordList(value, "maps", MAX_MAPS, MAP_FIELDS);

  if (value.schema !== 1) throw new EnvelopeError(bad("schema", value.schema));
  const install = value.install;
  if (typeof install !== "string" || !INSTALL_RE.test(install)) throw new EnvelopeError(bad("install", install));
  const tracker = value.tracker;
  if (typeof tracker !== "string" || tracker.length > 16 || !TRACKER_RE.test(tracker))
    throw new EnvelopeError(bad("tracker", tracker));
  if (tracker === "0.0.0" && !options.allowDevBuilds) throw new EnvelopeError("development builds can't upload");
  const gameData = value.gameData;
  if (typeof gameData !== "string" || !GAME_DATA_RE.test(gameData)) throw new EnvelopeError(bad("gameData", gameData));
  const job = value.job;
  if (job !== null && !(typeof job === "string" && JOB_KEYS.has(job))) throw new EnvelopeError(bad("job", job));
  if (stretches.length === 0 && maps.length === 0) throw new EnvelopeError("nothing to store");

  const w: Window = { minDay: addDays(options.today, -30), maxDay: addDays(options.today, 1) };
  const records: ValidRecord[] = [];
  const rejected: Rejection[] = [];
  const take = (r: Obj, kind: Kind, reason: string | null) => {
    if (reason !== null) {
      rejected.push({ id: typeof r.id === "string" ? r.id.slice(0, 40) : null, reason });
      return;
    }
    records.push({
      id: r.id as string,
      kind,
      day: r.day as string,
      map: r.map as string,
      levelBand: r.levelBand as number | null,
      party: r.party as string,
      body: JSON.stringify(r),
    });
  };
  for (const r of stretches) take(r, "stretch", checkStretch(r, w));
  for (const r of maps) take(r, "mapStat", checkMapStat(r, w));
  return { install, tracker, gameData, job: job as string | null, records, rejected };
}
