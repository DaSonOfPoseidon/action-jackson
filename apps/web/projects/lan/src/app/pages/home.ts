import { ChangeDetectionStrategy, Component } from '@angular/core';
import { RouterLink } from '@angular/router';
import { PACKAGES, PROBLEMS, WHY_US } from '../data/home';
import { CtaBand } from '../ui/cta-band';
import { Hero } from '../ui/hero';
import { NetworkDiagram } from '../ui/network-diagram';

// The home page: the hero with the network path (the engineered alternative), the problem as ruled rows, the four
// packages as rate cards, why us and the call to action. Nothing here calls the API.
@Component({
  selector: 'aj-home',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [CtaBand, Hero, NetworkDiagram, RouterLink],
  template: `
    <aj-hero
      title="Upgrade Your Home Network."
      subtitle="Smart networking and automation for builder-grade homes."
      [primary]="{ label: 'Schedule Consultation', path: '/get-started' }"
      [secondary]="{ label: 'View Packages', path: '/', fragment: 'packages' }"
    >
      <div class="solution">
        <h2 class="solution-title">The engineered alternative.</h2>
        <p class="solution-lede">A properly designed network with segmented traffic, hardwired backbone, and local control.</p>
        <aj-network-diagram />
      </div>
    </aj-hero>

    <section class="band">
      <div class="wrap">
        <h2 class="band-title">Sound familiar?</h2>
        <p class="band-lede">Most builder-grade homes ship with the bare minimum. Here's what that looks like.</p>
        <ul class="problems" role="list">
          @for (problem of problems; track problem.title; let first = $first) {
            <li>
              <h3>{{ problem.title }}</h3>
              <p>{{ first ? problem.long : problem.description }}</p>
            </li>
          }
        </ul>
      </div>
    </section>

    <section id="packages" class="band alt">
      <div class="wrap">
        <h2 class="band-title">Service Packages</h2>
        <p class="band-lede">Hardware billed separately or bundled. Every install includes clean mounting and configuration.</p>
        <ul class="rates" role="list">
          @for (pkg of packages; track pkg.name) {
            <li>
              <article class="rate" [class.featured]="pkg.featured">
                <div class="rate-head">
                  @if (pkg.featured) {
                    <span class="rate-badge">Most Popular</span>
                  }
                  <h3>{{ pkg.name }}</h3>
                  <p class="price">{{ pkg.priceRange }}</p>
                  <p class="ideal">{{ pkg.idealFor }}</p>
                </div>
                <ul class="includes" role="list">
                  @for (item of pkg.includes; track item) {
                    <li>{{ item }}</li>
                  }
                </ul>
                <a class="btn btn-lg" [class.btn-outline]="!pkg.featured" [class.btn-invert]="pkg.featured" routerLink="/get-started">
                  Schedule Consultation
                </a>
              </article>
            </li>
          }
        </ul>
        <p class="more-note">
          Just need a few cable drops or a single service? We do standalone work too — no package required.
          <a class="accent-link" routerLink="/quote">Get a quote</a>.
        </p>
      </div>
    </section>

    <section class="band">
      <div class="wrap">
        <h2 class="band-title">Why Action Jackson?</h2>
        <ul class="reasons" role="list">
          @for (item of whyUs; track item.title) {
            <li>
              <h3>{{ item.title }}</h3>
              <p>{{ item.description }}</p>
            </li>
          }
        </ul>
      </div>
    </section>

    <aj-cta-band />
  `,
})
export class Home {
  protected readonly problems = PROBLEMS;
  protected readonly packages = PACKAGES;
  protected readonly whyUs = WHY_US;
}
