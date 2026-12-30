// Writes a hand-made, deterministic data set into fixture/data/v1/, following docs/shared-data/CONTRACT.md section 4,
// plus placeholder icons into fixture/img/ (the aggregator serves the real ones at /img/mob/{id}.png and
// /img/item/{id}.png), and copies both into public/, which the site serves and which git ignores (the aggregator's
// real or dummy output, with Nexon's art, goes there too and must never be committed).
//
//   npm run fixture                      write fixture/ and copy it into public/data and public/img
//   node scripts/make-fixture.mjs --copy only copy fixture/ into public/ (after the aggregator's output was there)
//
// A ".fixture" file marks the copied folders: the aggregator replaces such a folder whole, so no placeholder disc
// stands in for a real icon. Same input, same output: a seeded random generator, no clock (generatedAt is fixed).

import { cpSync, existsSync, mkdirSync, rmSync, writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { deflateSync } from 'node:zlib';

const WEB = join(dirname(fileURLToPath(import.meta.url)), '..');
const FIXTURE = join(WEB, 'fixture');
const PUBLIC = join(WEB, 'public');
const OUT = join(FIXTURE, 'data', 'v1');
const IMG = join(FIXTURE, 'img');
const MARKER = '.fixture';

/**
 * EXP from each level to the next, levels 1–99: a copy of src/MapleTracker.Core/Tracking/ExpTable.cs (meta.expTable,
 * CONTRACT §4.1). The aggregator writes it from Core itself.
 */
const EXP_TABLE = [
  15, 34, 57, 92, 135, 372, 560, 840, 1242, 1716,
  2360, 3216, 4200, 5460, 7050, 8840, 11040, 13716, 16680, 20216,
  24402, 28980, 34320, 40512, 47216, 54900, 63666, 73080, 83720, 95700,
  108480, 122760, 138666, 155540, 174216, 194832, 216600, 240500, 266682, 294216,
  324240, 356916, 391160, 428280, 468450, 510420, 555680, 604416, 655200, 709716,
  748608, 789631, 832902, 878545, 926689, 977471, 1031036, 1087536, 1147132, 1209994,
  1276301, 1346242, 1420016, 1497832, 1579913, 1666492, 1757815, 1854143, 1955750, 2062925,
  2175973, 2295216, 2420993, 2553663, 2693603, 2841212, 2996910, 3161140, 3334370, 3517093,
  3709829, 3913127, 4127566, 4353756, 4592341, 4844001, 5109452, 5389449, 5684790, 11938059,
  25069923, 52646838, 110558359, 232172553, 487562361, 1023880958, 2150150011, 4515315023, 9482161548,
];

/** public/data and public/img become the fixture's, whatever was there. */
function copyIntoPublic() {
  for (const sub of ['data', 'img']) {
    rmSync(join(PUBLIC, sub), { recursive: true, force: true });
    cpSync(join(FIXTURE, sub), join(PUBLIC, sub), { recursive: true });
  }
  console.log(`Copied ${FIXTURE} into ${join(PUBLIC, 'data')} and ${join(PUBLIC, 'img')}`);
}

if (process.argv.includes('--copy')) {
  if (!existsSync(OUT)) throw new Error(`No fixture at ${OUT}: run without --copy first.`);
  copyIntoPublic();
  process.exit(0);
}
const GENERATED_AT = '2026-12-30T04:00:00Z';
const GAME_DATA = '3.1';
const MIN_PLAYERS = 3;
const MIN_DAYS = 2;

// ---------------------------------------------------------------- helpers

function mulberry32(seed) {
  return () => {
    seed |= 0;
    seed = (seed + 0x6d2b79f5) | 0;
    let t = Math.imul(seed ^ (seed >>> 15), 1 | seed);
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}
const rand = mulberry32(20261230);
const between = (a, b) => a + (b - a) * rand();
const intBetween = (a, b) => Math.floor(between(a, b + 1));

/** CONTRACT §0: lowercase, runs of non a–z0–9 become one '-', trimmed. */
function key(name) {
  return name
    .toLowerCase()
    .replace(/[^a-z0-9]+/g, '-')
    .replace(/^-+|-+$/g, '');
}

/** Rounds to n significant figures. */
function sig(x, n) {
  if (x === 0 || !Number.isFinite(x)) return x;
  const p = Math.pow(10, n - Math.ceil(Math.log10(Math.abs(x))));
  return Math.round(x * p) / p;
}
const r1 = (x) => Math.round(x * 10) / 10;
const r2 = (x) => Math.round(x * 100) / 100;

function spread(median) {
  return {
    median: sig(median, 3),
    low: sig(median * (1 - between(0.1, 0.24)), 3),
    high: sig(median * (1 + between(0.08, 0.22)), 3),
  };
}

// ---------------------------------------------------------------- game data (maplestory.io stand-ins)

const groups = [
  { key: 'warriors', name: 'Warriors' },
  { key: 'magicians', name: 'Magicians' },
  { key: 'bowmen', name: 'Bowmen' },
  { key: 'thieves', name: 'Thieves' },
];

// Jobs (CONTRACT §7): first jobs below level 30, second jobs from 30. `mob`: how well the job does on crowded maps;
// `solo`: alone; `pots`: potion use.
const jobs = [
  { key: 'swordsman', name: 'Swordsman', group: 'warriors', tier: 1, mob: 0.95, solo: 1.0, pots: 1.0 },
  { key: 'magician', name: 'Magician', group: 'magicians', tier: 1, mob: 1.05, solo: 0.9, pots: 1.4 },
  { key: 'archer', name: 'Archer', group: 'bowmen', tier: 1, mob: 1.0, solo: 1.0, pots: 0.8 },
  { key: 'rogue', name: 'Rogue', group: 'thieves', tier: 1, mob: 0.95, solo: 1.1, pots: 0.9 },
  { key: 'fighter', name: 'Fighter', group: 'warriors', tier: 2, mob: 1.0, solo: 1.05, pots: 1.0 },
  { key: 'spearman', name: 'Spearman', group: 'warriors', tier: 2, mob: 1.08, solo: 1.0, pots: 1.05 },
  { key: 'fp-wizard', name: 'Wizard (Fire,Poison)', group: 'magicians', tier: 2, mob: 1.15, solo: 0.9, pots: 1.5 },
  { key: 'hunter', name: 'Hunter', group: 'bowmen', tier: 2, mob: 1.05, solo: 1.0, pots: 0.8 },
  { key: 'assassin', name: 'Assassin', group: 'thieves', tier: 2, mob: 0.95, solo: 1.15, pots: 0.9 },
];

const monsterDefs = [
  { name: 'Ribbon Pig', id: 1210001, level: 10, hp: 125, exp: 16, meso: 9 },
  { name: 'Green Mushroom', id: 1110100, level: 15, hp: 250, exp: 26, meso: 14 },
  { name: 'Horny Mushroom', id: 2110200, level: 22, hp: 400, exp: 35, meso: 20 },
  { name: 'Zombie Mushroom', id: 2230101, level: 24, hp: 520, exp: 42, meso: 24 },
  { name: 'Wild Boar', id: 2230102, level: 25, hp: 550, exp: 42, meso: 25 },
  { name: 'Curse Eye', id: 3230100, level: 32, hp: 1100, exp: 55, meso: 34 },
  { name: 'Fire Boar', id: 3210100, level: 32, hp: 1050, exp: 60, meso: 36 },
  { name: 'Copper Drake', id: 4130100, level: 45, hp: 2600, exp: 105, meso: 60, fullLoot: false },
];

// Items: id and category (null = not found in the game data), NPC price, and who drops them at "1 in N" (the truth
// the fixture draws from). `shared`: monsters that share a map, so the drop can't be told apart (wider range).
const itemDefs = [
  { name: "Pig's Ribbon", id: 4000021, category: 'Etc', npc: 6, from: { 'Ribbon Pig': 3.1 } },
  { name: "Pig's Head", id: 4000020, category: 'Etc', npc: 5, from: { 'Ribbon Pig': 4.2 } },
  { name: 'Green Mushroom Cap', id: 4000016, category: 'Etc', npc: 8, from: { 'Green Mushroom': 2.8 } },
  { name: 'Horny Mushroom Cap', id: 4000014, category: 'Etc', npc: 12, from: { 'Horny Mushroom': 3.0 } },
  { name: "Zombie's Lost Gold Tooth", id: 4000040, category: 'Etc', npc: 40, from: { 'Zombie Mushroom': 9.0 } },
  { name: 'Wild Boar Tooth', id: 4000018, category: 'Etc', npc: 14, from: { 'Wild Boar': 3.2 } },
  { name: 'Leather', id: 4000027, category: 'Etc', npc: 18, from: { 'Wild Boar': 38 } },
  { name: 'Curse Eye Tail', id: 4000017, category: 'Etc', npc: 20, from: { 'Curse Eye': 3.6 } },
  { name: 'Fire Boar Nose', id: 4000048, category: 'Etc', npc: 26, from: { 'Fire Boar': 3.4 } },
  { name: 'Drake Skull', id: 4000035, category: 'Etc', npc: 50, from: { 'Copper Drake': 4.1 } },
  { name: 'Bronze Ore', id: 4010000, category: 'Etc', npc: 15, from: { 'Horny Mushroom': 90, 'Wild Boar': 120 } },
  { name: 'Mithril Ore', id: 4010002, category: 'Etc', npc: 25, from: { 'Curse Eye': 110, 'Fire Boar': 95 } },
  { name: 'Garnet Ore', id: 4020000, category: 'Etc', npc: 30, from: { 'Copper Drake': 80, 'Zombie Mushroom': 150 } },
  { name: 'Red Potion', id: 2000000, category: 'Use', npc: 25, from: { 'Ribbon Pig': 18, 'Green Mushroom': 20 } },
  {
    name: 'Orange Potion', id: 2000001, category: 'Use', npc: 80,
    from: { 'Horny Mushroom': 25, 'Zombie Mushroom': 22, 'Wild Boar': 30 }, shared: ['Horny Mushroom', 'Zombie Mushroom'],
  },
  { name: 'White Potion', id: 2000002, category: 'Use', npc: 160, from: { 'Curse Eye': 40, 'Fire Boar': 35, 'Copper Drake': 30 } },
  { name: 'Blue Potion', id: 2000003, category: 'Use', npc: 100, from: { 'Curse Eye': 45, 'Copper Drake': 38 } },
  { name: 'Scroll for Helmet for DEF 60%', id: 2040001, category: 'Use', npc: 500, from: { 'Fire Boar': 2500, 'Curse Eye': 3100 } },
  { name: 'Red Bandana', id: 1002020, category: 'Equip', npc: 300, from: { 'Zombie Mushroom': 800 } },
  { name: 'Steel Pipe', id: 1422000, category: 'Equip', npc: 1200, from: { 'Fire Boar': 650 } },
  { name: 'Mushroom Spore', id: null, category: null, npc: null, from: { 'Green Mushroom': 60, 'Horny Mushroom': 70 } },
];

// Maps: street, ids, monsters by share of kills (0 = spawns there, nobody killed it), level bands with data,
// base kills an hour for an average solo player at the lowest band.
const mapDefs = [
  { name: 'Pig Beach', street: 'Victoria Road', ids: [104010001], monsters: { 'Ribbon Pig': 1 }, bands: [10, 15], kills: 760 },
  { name: 'Henesys Hunting Ground II', street: 'Victoria Road', ids: [104040001], monsters: { 'Green Mushroom': 1 }, bands: [15, 20], kills: 700 },
  { name: 'Ant Tunnel I', street: 'Dungeon', ids: [105050100], monsters: { 'Horny Mushroom': 0.7, 'Zombie Mushroom': 0.3 }, bands: [20, 25, 30], kills: 650 },
  { name: 'Ant Tunnel Park', street: 'Dungeon', ids: [105070001], monsters: { 'Zombie Mushroom': 0.82, 'Horny Mushroom': 0.18 }, bands: [25, 30], kills: 610 },
  { name: 'Wild Boar Land', street: 'Victoria Road', ids: [101030110], monsters: { 'Wild Boar': 1 }, bands: [20, 25, 30], kills: 590 },
  { name: 'Forest Up North IX', street: 'Victoria Road', ids: [101040001], monsters: { 'Curse Eye': 1 }, bands: [30, 35, 40], kills: 520 },
  { name: 'The Burnt Land II', street: 'Victoria Road', ids: [102030100], monsters: { 'Fire Boar': 1, 'Wild Boar': 0 }, bands: [30, 35, 40, 45], kills: 500 },
  { name: "Drake's Meal Table", street: 'Dungeon', ids: [105090300], monsters: { 'Copper Drake': 1 }, bands: [40, 45, 50, 55], kills: 330 },
];

const monsterByName = new Map(monsterDefs.map((m) => [m.name, m]));
for (const m of monsterDefs) {
  m.key = key(m.name);
  m.fullLoot = m.fullLoot ?? true;
}
for (const i of itemDefs) i.key = key(i.name);
for (const m of mapDefs) m.key = key(m.name);

/** Expected EXP, mesos and item value of one kill on a map (kill-share weighted). */
function perKill(map) {
  let exp = 0, mesos = 0, items = 0;
  for (const [name, share] of Object.entries(map.monsters)) {
    const m = monsterByName.get(name);
    exp += share * m.exp;
    mesos += share * m.meso * 0.62;
    for (const it of itemDefs) {
      const n = it.from[name];
      if (n && it.npc) items += (share * it.npc) / n;
    }
  }
  return { exp, mesos, items };
}

// ---------------------------------------------------------------- cells: map × band × job × party

/** One cell per job (and one for players without a known job), before the threshold. */
function makeCells(map) {
  const cells = [];
  const pk = perKill(map);
  for (const [bi, band] of map.bands.entries()) {
    const popularity = map.bands.length === 1 ? 1 : 1 - Math.abs(bi - (map.bands.length - 1) / 2) * 0.35;
    for (const party of ['solo', 'party']) {
      const crowd = party === 'solo' ? 1 : 0.4;
      for (const job of [...jobs, null]) {
        if (job && (job.tier === 1) !== band < 30) continue; // second job from level 30
        const players = Math.max(0, Math.round(between(0, job ? 5.5 : 3) * popularity * crowd + (job ? 0.4 : 0)));
        if (players === 0) continue;
        const mob = job ? job.mob : 1;
        const solo = job ? job.solo : 1;
        const kills = map.kills * (1 + 0.14 * bi) * mob * (party === 'party' ? 1.7 : solo) * between(0.93, 1.07);
        const expShare = party === 'party' ? 0.7 : 1;
        cells.push({
          map: map.key, band, job: job?.key ?? null, group: job?.group ?? null, party, players,
          days: Math.min(30, players * intBetween(1, 3) + intBetween(0, 2)),
          hours: players * between(2.5, 6.5),
          kills,
          exp: kills * pk.exp * expShare,
          mesos: kills * pk.mesos * (party === 'party' ? 0.6 : 1),
          items: kills * pk.items * (party === 'party' ? 0.6 : 1),
          pots: kills * (6 + band * 0.25) * (job ? job.pots : 1),
          // Levels 57+: the bar shows only a percentage, so EXP there is approximate (CONTRACT §4.2).
          approxExp: band >= 55,
        });
      }
    }
  }
  return cells;
}

const allCells = mapDefs.flatMap(makeCells);

/** Combines cells (players-weighted) into one training row, or null under the threshold. */
function combine(cells, jobKey) {
  const players = cells.reduce((s, c) => s + c.players, 0);
  const days = Math.min(30, cells.reduce((s, c) => s + c.days, 0));
  if (players < MIN_PLAYERS || days < MIN_DAYS) return null;
  const w = (f) => cells.reduce((s, c) => s + f(c) * c.players, 0) / players;
  const hours = cells.reduce((s, c) => s + c.hours, 0);
  const approxHours = cells.filter((c) => c.approxExp).reduce((s, c) => s + c.hours, 0);
  const c0 = cells[0];
  const mesos = w((c) => c.mesos);
  const pots = w((c) => c.pots);
  return {
    map: c0.map,
    levelBand: c0.band,
    job: jobKey,
    party: c0.party,
    players,
    days,
    hours: r1(hours),
    expPerHour: spread(w((c) => c.exp)),
    expApproximate: approxHours * 2 > hours,
    killsPerHour: spread(w((c) => c.kills)),
    mesosPerHour: spread(mesos),
    profitPerHour: spread(mesos + w((c) => c.items) - pots),
    potionCostPerHour: spread(pots),
  };
}

const rows = [];
for (const map of mapDefs) {
  for (const band of map.bands) {
    for (const party of ['solo', 'party']) {
      const here = allCells.filter((c) => c.map === map.key && c.band === band && c.party === party);
      if (here.length === 0) continue;
      const candidates = [
        ['all', here],
        ...groups.map((g) => [g.key, here.filter((c) => c.group === g.key)]),
        ...jobs.map((j) => [j.key, here.filter((c) => c.job === j.key)]),
      ];
      for (const [jobKey, cells] of candidates) {
        if (cells.length === 0) continue;
        const row = combine(cells, jobKey);
        if (row) rows.push(row);
      }
    }
  }
}

// ---------------------------------------------------------------- monsters and drops

/** Kills per monster, from the solo cells (drop rates use solo stretches). */
const monsterKills = new Map();
const monsterPlayers = new Map();
const monsterMapKills = new Map(); // monster -> map -> kills
const mapStats = new Map(); // map -> { players, hours, killsPerHour (solo, all levels) }
for (const map of mapDefs) {
  const solo = allCells.filter((c) => c.map === map.key && c.party === 'solo');
  const players = solo.reduce((s, c) => s + c.players, 0);
  const hours = solo.reduce((s, c) => s + c.hours, 0);
  const kills = solo.reduce((s, c) => s + c.kills * c.hours, 0);
  mapStats.set(map.key, { players, hours, killsPerHour: kills / hours });
  for (const [name, share] of Object.entries(map.monsters)) {
    const k = Math.round(kills * share);
    monsterKills.set(name, (monsterKills.get(name) ?? 0) + k);
    monsterPlayers.set(name, (monsterPlayers.get(name) ?? 0) + Math.round(players * share * 0.9));
    if (!monsterMapKills.has(name)) monsterMapKills.set(name, new Map());
    monsterMapKills.get(name).set(map.key, k);
  }
}

/** Observed rate and 95% range for one item from one monster; null when too few players saw it. */
function observe(item, monsterName) {
  const truth = item.from[monsterName];
  const kills = monsterKills.get(monsterName) ?? 0;
  const mPlayers = monsterPlayers.get(monsterName) ?? 0;
  if (!truth || kills === 0) return null;
  const drops = Math.max(0, Math.round((kills / truth) * between(0.9, 1.1)));
  const players = Math.min(mPlayers, Math.max(1, Math.round(Math.sqrt(drops) * 1.4)));
  if (players < MIN_PLAYERS || drops < 3) return null;
  const rate = drops / kills;
  const shared = (item.shared ?? []).includes(monsterName);
  const half = ((1.96 * Math.sqrt(drops)) / kills) * (shared ? 1.6 : 1);
  return {
    rate,
    oneIn: sig(1 / rate, 2),
    low: sig(1 / (rate + half), 2),
    high: sig(1 / Math.max(rate - half, rate * 0.2), 2),
    drops,
    players,
    shared,
    averageQuantity: 1.0,
  };
}

const observed = new Map(); // monster name -> [{ item, ...observation }], most frequent first
for (const m of monsterDefs) {
  const list = [];
  for (const it of itemDefs) {
    const o = observe(it, m.name);
    if (o) list.push({ item: it, ...o });
  }
  list.sort((a, b) => a.oneIn - b.oneIn || a.item.name.localeCompare(b.item.name));
  observed.set(m.name, list);
}

// ---------------------------------------------------------------- files

const files = {};
const head = { generatedAt: GENERATED_AT, gameData: GAME_DATA };

const usedJobs = jobs.filter((j) => rows.some((r) => r.job === j.key));
const usedBands = [...new Set(rows.map((r) => r.levelBand))].sort((a, b) => a - b);
const totalHours = allCells.reduce((s, c) => s + c.hours, 0);
const totalKills = [...monsterKills.values()].reduce((s, k) => s + k, 0);

files['meta.json'] = {
  ...head,
  schema: 1,
  licence: 'CC BY 4.0',
  profile: 'standard',
  minPlayers: MIN_PLAYERS,
  minDays: MIN_DAYS,
  thinPlayers: 5,
  newInstallDays: 2,
  holdOutliers: true,
  maxShare: 0.25,
  totals: { players: 140, hours: r1(totalHours), kills: totalKills, stretches: Math.round(totalHours * 6), days: 30 },
  levelBands: usedBands,
  jobs: usedJobs.map(({ key, name, group, tier }) => ({ key, name, group, tier })),
  groups: groups.filter((g) => usedJobs.some((j) => j.group === g.key)),
  expTable: EXP_TABLE,
};

files['training.json'] = {
  ...head,
  maps: Object.fromEntries(
    mapDefs.map((m) => [m.key, { name: m.name, street: m.street, monsters: Object.keys(m.monsters).map(key) }]),
  ),
  rows,
};

for (const map of mapDefs) {
  const st = mapStats.get(map.key);
  const byLevel = map.bands
    .map((band) => rows.find((r) => r.map === map.key && r.levelBand === band && r.job === 'all' && r.party === 'solo'))
    .filter(Boolean)
    .map((r) => ({
      levelBand: r.levelBand, players: r.players, hours: r.hours,
      expPerHour: r.expPerHour, expApproximate: r.expApproximate, killsPerHour: r.killsPerHour, profitPerHour: r.profitPerHour,
      potionCostPerHour: r.potionCostPerHour,
    }));
  // Party against solo (CONTRACT §4.3): per band with both, party median ÷ solo median, weighted by party hours.
  const pairs = map.bands
    .map((band) => {
      const find = (party) => rows.find((r) => r.map === map.key && r.levelBand === band && r.job === 'all' && r.party === party);
      return { band, party: find('party'), solo: find('solo') };
    })
    .filter((x) => x.party?.expPerHour && x.solo?.expPerHour);
  const partyHours = pairs.reduce((t, x) => t + x.party.hours, 0);
  const party = pairs.length
    ? {
        ratio: sig(pairs.reduce((t, x) => t + (x.party.hours * x.party.expPerHour.median) / x.solo.expPerHour.median, 0) / partyHours, 2),
        players: Math.max(...pairs.map((x) => x.party.players)),
        hours: r1(partyHours),
        levelBands: pairs.map((x) => x.band),
      }
    : null;
  const byJob = [];
  for (const j of jobs) {
    const cells = allCells.filter((c) => c.map === map.key && c.party === 'solo' && c.job === j.key);
    const players = cells.reduce((s, c) => s + c.players, 0);
    if (players < MIN_PLAYERS) continue;
    const exp = cells.reduce((s, c) => s + c.exp * c.players, 0) / players;
    byJob.push({ job: j.key, players, hours: r1(cells.reduce((s, c) => s + c.hours, 0)), expPerHour: spread(exp) });
  }
  const drops = [];
  for (const it of itemDefs) {
    let perHour = 0, players = 0;
    for (const [name, share] of Object.entries(map.monsters)) {
      const o = observed.get(name).find((x) => x.item === it);
      if (!o || share === 0) continue;
      perHour += st.killsPerHour * share * o.rate;
      players = Math.max(players, Math.min(o.players, st.players));
    }
    if (perHour === 0 || players < MIN_PLAYERS) continue;
    drops.push({
      item: it.key, name: it.name, id: it.id, perHour: sig(perHour, 2), perKill: sig(perHour / st.killsPerHour, 2),
      npcPrice: it.npc, players,
    });
  }
  drops.sort((a, b) => b.perHour - a.perHour);
  files[`maps/${map.key}.json`] = {
    ...head,
    key: map.key, name: map.name, street: map.street, ids: map.ids,
    players: st.players, hours: r1(st.hours),
    monsters: Object.entries(map.monsters).map(([name, share]) => {
      const m = monsterByName.get(name);
      return { key: m.key, name: m.name, id: m.id, level: m.level, hp: m.hp, exp: m.exp, killShare: share };
    }),
    byLevel,
    byJob,
    party,
    drops,
  };
}

const valuePerKill = (m) => {
  const mesos = 0.62 * m.meso;
  const items = observed.get(m.name).reduce((s, o) => s + (o.item.npc ?? 0) * o.rate * o.averageQuantity, 0);
  return Math.round(mesos + items);
};

files['monsters.json'] = {
  ...head,
  monsters: monsterDefs.map((m) => ({
    key: m.key, name: m.name, id: m.id, level: m.level, hp: m.hp, exp: m.exp,
    kills: monsterKills.get(m.name), players: monsterPlayers.get(m.name),
    maps: [...monsterMapKills.get(m.name)].filter(([, k]) => k > 0).map(([mk]) => mk),
    topDrops: observed.get(m.name).slice(0, 3).map((o) => ({ item: o.item.key, name: o.item.name, oneIn: o.oneIn })),
  })),
};

for (const m of monsterDefs) {
  const kills = monsterKills.get(m.name);
  const byMap = [...monsterMapKills.get(m.name)].filter(([, k]) => k > 0);
  files[`monsters/${m.key}.json`] = {
    ...head,
    key: m.key, name: m.name, id: m.id, level: m.level, hp: m.hp, exp: m.exp,
    kills, players: monsterPlayers.get(m.name), fullLoot: m.fullLoot,
    mesos: { oneIn: sig(1 / 0.62, 2), average: m.meso, perKill: Math.round(0.62 * m.meso) },
    valuePerKill: valuePerKill(m),
    drops: observed.get(m.name).map((o) => ({
      item: o.item.key, name: o.item.name, id: o.item.id, oneIn: o.oneIn, low: o.low, high: o.high,
      drops: o.drops, players: o.players, shared: o.shared, npcPrice: o.item.npc, averageQuantity: o.averageQuantity,
    })),
    maps: byMap
      .map(([mk, k]) => ({ map: mk, name: mapDefs.find((x) => x.key === mk).name, killShare: r2(k / kills) }))
      .sort((a, b) => b.killShare - a.killShare),
  };
}

const itemMonsters = (it) =>
  monsterDefs
    .map((m) => ({ m, o: observed.get(m.name).find((x) => x.item === it) }))
    .filter((x) => x.o)
    .sort((a, b) => a.o.oneIn - b.o.oneIn);

files['items.json'] = {
  ...head,
  items: itemDefs
    .map((it) => ({ it, ms: itemMonsters(it) }))
    .filter((x) => x.ms.length > 0)
    .map(({ it, ms }) => ({
      key: it.key, name: it.name, id: it.id, category: it.category, npcPrice: it.npc,
      monsters: ms.length, bestOneIn: ms[0].o.oneIn,
    })),
};

for (const { key: k } of files['items.json'].items) {
  const it = itemDefs.find((x) => x.key === k);
  const maps = [];
  for (const map of mapDefs) {
    const d = files[`maps/${map.key}.json`].drops.find((x) => x.item === it.key);
    if (d) maps.push({ map: map.key, name: map.name, perHour: d.perHour, players: d.players, hours: r1(mapStats.get(map.key).hours) });
  }
  maps.sort((a, b) => b.perHour - a.perHour);
  files[`items/${it.key}.json`] = {
    ...head,
    key: it.key, name: it.name, id: it.id, category: it.category, npcPrice: it.npc,
    monsters: itemMonsters(it).map(({ m, o }) => ({
      monster: m.key, name: m.name, id: m.id, level: m.level, oneIn: o.oneIn, low: o.low, high: o.high,
      kills: monsterKills.get(m.name), players: o.players,
    })),
    maps,
  };
}

files['drop-rates.json'] = {
  ...head,
  monsters: Object.fromEntries(
    monsterDefs.map((m) => {
      const drops = observed.get(m.name).map((o) => [o.item.name, sig(o.rate, 3), sig(1 / o.high, 3), sig(1 / o.low, 3)]);
      drops.push(['Mesos', 0.62, 0.61, 0.63]);
      return [m.name, { kills: monsterKills.get(m.name), drops }];
    }),
  ),
};

// ---------------------------------------------------------------- placeholder icons

/** A 32×32 PNG: a soft disc in one colour, so the layout can be judged with icons present. */
function discPng(r, g, b) {
  const size = 32;
  const raw = Buffer.alloc((size * 4 + 1) * size);
  for (let y = 0; y < size; y++) {
    raw[y * (size * 4 + 1)] = 0; // filter: none
    for (let x = 0; x < size; x++) {
      const d = Math.hypot(x - 15.5, y - 15.5);
      const a = Math.max(0, Math.min(1, 13 - d));
      const o = y * (size * 4 + 1) + 1 + x * 4;
      raw[o] = r; raw[o + 1] = g; raw[o + 2] = b; raw[o + 3] = Math.round(a * 255);
    }
  }
  const crcTable = Array.from({ length: 256 }, (_, n) => {
    let c = n;
    for (let k = 0; k < 8; k++) c = c & 1 ? 0xedb88320 ^ (c >>> 1) : c >>> 1;
    return c >>> 0;
  });
  const crc = (buf) => {
    let c = 0xffffffff;
    for (const byte of buf) c = crcTable[(c ^ byte) & 0xff] ^ (c >>> 8);
    return (c ^ 0xffffffff) >>> 0;
  };
  const chunk = (type, data) => {
    const len = Buffer.alloc(4); len.writeUInt32BE(data.length);
    const td = Buffer.concat([Buffer.from(type, 'ascii'), data]);
    const c = Buffer.alloc(4); c.writeUInt32BE(crc(td));
    return Buffer.concat([len, td, c]);
  };
  const ihdr = Buffer.alloc(13);
  ihdr.writeUInt32BE(size, 0); ihdr.writeUInt32BE(size, 4);
  ihdr[8] = 8; ihdr[9] = 6; // 8-bit RGBA
  return Buffer.concat([
    Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]),
    chunk('IHDR', ihdr), chunk('IDAT', deflateSync(raw)), chunk('IEND', Buffer.alloc(0)),
  ]);
}

