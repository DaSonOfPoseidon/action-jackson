import { ChangeDetectionStrategy, Component } from '@angular/core';
import { RouterLink } from '@angular/router';
import { useJsonLd } from '@aj/shared';
import { HOME, HOME_FAQS } from '../data/copy';
import { SERVICES, includesSentence } from '../data/services';
import { faqPage } from '../data/structured-data';
import { Dial } from '../ui/dial';
import { FaqList } from '../ui/faq-list';
import { Text } from '../ui/text';

// The home page: the headline, the dial (one arc for each service; a list on a narrow screen), the four services as
// disclosures, the panel that says how a quote is priced, and the questions. It makes no API call to render.
@Component({
  selector: 'aj-home',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Dial, FaqList, RouterLink, Text],
  template: `
    <section class="hero wrap">
      <h1>{{ copy.headline }}</h1>
      <aj-dial />
      <ul class="dial-list" aria-label="Services">
        @for (service of services; track service.value) {
          <li>
            <a [routerLink]="service.path"><i [attr.data-tone]="$index"></i>{{ service.label }}</a>
          </li>
        }
      </ul>
      <p class="lede"><aj-text [value]="copy.lede" /></p>
      <div class="actions">
        <a class="btn" routerLink="/quote">Get a quote</a>
        <a class="btn ghost" href="/#services">See the services</a>
      </div>
    </section>

    <section class="work wrap" id="services" aria-labelledby="work-h">
      <h2 id="work-h">{{ copy.servicesHeading }}</h2>
      <div class="jobs">
        @for (service of services; track service.value) {
          <details class="job" [attr.data-tone]="$index" [open]="$first">
            <summary>
              <span class="job-name">{{ service.label }}</span>
              <span class="job-price">from $<span class="ph">PLACEHOLDER</span></span>
              <span class="job-toggle" aria-hidden="true"></span>
            </summary>
            <div class="job-more">
              <p>
                <strong>{{ sentence(service) }}</strong>
                <span class="job-price-inline">from $<span class="ph">PLACEHOLDER</span>.</span>
                {{ copy.ballpark }}
              </p>
              <p class="job-links">
                <a [routerLink]="service.path">About {{ service.label.toLowerCase() }}</a>
                <a routerLink="/quote">Get a quote</a>
              </p>
            </div>
          </details>
        }
      </div>
    </section>

    <section class="wrap" aria-labelledby="quote-h">
      <div class="quote-panel">
        <div>
          <h2 id="quote-h">{{ copy.quoteHeading }}</h2>
          <div class="actions">
            <a class="btn" routerLink="/quote">Get a quote</a>
            <a class="btn ghost" routerLink="/get-started">Ask a question</a>
          </div>
        </div>
        <div class="two">
          <div>
            <h3>{{ copy.pricedAtOnce.title }}</h3>
            <p>{{ copy.pricedAtOnce.text }}</p>
          </div>
          <div>
            <h3>{{ copy.request.title }}</h3>
            <p>{{ copy.request.text }}</p>
          </div>
        </div>
      </div>
    </section>

    <section class="faq wrap" aria-labelledby="faq-h">
      <h2 id="faq-h">{{ copy.faqHeading }}</h2>
      <aj-faq-list [faqs]="faqs" />
    </section>
  `,
})
export class Home {
  protected readonly copy = HOME;
  protected readonly services = SERVICES;
  protected readonly faqs = HOME_FAQS;
  protected readonly sentence = includesSentence;

  constructor() {
    useJsonLd('faq', faqPage(HOME_FAQS));
  }
}
