import { ChangeDetectionStrategy, Component } from '@angular/core';
import { RouterLink } from '@angular/router';

// The not-found page, in the dev look. It is prerendered as /404.html, which the edge serves with a 404 for any missing
// path, and shown for any path no route matches (including /projects/<an unknown slug>). Makes no API call. The h1 has no
// attributes on purpose: the build checks 404.html for exactly <h1>Page not found</h1>.
@Component({
  selector: 'aj-not-found-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink],
  template: `
    <section class="wrap page-head">
      <h1>Page not found</h1>
      <p class="lede">There is nothing at this address.</p>
      <div class="ctas">
        <a class="btn solid" routerLink="/">Go to the home page</a>
        <a class="btn line" routerLink="/projects">See the projects</a>
      </div>
    </section>
  `,
})
export class NotFoundPage {}
