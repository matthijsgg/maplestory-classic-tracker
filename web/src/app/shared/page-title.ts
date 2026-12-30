import { effect, inject } from '@angular/core';
import { Title } from '@angular/platform-browser';

/** Sets the tab title from a signal-reading function, for pages whose title depends on their data. */
export function pageTitle(text: () => string | null): void {
  const title = inject(Title);
  effect(() => {
    const t = text();
    if (t) title.setTitle(`${t} · MapleTracker`);
  });
}
