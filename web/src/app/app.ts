import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { DataService } from './data/data.service';
import { load } from './data/load';
import { utcStamp } from './data/format';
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
}
