import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { useJsonLd } from '@aj/shared';
import { SERVICE_LINKS } from '../data/service-links';
import { PROCESS_STEPS, SERVICES, type Service } from '../data/services';
import { breadcrumbList, faqPage } from '../data/structured-data';
import { CtaBand } from '../ui/cta-band';
import { ServiceVisual } from '../ui/service-visual';

// One template for the four service pages (networking, smart home, cameras, wiring), driven by a typed constant each
// (data/services.ts), in the original's order: hero, the problem, the process, what is included, the specifications,
// the FAQ, the price and the call to action, in the green-only Signal Path look of the home page. Which service it shows comes
// from the route's data (serviceId), so every page is its own prerendered route.
@Component({
  selector: 'aj-service-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [CtaBand, RouterLink, ServiceVisual],
  template: `
    <section class="hero hero-service">
      <div class="wrap hero-split">
        <div class="hero-copy">
          <span class="badge">{{ service.badge }}</span>
          <h1>{{ service.heroTitle }}</h1>
          <p class="hero-sub">{{ service.heroSubtitle }}</p>
          <div class="hero-cta">
            <a class="btn btn-primary btn-lg" routerLink="/get-started">Get Started</a>
            <a class="btn btn-outline btn-lg" routerLink="/" fragment="packages">View Packages</a>
          </div>
        </div>
        <div class="hero-visual">
          <aj-service-visual [service]="service.id" />
        </div>
      </div>
    </section>

    <section class="band">
      <div class="wrap">
        <h2 class="band-title sm">{{ service.painHeading }}</h2>
        <p class="band-lede">{{ service.painSubheading }}</p>
        <ul class="problems" role="list">
          @for (item of service.painPoints; track item.title) {
            <li>
              <h3>{{ item.title }}</h3>
              <p>{{ item.description }}</p>
            </li>
          }
        </ul>
      </div>
    </section>

    <section class="band alt">
      <div class="wrap">
        <h2 class="band-title sm">From consultation to handoff.</h2>
        <div class="path steps-path">
          <span class="pulse" aria-hidden="true"></span>
          <ol class="path-steps process-steps">
            @for (step of steps; track step.title) {
              <li class="node">
                <h3>{{ step.title }}</h3>
                <p>{{ step.description }}</p>
              </li>
            }
          </ol>
        </div>
      </div>
    </section>

    <section class="band">
      <div class="wrap">
        <h2 class="band-title sm">What's included.</h2>
        <ul class="included" role="list">
          @for (feature of service.features; track feature.title) {
            <li>
              <details class="feature">
                <summary>
                  <span class="feature-main">
                    <span class="feature-head">
                      <h3>{{ feature.title }}</h3>
                      @if (feature.badge) {
                        <span class="tag">{{ feature.badge }}</span>
                      }
                    </span>
                    <span class="feature-sum">{{ feature.summary }}</span>
                  </span>
                  <span class="plus" aria-hidden="true"></span>
                </summary>
                <p class="feature-detail">{{ feature.detail }}</p>
              </details>
            </li>
          }
        </ul>
      </div>
    </section>

    <section class="band alt">
      <div class="wrap">
        <h2 class="band-title sm">Technical specifications.</h2>
        <p class="band-lede">{{ service.specs.label }}</p>
        @switch (service.specs.kind) {
          @case ('tiers') {
            <div class="spec-tiers">
              @for (tier of tiers; track tier.tier) {
                <article class="spec-tier">
                  <h3>{{ tier.tier }}</h3>
                  <p class="tagline">{{ tier.tagline }}</p>
                  <dl class="spec-rows">
                    @for (row of tier.specs; track row.label) {
                      <div>
                        <dt>{{ row.label }}</dt>
                        <dd>{{ row.value }}</dd>
                      </div>
                    }
                  </dl>
                </article>
              }
            </div>
          }
          @case ('cards') {
            <ul class="spec-cards" role="list">
              @for (card of cards; track card.title) {
                <li>
                  <h3>{{ card.title }}</h3>
                  <p class="spec-value">{{ card.value }}</p>
                  <p class="spec-detail">{{ card.detail }}</p>
                </li>
              }
            </ul>
          }
          @case ('table') {
            <div class="table-scroll" role="region" [attr.aria-label]="service.specs.label" tabindex="0">
              <table>
                <thead>
                  <tr>
                    @for (column of columns; track column) {
                      <th scope="col">{{ column }}</th>
                    }
                  </tr>
                </thead>
                <tbody>
                  @for (row of rows; track row[0]) {
                    <tr>
                      <th scope="row">{{ row[0] }}</th>
                      @for (cell of row.slice(1); track $index) {
                        <td [class.figure-col]="$index + 1 === figureColumn">{{ cell }}</td>
                      }
                    </tr>
                  }
                </tbody>
              </table>
            </div>
          }
        }
      </div>
    </section>

    <section class="band">
      <div class="wrap">
        <h2 class="band-title sm">Common questions.</h2>
        <div class="faq-list">
          @for (faq of service.faqs; track faq.question) {
            <details class="faq-item" name="faq">
              <summary>
                <span class="q">{{ faq.question }}</span>
                <span class="plus" aria-hidden="true"></span>
              </summary>
              <p>{{ faq.answer }}</p>
            </details>
          }
        </div>
      </div>
    </section>

    <section class="band alt">
      <div class="wrap">
        <article class="rate rate-price">
          <div class="rate-head">
            <p class="pricing-label">{{ service.pricing.label }}</p>
            <p class="price">
              {{ service.pricing.price }}
              @if (service.pricing.unit) {
                <span class="unit"> {{ service.pricing.unit }}</span>
              }
            </p>
            <p class="ideal">{{ service.pricing.description }}</p>
          </div>
          <ul class="includes" role="list">
            @for (item of service.pricing.inclusions; track item) {
              <li>{{ item }}</li>
            }
          </ul>
          <a class="btn btn-primary btn-lg" routerLink="/get-started">Get Started</a>
          @if (service.pricing.note) {
            <p class="pricing-note">{{ service.pricing.note }}</p>
          }
        </article>
      </div>
    </section>

    <aj-cta-band [headline]="service.ctaHeadline" [subtext]="service.ctaSubtext" />
  `,
})
export class ServicePage {
  readonly service: Service = serviceFor(inject(ActivatedRoute).snapshot.data['serviceId']);
  protected readonly steps = PROCESS_STEPS;

  // The specifications, narrowed per kind for the template.
  protected readonly tiers = this.service.specs.kind === 'tiers' ? this.service.specs.tiers : [];
  protected readonly cards = this.service.specs.kind === 'cards' ? this.service.specs.cards : [];
  protected readonly columns = this.service.specs.kind === 'table' ? this.service.specs.columns : [];
  protected readonly rows = this.service.specs.kind === 'table' ? this.service.specs.rows : [];
  protected readonly figureColumn = this.service.specs.kind === 'table' ? (this.service.specs.figureColumn ?? -1) : -1;

  constructor() {
    const link = SERVICE_LINKS.find((l) => l.id === this.service.id)!;
    // Each page's blocks have keys of their own (its id), so one created before the last is destroyed cannot be removed by it.
    useJsonLd(`breadcrumb:${this.service.id}`, breadcrumbList(link));
    useJsonLd(`faq:${this.service.id}`, faqPage(this.service));
  }
}

function serviceFor(id: unknown): Service {
  const service = SERVICES.find((s) => s.id === id);
  if (!service) {
    throw new Error(`the route has no service id (${String(id)})`);
  }
  return service;
}
