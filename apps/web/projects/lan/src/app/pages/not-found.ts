import { ChangeDetectionStrategy, Component } from '@angular/core';
import { RouterLink } from '@angular/router';

// The not-found page, in the lan look: the hero's headline and a pill back to the home page. It is prerendered as /404.html,
// which the edge serves with a 404 for any missing path, and makes no API call.
@Component({
  selector: 'aj-lan-not-found',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink],
  template: `
    <section class="hero hero-short">
      <div class="wrap">
        <h1>Page not found</h1>
        <div class="hero-cta">
          <a class="btn btn-primary btn-lg" routerLink="/">Go to the home page</a>
        </div>
      </div>
    </section>
  `,
})
export class NotFoundPage {}
