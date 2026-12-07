import { ChangeDetectionStrategy, Component } from '@angular/core';
import { type IsActiveMatchOptions, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { OfflineBanner, SITE_META, SOCIALS, SkipLink } from '@aj/shared';

// The slim frame of the main site's pages other than the hub (About, the blog, a post, the not-found page), built from the
// same shared pieces as the other sites' (the skip link, the offline banner) around its own header and footer: the name as
// a wordmark that goes home, About and Blog with the current page marked (aria-current="page", styled in the component's
// CSS), and a footer with the RSS feed and Jackson's two public profiles. The hub is its own whole screen and has none of
// this (app.routes.ts). <main id="main"> is where the router's page goes.
@Component({
  selector: 'aj-main-frame',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [OfflineBanner, RouterLink, RouterLinkActive, SkipLink],
  styleUrl: './main-frame.css',
  template: `
    <aj-skip-link />
    <header>
      <div class="bar">
        <a class="home" routerLink="/">{{ name }}</a>
        <nav aria-label="Main">
          <a routerLink="/about" routerLinkActive ariaCurrentWhenActive="page" [routerLinkActiveOptions]="activeOptions">About</a>
          <a routerLink="/blog" routerLinkActive ariaCurrentWhenActive="page" [routerLinkActiveOptions]="activeOptions">Blog</a>
        </nav>
      </div>
    </header>
    <aj-offline-banner />
    <main id="main" tabindex="-1">
      <ng-content />
    </main>
    <footer>
      <p>&copy; {{ year }} {{ name }}</p>
      <ul aria-label="Feeds and profiles">
        <li><a href="/rss.xml">RSS</a></li>
        @for (social of profiles; track social.key) {
          <li>
            <a [href]="social.href" rel="noopener">{{ social.label }}</a>
          </li>
        }
      </ul>
    </footer>
  `,
})
export class MainFrame {
  // The path alone decides which link is current: a tracking query string or a fragment on the address does not unmark it.
  protected readonly activeOptions: IsActiveMatchOptions = { paths: 'exact', queryParams: 'ignored', matrixParams: 'ignored', fragment: 'ignored' };
  protected readonly name = SITE_META['main'].name;
  protected readonly year = new Date().getFullYear();
  protected readonly profiles = SOCIALS.filter((social) => social.key !== 'email');
}

// The route component that puts its child routes inside the frame (the shared FramedPage does the same with the shared frame).
@Component({
  selector: 'aj-main-framed-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [MainFrame, RouterOutlet],
  template: `
    <aj-main-frame>
      <router-outlet />
    </aj-main-frame>
  `,
})
export class MainFramedPage {}
