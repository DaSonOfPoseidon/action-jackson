import { ChangeDetectionStrategy, Component } from '@angular/core';
import { OfflineBanner, SkipLink } from '@aj/shared';
import { SiteFooter } from './site-footer';
import { SiteNav } from './site-nav';

// The lan site's page frame. The shared SiteFrame has a plain header and footer; lan needs its own, so this frame is
// built from the same shared pieces (the skip link, the offline banner) around its own header bar and footer.
// <main id="main"> is where the router's page goes.
//
// The <header> is only a landmark (display: contents): the bar inside it stays at the top of the page.
@Component({
  selector: 'aj-lan-frame',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [OfflineBanner, SiteFooter, SiteNav, SkipLink],
  host: { class: 'lan-frame' },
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
export class LanFrame {}
