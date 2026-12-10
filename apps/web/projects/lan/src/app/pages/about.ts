import { ChangeDetectionStrategy, Component } from '@angular/core';
import { DIFFERENTIATORS, EXPERTISE } from '../data/about';
import { CtaBand } from '../ui/cta-band';
import { Hero } from '../ui/hero';

// The about page, ported from frontend/app/(business)/about/page.tsx: hero, the four areas of expertise (the home page's
// "why" cards), what sets the work apart (ruled, numbered rows), where the business is, and the call to action.
@Component({
  selector: 'aj-about',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [CtaBand, Hero],
  template: `
    <aj-hero
      title="Home Network Performance Specialist."
      subtitle="Engineering reliable, secure infrastructure for modern homes in Columbia, MO."
      [primary]="{ label: 'Schedule Consultation', path: '/get-started' }"
    />

    <section class="band">
      <div class="wrap">
        <h2 class="band-title">Core Expertise</h2>
        <p class="band-lede">Focused skill set, applied consistently across every project.</p>
        <ul class="reasons" role="list">
          @for (item of expertise; track item.title) {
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
        <h2 class="band-title">The Action Jackson Installs Difference</h2>
        <p class="band-lede">
          This isn't just cable drops and router reboots. Every install is an engineered solution — designed for the home it lives in,
          documented for the people who use it.
        </p>
        <ol class="numbered" role="list">
          @for (item of differentiators; track item.title) {
            <li>
              <h3>{{ item.title }}</h3>
              <p>{{ item.description }}</p>
            </li>
          }
        </ol>
        <p class="place">Based in <strong>Columbia, MO</strong> &middot; Serving mid-Missouri</p>
      </div>
    </section>

    <aj-cta-band headline="Let's talk about your home network." subtext="Schedule a consultation to talk through your home network." />
  `,
})
export class About {
  protected readonly expertise = EXPERTISE;
  protected readonly differentiators = DIFFERENTIATORS;
}
