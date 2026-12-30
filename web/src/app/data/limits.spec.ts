import { meta } from '../testing/sample';
import { STANDARD_LIMITS, isThin, limitsOf, ruleLines, thinKey, tooFew, whichShow } from './limits';

const small = limitsOf({
  ...meta,
  profile: 'small',
  minPlayers: 1,
  minDays: 1,
  thinPlayers: 2,
  newInstallDays: 1,
  holdOutliers: false,
  maxShare: null,
});

describe('limits', () => {
  it('reads the rules from meta.json, and the standard ones from files made before meta carried them', () => {
    expect(limitsOf(undefined)).toEqual(STANDARD_LIMITS);
    expect(limitsOf(meta)).toEqual(STANDARD_LIMITS); // the sample has only minPlayers and minDays
    expect(small).toEqual({
      profile: 'small',
      minPlayers: 1,
      minDays: 1,
      thinPlayers: 2,
      newInstallDays: 1,
      holdOutliers: false,
      maxShare: null,
    });
  });

  it('greys numbers below the thin level only', () => {
    expect(isThin(4, STANDARD_LIMITS)).toBe(true);
    expect(isThin(5, STANDARD_LIMITS)).toBe(false);
    expect(isThin(1, small)).toBe(true);
    expect(isThin(2, small)).toBe(false);
    expect(thinKey(STANDARD_LIMITS)).toBe('grey: fewer than 5 players');
    expect(thinKey(small)).toBe('grey: one player only');
    expect(thinKey({ ...small, thinPlayers: 1 })).toBe('');
  });

  it('says why a number is missing in words that fit the threshold', () => {
    expect(tooFew(STANDARD_LIMITS, 'shared time on this map')).toBe(
      'Fewer than 3 players have shared time on this map, or only on one day',
    );
    expect(tooFew(small, 'shared time on this map')).toBe('Nobody has shared time on this map yet');
    expect(tooFew({ ...STANDARD_LIMITS, minDays: 3 }, 'shared this')).toBe(
      'Fewer than 3 players have shared this, or on fewer than 3 days',
    );
    expect(whichShow(STANDARD_LIMITS)).toBe('Only maps with at least 3 players on 2 days show.');
    expect(whichShow(small)).toBe("Every map someone shared shows, even one player's.");
  });

  it('describes the rules on the About page as they were applied', () => {
    expect(ruleLines(STANDARD_LIMITS)).toEqual([
      'A number shows only when 3 players or more shared it on 2 days or more. Otherwise the site says “not enough data yet”.',
      'Numbers resting on fewer than 5 players are grey.',
      'One player counts for at most a quarter of any number; far-off numbers are left out until checked.',
    ]);
    const lines = ruleLines(small);
    expect(lines[0]).toContain('small pool');
    expect(lines[0]).toContain("Many rest on one player's play");
    expect(lines[1]).toBe('Numbers resting on one player are grey.');
    expect(lines[2]).toBe(
      'Every player counts in full; far-off numbers are flagged for a check but still count.',
    );
  });
});
