import { ChangeDetectionStrategy, Component } from '@angular/core';
import { RouterLink } from '@angular/router';

@Component({
  imports: [RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="page-head">
      <h1>There is no page here</h1>
      <p class="lede">The link may be old. Try <a routerLink="/">the training table</a> or the search box.</p>
    </div>
  `,
})
export default class NotFoundPage {}
