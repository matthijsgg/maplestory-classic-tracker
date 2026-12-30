import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { load } from '../../data/load';
import { DataService } from '../../data/data.service';
import { limitsOf, ruleLines } from '../../data/limits';
import { compact, hours, utcStamp, whole } from '../../data/format';

/** "/about": what is collected and what never is, the licence, how to opt in and delete, how old the data is. */
@Component({
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './about-page.html',
  styles: `
    .cols { display: grid; grid-template-columns: 1fr 1fr; gap: 1rem; }
    .cols h2 { margin-top: 0; }
    ul.plain-list { margin: 0.25rem 0 0; padding-left: 1.1rem; }
    ul.plain-list li { margin-bottom: 0.2rem; }
    section { max-width: 44rem; }
    @media (max-width: 640px) { .cols { grid-template-columns: 1fr; } }
  `,
})
export default class AboutPage {
  private readonly data = inject(DataService);
  protected readonly meta = load(() => this.data.meta());
  /** How much a number needs and how far one player counts, as meta.json says the files were made. */
  protected readonly rules = computed(() => ruleLines(limitsOf(this.meta.value())));
  protected readonly f = { compact, hours, utcStamp, whole };
}
