import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { HOLDING_PAGES, type HoldingPage } from '../data/copy';
import { Text } from '../ui/text';

// The page of a form that is not built yet (/get-started, /quote, /book): it says so, and links to the others, so every link of
// the site works. Unit 20d replaces each with its form. The route carries the page's path in its data.
@Component({
  selector: 'aj-holding',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, Text],
  template: `
    <section class="hero hero-short wrap">
      <h1>{{ page.headline }}</h1>
      <p class="lede"><aj-text [value]="page.text" /></p>
      <div class="actions">
        <a class="btn" routerLink="/">Go to the home page</a>
      </div>
    </section>
  `,
})
export class Holding {
  protected readonly page: HoldingPage = this.currentPage();

  private currentPage(): HoldingPage {
    const path = inject(ActivatedRoute).snapshot.data['holding'];
    const found = HOLDING_PAGES.find((page) => page.path === path);
    if (!found) {
      throw new Error('a holding route has no known holding page in its data');
    }
    return found;
  }
}
