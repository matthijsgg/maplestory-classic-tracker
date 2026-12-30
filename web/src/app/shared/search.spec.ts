import { SearchEntry, searchEntries } from './search';

describe('searchEntries', () => {
  const entries: SearchEntry[] = [
    { kind: 'monster', key: 'curse-eye', name: 'Curse Eye' },
    { kind: 'item', key: 'curse-eye-tail', name: 'Curse Eye Tail' },
    { kind: 'map', key: 'forest-up-north-ix', name: 'Forest Up North IX' },
    { kind: 'monster', key: 'cold-eye', name: 'Cold Eye' },
  ];

  it('finds names starting with (or with a word starting with) the query first', () => {
    expect(searchEntries(entries, 'eye').map((e) => e.key)).toEqual(['cold-eye', 'curse-eye', 'curse-eye-tail']);
    expect(searchEntries(entries, 'CUR').map((e) => e.key)).toEqual(['curse-eye', 'curse-eye-tail']);
    expect(searchEntries(entries, 'orth').map((e) => e.key)).toEqual(['forest-up-north-ix']);
  });

  it('returns nothing for an empty query and respects the limit', () => {
    expect(searchEntries(entries, '  ')).toEqual([]);
    expect(searchEntries(entries, 'e', 2)).toHaveLength(2);
  });
});
