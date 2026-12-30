// The static files under /data/v1/, field for field as docs/shared-data/CONTRACT.md section 4 describes them.
// Change CONTRACT.md first; then this file.

/** Every file starts with these two (§4). */
export interface FileHead {
  /** ISO time, UTC. */
  generatedAt: string;
  /** maplestory.io's MCW version, e.g. "3.1". */
  gameData: string;
}

/** Median and 25th/75th percentile across players, 3 significant figures (§4.2). */
export interface Spread {
  median: number;
  low: number;
  high: number;
}

/** `"solo"`, `"party"` or `"unknown"` (§0). */
export type Party = 'solo' | 'party' | 'unknown';

/** `"all"`, a group key or a job key (§4.2). */
export type JobFilter = string;

// ---------------------------------------------------------------- 4.1 meta.json

export interface Job {
  key: string;
  name: string;
  /** A group key; null for beginners (§7). */
  group: string | null;
  /** 0 beginner, 1 first job, 2 second, 3 third. */
  tier: number;
}

export interface Group {
  key: string;
  name: string;
}

export interface Meta extends FileHead {
  schema: number;
  licence: string;
  minPlayers: number;
  minDays: number;
  /** The rules the files were made with (§4.9). Missing in files made before them: read as the standard values (data/limits.ts). */
  profile?: string;
  /** A number resting on fewer players is greyed as thin. */
  thinPlayers?: number;
  newInstallDays?: number;
  /** False: outliers were flagged for review but still counted. */
  holdOutliers?: boolean;
  /** One install's most share of a number; null: no cap. */
  maxShare?: number | null;
  totals: { players: number; hours: number; kills: number; stretches: number; days: number };
  /** Only bands with data. 35 means levels 35–39. */
  levelBands: number[];
  /** Only jobs with data. */
  jobs: Job[];
  groups: Group[];
  /**
   * EXP from each level to the next, as far as known: `expTable[0]` is level 1 → 2. Missing in files made before
   * 2026-12-30: then there is no leveling route.
   */
  expTable?: number[];
}

// ---------------------------------------------------------------- 4.2 training.json

export interface TrainingMap {
  name: string;
  street: string;
  /** Monster keys. */
  monsters: string[];
}

export interface TrainingRow {
  /** A key of `Training.maps`. */
  map: string;
  levelBand: number;
  job: JobFilter;
  party: Party;
  players: number;
  days: number;
  hours: number;
  /** Null when fewer than 3 players had EXP. */
  expPerHour: Spread | null;
  /** More than half of the hours behind `expPerHour` had EXP from the bar's percentage (levels 57+): shown with "≈". */
  expApproximate: boolean;
  killsPerHour: Spread;
  mesosPerHour: Spread;
  profitPerHour: Spread;
  potionCostPerHour: Spread;
}

export interface Training extends FileHead {
  maps: Record<string, TrainingMap>;
  rows: TrainingRow[];
}

// ---------------------------------------------------------------- 4.3 maps/{key}.json

export interface MapMonster {
  key: string;
  name: string;
  /** From maplestory.io; null when not found. */
  id: number | null;
  level: number | null;
  hp: number | null;
  exp: number | null;
  /** Share of the kills seen on this map; 0 = spawns here, nobody killed it. */
  killShare: number;
}

export interface MapLevel {
  levelBand: number;
  players: number;
  hours: number;
  expPerHour: Spread | null;
  /** As `TrainingRow.expApproximate`. */
  expApproximate: boolean;
  killsPerHour: Spread;
  profitPerHour: Spread;
  /** Mesos of potions an hour at NPC prices. Missing in files made before 2026-12-30. */
  potionCostPerHour?: Spread;
}

/** EXP an hour in a party against solo on this map, over the level bands that have both (§4.3). */
export interface MapParty {
  /** Party median ÷ solo median, weighted by the party hours: 1.4 = 40% more EXP an hour per player. */
  ratio: number;
  players: number;
  hours: number;
  levelBands: number[];
}

export interface MapJob {
  job: string;
  players: number;
  hours: number;
  expPerHour: Spread | null;
}

export interface MapDrop {
  item: string;
  name: string;
  id: number | null;
  perHour: number;
  perKill: number;
  npcPrice: number | null;
  players: number;
}

export interface MapFile extends FileHead {
  key: string;
  name: string;
  street: string;
  ids: number[];
  players: number;
  hours: number;
  monsters: MapMonster[];
  /** Solo, all jobs. */
  byLevel: MapLevel[];
  /** Solo, all levels. */
  byJob: MapJob[];
  /** Null (or missing, in older files) when no level band has both party and solo EXP an hour. */
  party?: MapParty | null;
  drops: MapDrop[];
}

// ---------------------------------------------------------------- 4.4 monsters.json

export interface TopDrop {
  item: string;
  name: string;
  oneIn: number;
}

export interface MonsterSummary {
  key: string;
  name: string;
  id: number | null;
  level: number | null;
  hp: number | null;
  exp: number | null;
  kills: number;
  players: number;
  /** Map keys. */
  maps: string[];
  /** Up to 3, items only, most frequent first. */
  topDrops: TopDrop[];
}

export interface Monsters extends FileHead {
  monsters: MonsterSummary[];
}

// ---------------------------------------------------------------- 4.5 monsters/{key}.json

export interface MonsterDrop {
  item: string;
  name: string;
  id: number | null;
  /** 1 / rate, 2 significant figures. */
  oneIn: number;
  /** 95% range in "1 in N" form: the more frequent end (smaller number). */
  low: number;
  high: number;
  drops: number;
  players: number;
  /** Some drops may have come from another monster in the same stretches (wider range). */
  shared: boolean;
  npcPrice: number | null;
  averageQuantity: number;
}

export interface MonsterMap {
  map: string;
  name: string;
  killShare: number;
}

export interface MonsterFile extends FileHead {
  key: string;
  name: string;
  id: number | null;
  level: number | null;
  hp: number | null;
  exp: number | null;
  kills: number;
  players: number;
  /** False: rates of what was picked up, not of everything that dropped (shown as ≈). */
  fullLoot: boolean;
  mesos: { oneIn: number; average: number; perKill: number };
  valuePerKill: number;
  drops: MonsterDrop[];
  maps: MonsterMap[];
}

// ---------------------------------------------------------------- 4.6 items.json

export type ItemCategory = 'Equip' | 'Use' | 'Setup' | 'Etc';

export interface ItemSummary {
  key: string;
  name: string;
  id: number | null;
  category: ItemCategory | null;
  npcPrice: number | null;
  monsters: number;
  bestOneIn: number;
}

export interface Items extends FileHead {
  items: ItemSummary[];
}

// ---------------------------------------------------------------- 4.7 items/{key}.json

export interface ItemMonster {
  monster: string;
  name: string;
  /** maplestory.io mob id (for the icon); null when not found. */
  id: number | null;
  level: number | null;
  oneIn: number;
  low: number;
  high: number;
  kills: number;
  players: number;
}

export interface ItemMap {
  map: string;
  name: string;
  /** Pickups per hour of solo play there, all levels. */
  perHour: number;
  players: number;
  hours: number;
}

export interface ItemFile extends FileHead {
  key: string;
  name: string;
  id: number | null;
  category: ItemCategory | null;
  npcPrice: number | null;
  /** Most frequent first. */
  monsters: ItemMonster[];
  /** Highest perHour first. */
  maps: ItemMap[];
}
