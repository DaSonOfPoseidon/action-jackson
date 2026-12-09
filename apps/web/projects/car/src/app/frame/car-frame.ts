import { ChangeDetectionStrategy, Component } from '@angular/core';
import { OfflineBanner, SkipLink } from '@aj/shared';
import { SiteFooter } from './site-footer';
import { SiteNav } from './site-nav';

// The car site's page frame, built from the shared pieces (the skip link, the offline banner) around its own header and slim footer.
// <main id="main"> is where the router's page goes. There is no strip of links to the other sites: the site stands alone.
@Component({
  selector: 'aj-car-frame',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [OfflineBanner, SiteFooter, SiteNav, SkipLink],
  host: { class: 'car-frame' },
  template: `
    <aj-skip-link />
    <header class="site-header">
      <aj-site-nav />
    </header>
    <aj-offline-banner />
    <main id="main" tabindex="-1">
      <ng-content />
    </main>
    <aj-site-footer />
  `,
})
export class CarFrame {}
