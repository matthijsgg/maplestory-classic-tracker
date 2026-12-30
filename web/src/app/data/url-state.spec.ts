import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { urlQuery } from './url-state';

@Component({ template: `{{ url.params()['level'] ?? 'none' }}` })
class Probe {
  readonly url = urlQuery();
}

describe('urlQuery', () => {
  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideRouter([{ path: 'training', component: Probe }])] });
  });

  it('reads the query parameters of the current URL', async () => {
    const harness = await RouterTestingHarness.create();
    const probe = await harness.navigateByUrl('/training?level=35&job=spearman', Probe);
    expect(probe.url.params()).toEqual({ level: '35', job: 'spearman' });
    expect(harness.routeNativeElement?.textContent).toBe('35');
  });

  it('merges changes into the URL and removes parameters set to null', async () => {
    const harness = await RouterTestingHarness.create();
    const probe = await harness.navigateByUrl('/training?level=35&job=spearman', Probe);
    await probe.url.write({ level: '40', job: null, party: 'party' });
    expect(TestBed.inject(Router).url).toBe('/training?level=40&party=party');
    expect(probe.url.params()).toEqual({ level: '40', party: 'party' });
  });
});
