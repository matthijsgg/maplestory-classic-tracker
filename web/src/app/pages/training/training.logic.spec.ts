import { meta, row, training } from '../../testing/sample';
import { broaderJobs, defaultLevel, jobPhrase, parseQuery, rankRows, scaleMax, toParams } from './training.logic';

describe('training logic', () => {
  it('reads filters from the URL and falls back to defaults for anything unknown', () => {
    expect(parseQuery({ level: '35', job: 'spearman', party: 'party', rank: 'profit' }, meta)).toEqual({
      level: 35,
      job: 'spearman',
      party: 'party',
      rank: 'profit',
    });
    expect(parseQuery({ level: '37', job: 'pirate', party: 'x', rank: 'y' }, meta)).toEqual({
      level: defaultLevel(meta),
      job: 'all',
      party: 'solo',
      rank: 'exp',
    });
    expect(parseQuery({}, meta).level).toBe(35);
    expect(parseQuery({ job: 'warriors' }, meta).job).toBe('warriors');
  });

  it('writes only what differs from the default, and always the level', () => {
    expect(toParams({ level: 35, job: 'all', party: 'solo', rank: 'exp' })).toEqual({
      level: '35',
      job: null,
      party: null,
      rank: null,
    });
    expect(toParams({ level: 40, job: 'hunter', party: 'party', rank: 'profit' })).toEqual({
      level: '40',
      job: 'hunter',
      party: 'party',
      rank: 'profit',
    });
  });

  it('ranks maps by EXP an hour, best first, keeping only the chosen level, class and party', () => {
    const rows = rankRows(training.rows, { level: 35, job: 'all', party: 'solo', rank: 'exp' });
    expect(rows.map((r) => r.map)).toEqual(['the-burnt-land-ii', 'forest-up-north-ix', 'ant-tunnel-i']);
    expect(rows.every((r) => r.levelBand === 35 && r.job === 'all' && r.party === 'solo')).toBe(true);
  });

  it('puts rows without EXP last when ranking by EXP, and ranks them normally by profit', () => {
    const byExp = rankRows(training.rows, { level: 35, job: 'all', party: 'solo', rank: 'exp' });
    expect(byExp.at(-1)?.expPerHour).toBeNull();
    const byProfit = rankRows(training.rows, { level: 35, job: 'all', party: 'solo', rank: 'profit' });
    expect(byProfit.map((r) => r.map)).toEqual(['ant-tunnel-i', 'forest-up-north-ix', 'the-burnt-land-ii']);
  });

  it('filters by group and by job separately', () => {
    expect(rankRows(training.rows, { level: 35, job: 'warriors', party: 'solo', rank: 'exp' })).toHaveLength(1);
    expect(rankRows(training.rows, { level: 35, job: 'spearman', party: 'solo', rank: 'exp' })).toHaveLength(1);
    expect(rankRows(training.rows, { level: 35, job: 'hunter', party: 'solo', rank: 'exp' })).toHaveLength(0);
    expect(rankRows(training.rows, { level: 35, job: 'all', party: 'party', rank: 'exp' })).toHaveLength(1);
  });

  it('breaks ties by players', () => {
    const rows = [row('a', { players: 3 }), row('b', { players: 9 })];
    expect(rankRows(rows, { level: 35, job: 'all', party: 'solo', rank: 'exp' }).map((r) => r.map)).toEqual(['b', 'a']);
  });

  it('scales bars to the highest end of any range shown', () => {
    const rows = rankRows(training.rows, { level: 35, job: 'all', party: 'solo', rank: 'exp' });
    expect(scaleMax(rows, 'exp')).toBe(Math.round(171000 * 1.2));
    expect(scaleMax([], 'exp')).toBe(0);
  });

  it('suggests broader classes when a view is empty, and names them for a sentence', () => {
    expect(broaderJobs('hunter', meta)).toEqual(['bowmen', 'all']);
    expect(broaderJobs('warriors', meta)).toEqual(['all']);
    expect(broaderJobs('all', meta)).toEqual([]);
    expect(jobPhrase('all', meta)).toBe('all classes');
    expect(jobPhrase('warriors', meta)).toBe('warriors');
    expect(jobPhrase('spearman', meta)).toBe('Spearman');
  });
});
