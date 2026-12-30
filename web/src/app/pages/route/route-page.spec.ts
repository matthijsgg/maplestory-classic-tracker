import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import type { Meta } from '../../data/contract';
import { DataService } from '../../data/data.service';
import { meta as baseMeta, training } from '../../testing/sample';
import RoutePage from './route-page';

const meta: Meta = { ...baseMeta, expTable: Array.from({ length: 99 }, (_, i) => (i + 1) * 1000) };

describe('RoutePage', () => {
  let current: Meta;
  beforeEach(() => {
    current = meta;
    TestBed.configureTestingModule({
      providers: [
        provideRouter([{ path: 'route', component: RoutePage }]),
        {
          provide: DataService,
          useValue: { meta: async () => current, training: async () => training },
        },
      ],
    });
  });

  async function open(url: string): Promise<{ el: HTMLElement; harness: RouterTestingHarness }> {
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl(url);
    await settle(harness);
    return { el: harness.routeNativeElement as HTMLElement, harness };
  }

  async function settle(harness: RouterTestingHarness) {
    await new Promise((r) => setTimeout(r));
    await harness.fixture.whenStable();
    harness.detectChanges();
  }

  const steps = (el: HTMLElement) =>
    [...el.querySelectorAll('tbody tr')].map((tr) => [
      tr.querySelector('td.lv')?.textContent?.replace('LV.', '').replace('Level', '').trim(),
      tr.querySelector('td.name a')?.textContent?.trim() ?? null,
    ]);

  it('asks the question with the levels in the URL and lists the best map per stretch of levels', async () => {
    const { el } = await open('/route?from=32&to=37');
    expect(el.querySelector('h1')?.textContent).toContain(
      'How do I get from level 32 to 37 fastest?',
    );
    expect(steps(el)).toEqual([
      ['32–34', 'Forest Up North IX'],
      ['35–36', 'The Burnt Land II'],
    ]);
    // (32 + 33 + 34) k ÷ 120k + (35 + 36) k ÷ 171k = 0.83 + 0.42 h = 1.2 h
    expect(el.querySelector('.headline .big')?.textContent).toContain('≈ 1.2 h');
    expect(el.querySelector('.headline')?.textContent).toContain('from level 32 to 37');
    expect(el.querySelectorAll('app-route-bar .part')).toHaveLength(2);
    expect(el.querySelector('tbody td.time')?.textContent?.trim()).toBe('50 min'); // no "≈": EXP read exactly
  });

  it('says honestly which levels have no data, and leaves them out of the total', async () => {
    const { el } = await open('/route?from=35&to=50');
    expect(el.querySelector('.headline')?.textContent).toContain('for the levels we have data on');
    expect(el.querySelector('.headline')?.textContent).toContain('(10 of 15)');
    const gap = el.querySelector('tbody tr.gap');
    expect(gap?.textContent).toContain('not enough data yet');
    expect(gap?.textContent).toContain('40–49');
    expect(el.querySelectorAll('app-route-bar .part')).toHaveLength(1);
  });

  it('marks maps taken from all classes when the class has no data for those levels', async () => {
    const { el } = await open('/route?from=30&to=40&job=spearman');
    const rows = el.querySelectorAll('tbody tr');
    expect(rows[0].textContent).toContain('from all classes');
    expect(rows[1].textContent).not.toContain('from all');
    expect(el.textContent).toContain('too few players of your class shared those levels');
  });

  it('writes "≈" before EXP from the bar’s percentage', async () => {
    const { el } = await open('/route?from=60&to=62');
    expect(el.querySelector('tbody td.num')?.textContent).toContain('≈ 410k');
    expect(el.querySelector('tbody td.time')?.textContent).toContain('≈');
    expect(el.textContent).toContain('From level 57 the EXP bar shows only a percentage');
  });

  it('keeps the filters in the URL: a new start drops an end that was never chosen', async () => {
    const { el, harness } = await open('/route?from=35&job=spearman');
    const from = el.querySelector<HTMLSelectElement>('select[aria-label="From level"]')!;
    from.value = '25';
    from.dispatchEvent(new Event('change'));
    await settle(harness);
    expect(TestBed.inject(Router).url).toBe('/route?from=25&job=spearman');
    expect(el.querySelector('h1')?.textContent).toContain('from level 25 to 30');
  });

  it('keeps a chosen end when the start moves below it', async () => {
    const { el, harness } = await open('/route?from=35&to=50');
    const from = el.querySelector<HTMLSelectElement>('select[aria-label="From level"]')!;
    from.value = '40';
    from.dispatchEvent(new Event('change'));
    await settle(harness);
    expect(TestBed.inject(Router).url).toBe('/route?from=40&to=50');
  });

  it('says so when the data has no EXP table', async () => {
    current = baseMeta;
    const { el } = await open('/route?from=35');
    expect(el.textContent).toContain('no EXP table');
    expect(el.querySelector('table')).toBeNull();
  });

  it('words gaps and grey rows by the standard rules', async () => {
    const { el } = await open('/route?from=35&to=50');
    expect(el.querySelector('tbody tr.gap')?.textContent).toContain('Fewer than 3 players have shared these levels');
    expect(el.querySelector('.after')?.textContent).toContain('Grey: fewer than 5 players.');
  });

  it('words them for a small pool too', async () => {
    current = { ...meta, profile: 'small', minPlayers: 1, minDays: 1, thinPlayers: 2 };
    const small = await open('/route?from=35&to=50');
    expect(small.el.querySelector('tbody tr.gap')?.textContent).toContain('Nobody has shared these levels yet');
    expect(small.el.querySelector('.after')?.textContent).toContain('Grey: one player only.');
    expect(small.el.textContent).not.toContain('1 players');
  });
});
