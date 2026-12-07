import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { SITE_KEY } from '../sites/site-key';
import { SITE_META } from '../sites/site-meta';
import { OfflineBanner } from './offline-banner';
import { SkipLink } from './skip-link';

// The minimal page frame the sites without their own use: a skip link, a header with the site's name as a link home,
// the offline banner, <main id="main"> and a footer. Nothing more: each site stands alone, so there is no navigation to
// the others (only the main site's hub and its About page's one link to the portfolio link out). A site that wants its own header and footer (lan) builds its frame
// from the same pieces (SkipLink, OfflineBanner).
@Component({
  selector: 'aj-site-frame',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [OfflineBanner, SkipLink],
  styleUrl: './site-frame.css',
  template: `
    <aj-skip-link />
    <header>
      <a class="wordmark" href="/">{{ name }}</a>
    </header>
    <aj-offline-banner />
    <main id="main" tabindex="-1">
      <ng-content />
    </main>
    <footer>
      <p>&copy; {{ year }} {{ name }}</p>
    </footer>
  `,
})
export class SiteFrame {
  protected readonly name = SITE_META[inject(SITE_KEY)].name;
  protected readonly year = new Date().getFullYear();
}
