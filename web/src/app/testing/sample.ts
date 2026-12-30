// A small, hand-written data set for the tests (not the fixture: tests shouldn't move when the fixture does).
import type { Meta, Spread, Training, TrainingRow } from '../data/contract';

export const meta: Meta = {
  generatedAt: '2026-12-30T04:00:00Z',
  gameData: '3.1',
  schema: 1,
  licence: 'CC BY 4.0',
  minPlayers: 3,
  minDays: 2,
  totals: { players: 40, hours: 500, kills: 300000, stretches: 3000, days: 30 },
  levelBands: [30, 35, 40, 60],
  jobs: [
    { key: 'fighter', name: 'Fighter', group: 'warriors', tier: 2 },
    { key: 'spearman', name: 'Spearman', group: 'warriors', tier: 2 },
    { key: 'hunter', name: 'Hunter', group: 'bowmen', tier: 2 },
  ],
  groups: [
    { key: 'warriors', name: 'Warriors' },
    { key: 'bowmen', name: 'Bowmen' },
  ],
};

const s = (median: number): Spread => ({ median, low: Math.round(median * 0.8), high: Math.round(median * 1.2) });

export function row(map: string, over: Partial<TrainingRow> = {}): TrainingRow {
  return {
    map,
    levelBand: 35,
    job: 'all',
    party: 'solo',
    players: 7,
    days: 12,
    hours: 31.2,
    expPerHour: s(150000),
    expApproximate: false,
    killsPerHour: s(800),
    mesosPerHour: s(24000),
    profitPerHour: s(38000),
    potionCostPerHour: s(4000),
    ...over,
  };
}

export const training: Training = {
  generatedAt: meta.generatedAt,
  gameData: meta.gameData,
  maps: {
    'forest-up-north-ix': { name: 'Forest Up North IX', street: 'Victoria Road', monsters: ['curse-eye'] },
    'the-burnt-land-ii': { name: 'The Burnt Land II', street: 'Victoria Road', monsters: ['fire-boar'] },
    'ant-tunnel-i': { name: 'Ant Tunnel I', street: 'Dungeon', monsters: ['horny-mushroom'] },
  },
  rows: [
    row('forest-up-north-ix', { expPerHour: s(152000), profitPerHour: s(30000) }),
    row('the-burnt-land-ii', { expPerHour: s(171000), profitPerHour: s(25000), players: 4 }),
    row('ant-tunnel-i', { expPerHour: null, profitPerHour: s(41000) }),
    row('forest-up-north-ix', { job: 'warriors', expPerHour: s(160000) }),
    row('forest-up-north-ix', { job: 'spearman', expPerHour: s(165000), players: 3 }),
    row('forest-up-north-ix', { levelBand: 30, expPerHour: s(120000) }),
    row('forest-up-north-ix', { party: 'party', expPerHour: s(190000) }),
    row('forest-up-north-ix', { levelBand: 60, expPerHour: s(410000), expApproximate: true }),
  ],
};
