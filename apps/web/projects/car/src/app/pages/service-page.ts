import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { useJsonLd } from '@aj/shared';
import { HOME } from '../data/copy';
import { SERVICES, includesSentence, serviceByValue, type Service } from '../data/services';
import { breadcrumbList, faqPage, serviceSchema } from '../data/structured-data';
import { FaqList } from '../ui/faq-list';

// One page for the four services. The route (app.routes.ts) carries the service's value in its data; the content is the
// service's own (data/services.ts). Loaded only when a service page is opened, as the prerendered page already has it.
@Component({
  selector: 'aj-service-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [FaqList, RouterLink],
  template: `
    <section class="hero hero-short wrap">
      <h1>{{ service.label }}</h1>
      <p class="lede">{{ sentence(service) }}</p>
      <div class="actions">
        <a class="btn" routerLink="/quote">Get a quote</a>
        <a class="btn ghost" routerLink="/get-started">Ask a question</a>
      </div>
    </section>

    <section class="work wrap" aria-labelledby="covers-h">
      <h2 id="covers-h">What it covers</h2>
      <ul class="covers">
        @for (item of service.includes; track item) {
          <li>{{ item }}</li>
        }
      </ul>
      <p class="price-line">from $<span class="ph">PLACEHOLDER</span> <span class="muted">{{ home.ballpark }}</span></p>
    </section>

    <section class="wrap" aria-labelledby="priced-h">
      <div class="quote-panel">
        <div>
          <h2 id="priced-h">{{ home.quoteHeading }}</h2>
          <div class="actions">
            <a class="btn" routerLink="/quote">Get a quote</a>
          </div>
        </div>
        <div class="two">
          <div>
            <h3>{{ home.pricedAtOnce.title }}</h3>
            <p>{{ home.pricedAtOnce.text }}</p>
          </div>
          <div>
            <h3>{{ home.request.title }}</h3>
            <p>{{ home.request.text }}</p>
          </div>
        </div>
      </div>
    </section>

    <section class="faq wrap" aria-labelledby="faq-h">
      <h2 id="faq-h">Questions</h2>
      <aj-faq-list [faqs]="service.faqs" />
    </section>

    <section class="work wrap" aria-labelledby="others-h">
      <h2 id="others-h">The other services</h2>
      <ul class="others">
        @for (other of others(); track other.value) {
          <li>
            <a [routerLink]="other.path">{{ other.label }}</a>
          </li>
        }
      </ul>
    </section>
  `,
})
export class ServicePage {
  protected readonly home = HOME;
  protected readonly sentence = includesSentence;
  protected readonly service: Service = this.currentService();
  protected readonly others = computed(() => SERVICES.filter((other) => other.value !== this.service.value));

  constructor() {
    // This page's own blocks, with keys of their own so the previous page's are replaced and not piled up.
    useJsonLd('service', serviceSchema(this.service));
    useJsonLd('breadcrumbs', breadcrumbList(this.service));
    useJsonLd('faq', faqPage(this.service.faqs));
  }

  private currentService(): Service {
    const found = serviceByValue(inject(ActivatedRoute).snapshot.data['serviceValue']);
    if (!found) {
      throw new Error('a service route has no serviceValue of the contract in its data');
    }
    return found;
  }
}
