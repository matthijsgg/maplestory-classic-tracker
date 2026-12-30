import { inject } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router } from '@angular/router';
import { map } from 'rxjs';

/**
 * Filters live in the URL (plan §8, rule 6), so a link shares the exact view. `params` is the current query as a
 * signal; `write` merges changes in (null removes a parameter) and replaces the history entry, so the back button
 * leaves the page instead of stepping through every filter change. Call from an injection context.
 */
export function urlQuery() {
  const router = inject(Router);
  const route = inject(ActivatedRoute);
  const params = toSignal(
    route.queryParamMap.pipe(
      map((m) => Object.fromEntries(m.keys.map((k) => [k, m.get(k) ?? undefined])) as Record<string, string | undefined>),
    ),
    { initialValue: {} as Record<string, string | undefined> },
  );
  const write = (changes: Record<string, string | null>) =>
    router.navigate([], { relativeTo: route, queryParams: changes, queryParamsHandling: 'merge', replaceUrl: true });
  return { params, write };
}
