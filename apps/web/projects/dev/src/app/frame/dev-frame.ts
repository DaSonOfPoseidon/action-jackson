import { ChangeDetectionStrategy, Component } from '@angular/core';
import { RouterLink, RouterLinkActive } from '@angular/router';
import { OfflineBanner, SkipLink } from '@aj/shared';
import { RESUME } from '../data/resume';

// The dev site's page frame, built from the same shared pieces as lan's (the skip link, the offline banner) around its own
// header and footer: the name as a wordmark on the left, four links on the right with the current page underlined
// (aria-current="page", styled in styles.css), and a slim footer with the host. On a phone the links wrap under the
// wordmark: four short words need no menu button. <main id="main"> is where the router's page goes. The footer and the
// header are left out of the printed resume (styles.css).
@Component({
  selector: 'aj-dev-frame',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [OfflineBanner, RouterLink, RouterLinkActive, SkipLink],
  host: { class: 'dev-frame' },
  template: `
    <aj-skip-link />
    <header class="top">
      <div class="wrap bar">
        <a class="home" routerLink="/">{{ name }}</a>
        <nav aria-label="Main">
          <a routerLink="/" routerLinkActive ariaCurrentWhenActive="page" [routerLinkActiveOptions]="{ exact: true }">Home</a>
          <a routerLink="/projects" routerLinkActive ariaCurrentWhenActive="page">Projects</a>
          <a routerLink="/about" routerLinkActive ariaCurrentWhenActive="page">About</a>
          <a routerLink="/resume" routerLinkActive ariaCurrentWhenActive="page">Resume</a>
        </nav>
      </div>
    </header>
    <aj-offline-banner />
    <main id="main" tabindex="-1">
      <ng-content />
    </main>
    <footer class="wrap site-footer">
      <p>{{ host }}</p>
    </footer>
  `,
})
export class DevFrame {
  protected readonly name = RESUME.contact.name;
  protected readonly host = RESUME.contact.website;
}
