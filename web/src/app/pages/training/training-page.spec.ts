import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { DataService, NotFoundError } from '../../data/data.service';
import { meta, training } from '../../testing/sample';
import TrainingPage from './training-page';

describe('TrainingPage', () => {
  /** Null: no meta.json at all (a pool before its first upload). */
  let metaNow: typeof meta | null = meta;

  beforeEach(() => {
    metaNow = meta;
    TestBed.configureTestingModule({
      providers: [
        provideRouter([{ path: '', component: TrainingPage }]),
        {
          provide: DataService,
          useValue: {
            meta: async () => {
              if (metaNow === null) throw new NotFoundError('meta.json');
              return metaNow;
            },
            training: async () => training,
          },
        },
      ],
    });
  });

  async function open(url: string): Promise<HTMLElement> {
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl(url);
    await new Promise((r) => setTimeout(r));
    await harness.fixture.whenStable();
    harness.detectChanges();
    return harness.routeNativeElement as HTMLElement;
  }

  const mapNames = (el: HTMLElement) => [...el.querySelectorAll('tbody td.name a')].map((a) => a.textContent?.trim());

  it('lists the maps for the level in the URL, best EXP an hour first', async () => {
    const el = await open('/?level=35');
    expect(mapNames(el)).toEqual(['The Burnt Land II', 'Forest Up North IX', 'Ant Tunnel I']);
    expect(el.querySelector('tbody tr td.barcol .val')?.textContent).toContain('171k');
  });

  it('greys rows resting on few players and says when a number is missing', async () => {
    const el = await open('/?level=35');
    const rows = el.querySelectorAll('tbody tr');
    expect(rows[0].classList).toContain('thin');
    expect(rows[1].classList).not.toContain('thin');
    expect(rows[2].querySelector('td.barcol')?.textContent).toContain('not enough data yet');
  });

  it('writes "≈" before EXP an hour that is mostly from the bar\'s percentage, and says why', async () => {
    const el = await open('/?level=60');
    expect(el.querySelector('tbody tr td.barcol .val')?.textContent).toContain('≈ 410k');
    expect(el.textContent).toContain('From level 57 the EXP bar shows only a percentage');
  });

  it('writes no "≈" where EXP was read exactly', async () => {
    const el = await open('/?level=35');
    expect(el.querySelector('tbody')?.textContent).not.toContain('≈');
    expect(el.textContent).not.toContain('From level 57');
  });

  it('ranks by profit when the URL says so', async () => {
    const el = await open('/?level=35&rank=profit');
    expect(mapNames(el)).toEqual(['Ant Tunnel I', 'Forest Up North IX', 'The Burnt Land II']);
    expect(el.querySelector('thead .barcol')?.textContent).toContain('Profit an hour');
  });

  it('shows "not enough data yet" with broader classes to try when nothing matches', async () => {
    const el = await open('/?level=35&job=hunter');
    expect(el.querySelector('table')).toBeNull();
    expect(el.textContent).toContain('Not enough data yet');
    expect(el.textContent).toContain('level 35–39 for Hunter, solo');
    const tries = [...el.querySelectorAll('.try button')].map((b) => b.textContent?.trim());
    expect(tries).toEqual(['All classes']);
  });

  it('takes what greys a row and which maps show from meta.json', async () => {
    const el = await open('/?level=35');
    expect(el.textContent).toContain('grey: fewer than 5 players');
    expect(el.textContent).toContain('Only maps with at least 3 players on 2 days show.');
  });

  it("greys only one player's numbers in a small pool", async () => {
    metaNow = { ...meta, profile: 'small', minPlayers: 1, minDays: 1, thinPlayers: 2, holdOutliers: false, maxShare: null };
    const el = await open('/?level=35');
    expect(el.textContent).toContain('grey: one player only');
    expect(el.textContent).toContain("Every map someone shared shows, even one player's.");
    expect([...el.querySelectorAll('tbody tr')].filter((r) => r.classList.contains('thin'))).toEqual([]);
  });

  it('says nobody has shared anything yet when there are no data files, not that loading failed', async () => {
    metaNow = null;
    const el = await open('/');
    expect(el.textContent).toContain('Nobody has shared anything yet');
    expect(el.textContent).not.toContain('could not be loaded');
  });
});
