import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import type { Monsters, MonsterSummary } from '../../data/contract';
import { DataService } from '../../data/data.service';
import MonstersPage from './monsters-page';

const mob = (name: string, level: number, hp: number, exp: number): MonsterSummary => ({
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

const monsters: Monsters = {
  generatedAt: '2026-12-30T04:00:00Z',
  gameData: '3.1',
  monsters: [
    mob('Curse Eye', 32, 600, 37),
    mob('Fire Boar', 32, 900, 60),
    mob('Lupin', 37, 1100, 70),
    mob('Snail', 1, 15, 3),
  ],
};

describe('MonstersPage', () => {
  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([{ path: 'monsters', component: MonstersPage }]),
        { provide: DataService, useValue: { monsters: async () => monsters } },
      ],
    });
  });

  async function open(url: string) {
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl(url);
    await new Promise((r) => setTimeout(r));
    await harness.fixture.whenStable();
    harness.detectChanges();
    return { el: harness.routeNativeElement as HTMLElement, harness };
  }

  const names = (el: HTMLElement) =>
    [...el.querySelectorAll('tbody td.name a')].map((a) => a.textContent?.trim());

  it('lists lowest level first with no EXP-for-HP column by default', async () => {
    const { el } = await open('/monsters');
    expect(names(el)).toEqual(['Snail', 'Curse Eye', 'Fire Boar', 'Lupin']);
    expect(el.querySelector('thead')?.textContent).not.toContain('EXP per 1,000 HP');
  });

  it('sorts by EXP for its HP near the level in the URL, and shows the figure', async () => {
    const { el } = await open('/monsters?sort=exp-hp&level=33');
    expect(names(el)).toEqual(['Fire Boar', 'Lupin', 'Curse Eye']);
    expect(el.querySelector('thead')?.textContent).toContain('EXP per 1,000 HP');
    expect(el.querySelector('tbody td.ratio')?.textContent?.trim()).toBe('67');
    expect(el.querySelector('tbody .sub')?.textContent).toContain('60 EXP');
  });

  it('writes the sort choice into the URL', async () => {
    const { el, harness } = await open('/monsters?level=33');
    const radio = el.querySelector<HTMLInputElement>('input[value="exp-hp"]')!;
    radio.checked = true;
    radio.dispatchEvent(new Event('change'));
    await new Promise((r) => setTimeout(r));
    await harness.fixture.whenStable();
    expect(TestBed.inject(Router).url).toBe('/monsters?level=33&sort=exp-hp');
  });

  it('says what is missing when nothing is near the level', async () => {
    const { el } = await open('/monsters?level=80');
    expect(el.textContent).toContain('No monster within 5 levels of 80 has enough data yet.');
  });
});
