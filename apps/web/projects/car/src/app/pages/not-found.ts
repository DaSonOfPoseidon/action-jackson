import { ChangeDetectionStrategy, Component } from '@angular/core';
import { RouterLink } from '@angular/router';
import { NOT_FOUND } from '../data/copy';

// The not-found page, in the car frame. It is prerendered as /404.html, which the edge serves with a 404 for any missing path, and
// makes no API call.
@Component({
  selector: 'aj-car-not-found',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink],
  template: `
    <section class="hero hero-short wrap">
      <h1>{{ page.headline }}</h1>
      <p class="lede">{{ page.text }}</p>
      <div class="actions">
        <a class="btn" routerLink="/">Go to the home page</a>
      </div>
    </section>
  `,
})
export class NotFoundPage {
  protected readonly page = NOT_FOUND;
}
