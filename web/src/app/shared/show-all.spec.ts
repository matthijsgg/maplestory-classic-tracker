import { firstRows } from './show-all';

describe('firstRows', () => {
  const list = Array.from({ length: 24 }, (_, i) => i);
  it('keeps the first ten of a long list until opened', () => {
    expect(firstRows(list, false)).toEqual(list.slice(0, 10));
    expect(firstRows(list, true)).toEqual(list);
  });
  it('shows a list barely over the limit whole', () => {
    expect(firstRows(list.slice(0, 12), false)).toHaveLength(12);
  });
});