// Icons for most monsters and items; a few left out on purpose, so a missing icon is exercised too.
const icons = {};
monsterDefs.filter((m) => m.name !== 'Copper Drake')
  .forEach((m, i) => (icons[`mob/${m.id}.png`] = discPng(90 + i * 18, 150 - i * 8, 110 + i * 10)));
itemDefs.filter((it) => it.id && !it.name.startsWith('Scroll'))
  .forEach((it, i) => (icons[`item/${it.id}.png`] = discPng(200 - i * 5, 120 + i * 4, 60 + i * 6)));

// ---------------------------------------------------------------- write

rmSync(OUT, { recursive: true, force: true });
rmSync(IMG, { recursive: true, force: true });
let bytes = 0;
for (const [name, body] of Object.entries(files)) {
  const path = join(OUT, name);
  mkdirSync(dirname(path), { recursive: true });
  const text = JSON.stringify(body);
  bytes += text.length;
  writeFileSync(path, text + '\n');
}
for (const [name, png] of Object.entries(icons)) {
  const path = join(IMG, name);
  mkdirSync(dirname(path), { recursive: true });
  writeFileSync(path, png);
}
writeFileSync(join(OUT, MARKER), 'Hand-made fixture (web/scripts/make-fixture.mjs): the aggregator replaces this folder whole.\n');
writeFileSync(join(IMG, MARKER), 'Placeholder icons of the fixture: the aggregator replaces this folder whole.\n');
console.log(
  `${Object.keys(files).length} data files (${(bytes / 1024).toFixed(1)} KB, ${rows.length} training rows), ` +
    `${Object.keys(icons).length} placeholder icons, in ${FIXTURE}`,
);
copyIntoPublic();
