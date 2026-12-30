import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { DataService, nothingYet } from './data/data.service';
import { load } from './data/load';
import { utcStamp } from './data/format';
import { isSmall, limitsOf } from './data/limits';
import { Search } from './shared/search';

@Component({
  selector: 'app-root',
  imports: [RouterOutlet, RouterLink, RouterLinkActive, Search],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './app.html',
  styleUrl: './app.scss',
})
export class App {
  private readonly data = inject(DataService);
  protected readonly meta = load(() => this.data.meta());
  protected readonly stamp = utcStamp;
  protected readonly nothingYet = nothingYet;
  /** A pool of a few players: say so on every page, as numbers may rest on one player. */
  protected readonly small = computed(() => isSmall(limitsOf(this.meta.value())));
}
