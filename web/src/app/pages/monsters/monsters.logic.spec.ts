import type { MonsterSummary } from '../../data/contract';
import {
  expPerHpText,
  expPerThousandHp,
  monsterRows,
  parseMonstersQuery,
  toMonstersParams,
} from './monsters.logic';

const mob = (
  name: string,
  level: number | null,
  hp: number | null,
  exp: number | null,
): MonsterSummary => ({
  key: name.toLowerCase().replace(/ /g, '-'),
  name,
  id: null,
  level,
  hp,
  exp,
  kills: 1000,
  players: 5,
  maps: [],
  topDrops: [],
});

const list = [
  mob('Curse Eye', 32, 600, 37), // 61.7 per 1k HP
  mob('Fire Boar', 32, 900, 60), // 66.7
  mob('Lupin', 37, 1100, 70), // 63.6
  mob('Wild Boar', 25, 500, 42), // 84
  mob('Snail', 1, 15, 3), // 200
  mob('Mystery', null, null, null),
];

describe('monsters logic', () => {
  it('works out EXP per 1,000 HP from the game data, null when unknown', () => {
    expect(expPerThousandHp(list[0])).toBeCloseTo(61.67, 2);
    expect(expPerThousandHp(list[5])).toBeNull();
    expect(expPerThousandHp(mob('Zero', 1, 0, 3))).toBeNull();
    expect(expPerHpText(61.67)).toBe('62');
    expect(expPerHpText(8.333)).toBe('8.3');
    expect(expPerHpText(null)).toBe('–');
  });

  it('lists lowest level first by default, unknown levels last', () => {
    expect(monsterRows(list, parseMonstersQuery({})).map((m) => m.name)).toEqual([
      'Snail',
      'Wild Boar',
      'Curse Eye',
      'Fire Boar',
      'Lupin',
      'Mystery',
    ]);
  });

  it('sorts by EXP for its HP, most first, monsters without numbers last', () => {
    expect(monsterRows(list, parseMonstersQuery({ sort: 'exp-hp' })).map((m) => m.name)).toEqual([
      'Snail',
      'Wild Boar',
      'Fire Boar',
      'Lupin',
      'Curse Eye',
      'Mystery',
    ]);
  });

  it('keeps only monsters within 5 levels of the player’s, with the name filter on top', () => {
    const near = monsterRows(list, parseMonstersQuery({ level: '30', sort: 'exp-hp' }));
    expect(near.map((m) => m.name)).toEqual(['Wild Boar', 'Fire Boar', 'Curse Eye']); // 25–35; Lupin (37) is out
    expect(
      monsterRows(list, parseMonstersQuery({ level: '30', q: 'boar' })).map((m) => m.name),
    ).toEqual(['Wild Boar', 'Fire Boar']);
  });

  it('reads the URL and writes only what differs from the default', () => {
    expect(parseMonstersQuery({ level: 'abc', sort: 'nope' })).toEqual({
      q: '',
      level: null,
      sort: 'level',
    });
    expect(parseMonstersQuery({ level: '0' }).level).toBeNull();
    expect(toMonstersParams({ q: '', level: null, sort: 'level' })).toEqual({
      q: null,
      level: null,
      sort: null,
    });
    expect(toMonstersParams({ q: 'eye', level: 32, sort: 'exp-hp' })).toEqual({
      q: 'eye',
      level: '32',
      sort: 'exp-hp',
    });
  });
});
