import { TestBed } from '@angular/core/testing';
import { provideRouter, withComponentInputBinding } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import type { MapFile, MapLevel } from '../../data/contract';
import { DataService } from '../../data/data.service';
import MapPage from './map-page';

const s = (median: number) => ({ median, low: median * 0.8, high: median * 1.2 });
const level = (levelBand: number, pots?: number): MapLevel => ({
  levelBand,
  players: 5,
  hours: 10,
  expPerHour: s(150_000),
  expApproximate: false,
  killsPerHour: s(800),
  profitPerHour: s(30_000),
  ...(pots === undefined ? {} : { potionCostPerHour: s(pots) }),
});

function file(over: Partial<MapFile> = {}): MapFile {
  return {
    generatedAt: '2026-12-30T04:00:00Z',
    gameData: '3.1',
    key: 'forest-up-north-ix',
    name: 'Forest Up North IX',
    street: 'Victoria Road',
    ids: [1],
    players: 9,
    hours: 44,
    monsters: [],
    byLevel: [level(30, 1100), level(35, 1600)],
    byJob: [],
    drops: [],
    party: { ratio: 1.4, players: 6, hours: 20.1, levelBands: [30, 35] },
    ...over,
  };
}

describe('MapPage', () => {
  let current: MapFile;
  beforeEach(() => {
    current = file();
    TestBed.configureTestingModule({
      providers: [
        provideRouter([{ path: 'maps/:key', component: MapPage }], withComponentInputBinding()),
        { provide: DataService, useValue: { map: async () => current } },
      ],
    });
  });

  async function open(): Promise<HTMLElement> {
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl('/maps/forest-up-north-ix');
    await new Promise((r) => setTimeout(r));
    await harness.fixture.whenStable();
    harness.detectChanges();
    return harness.routeNativeElement as HTMLElement;
  }

  it('says how a party compares with solo, on how many players and which levels', async () => {
    const el = await open();
    const line = el.querySelector('.party')?.textContent?.replace(/\s+/g, ' ').trim();
    expect(line).toBe('In a party: 1.4× the EXP an hour of solo here (6 players, levels 30–39)');
  });

  it('shows potion cost an hour in the facts line, lowest to highest over the levels', async () => {
    const el = await open();
    expect(el.querySelector('.facts')?.textContent?.replace(/\s+/g, ' ')).toContain(
      'potions 1,100–1,600 mesos an hour',
    );
  });

  it('leaves both out when the file has neither (older files, or no party data)', async () => {
    current = file({ party: null, byLevel: [level(30)] });
    const el = await open();
    expect(el.querySelector('.party')).toBeNull();
    expect(el.querySelector('.facts')?.textContent).not.toContain('potions');
    expect(el.querySelectorAll('h2').length).toBe(2); // no new section
  });
});
