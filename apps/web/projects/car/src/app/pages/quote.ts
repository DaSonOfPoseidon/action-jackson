import { ChangeDetectionStrategy, Component } from '@angular/core';
import { RouterLink } from '@angular/router';
import { QUOTE_PAGE } from '../data/form-copy';
import { QuoteForm } from '../forms/quote-form';

// The quote page. It is prerendered with the form in it (disabled until the app runs, see QuoteForm), and makes no API call to
// render. The price on it comes only from the API, once the visitor has entered something.
@Component({
  selector: 'aj-quote',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [QuoteForm, RouterLink],
  template: `
    <section class="hero hero-short wrap">
      <h1>{{ page.headline }}</h1>
      <p class="lede">{{ page.lede }}</p>
      <p class="form-aside">{{ page.aside }} <a class="cf-link" routerLink="/get-started">{{ page.asideLink }}</a>.</p>
    </section>

    <section class="form-section wrap">
      <div class="form-card wide">
        <aj-quote-form />
      </div>
    </section>
  `,
})
export class Quote {
  protected readonly page = QUOTE_PAGE;
}
