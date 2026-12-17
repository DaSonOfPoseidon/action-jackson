import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { Router, RouterLink, RouterLinkActive } from '@angular/router';
import { ApiClient, SITE_KEY, SITE_META, SkipLink } from '@aj/shared';
import { AdminSession } from '../session/admin-session';

export const ADMIN_OFFLINE_COPY = "The admin can't reach its server right now. Try again in a moment.";
export const SIGN_OUT_OFFLINE_COPY = "You are still signed in: the admin can't reach its server, so signing out did not happen. Try again in a moment.";
export const SIGN_OUT_FAILED_COPY = 'You are still signed in: signing out did not work. Try again.';

// The sections of the admin, in the nav. Later units add theirs here; a section appears for a signed-in admin only.
export const ADMIN_NAV: readonly { readonly label: string; readonly path: string; readonly exact: boolean }[] = [
  { label: 'Home', path: '/', exact: true },
  { label: 'Consultations', path: '/consultations', exact: false },
  { label: 'Quotes', path: '/quotes', exact: false },
  { label: 'Invoices', path: '/invoices', exact: false },
  { label: 'Appointments', path: '/appointments', exact: false },
  { label: 'Refused requests', path: '/refused-requests', exact: false },
  { label: 'Availability', path: '/availability', exact: false },
  { label: 'Catalog', path: '/catalog', exact: false },
  { label: 'Vehicle prices', path: '/vehicle-prices', exact: false },
  { label: 'Visits', path: '/visits', exact: false },
  { label: 'Errors', path: '/errors', exact: false },
  { label: 'Performance', path: '/performance', exact: false },
  { label: 'Settings', path: '/settings', exact: false },
];

// The admin's page frame: the skip link, a header with the wordmark, the nav and, for a signed-in admin, their email and a
// Sign out button, a notice while the server cannot be reached, <main id="main"> where the router's page goes, and a
// footer. The shared SiteFrame is not used because its offline notice talks about the booking system, which the admin
// does not have; the live regions are always in the page and only their text comes and goes, so a screen reader
// announces them. The nav marks the current section with aria-current="page" and an underline.
@Component({
  selector: 'aj-admin-frame',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, RouterLinkActive, SkipLink],
  styleUrl: './admin-frame.css',
  template: `
    <aj-skip-link />
    <header>
      <a class="wordmark" routerLink="/">{{ name }}</a>
      @if (session.user(); as user) {
        <nav class="sections" aria-label="Sections">
          @for (item of nav; track item.path) {
            <a
              [routerLink]="item.path"
              routerLinkActive="current"
              ariaCurrentWhenActive="page"
              [routerLinkActiveOptions]="{ exact: item.exact }"
              >{{ item.label }}</a
            >
          }
        </nav>
        <div class="who">
          <span class="email">Signed in as <strong>{{ user.email }}</strong></span>
          <button type="button" class="sign-out btn btn-quiet" [disabled]="signingOut()" (click)="signOut()">Sign out</button>
        </div>
      }
    </header>
    <div class="notices">
      <div role="status" aria-live="polite">
        @if (!api.online()) {
          <p class="notice">{{ offline }}</p>
        }
      </div>
      <div role="alert">
        @if (signOutProblem(); as problem) {
          <p class="notice">{{ problem }}</p>
        }
      </div>
    </div>
    <main id="main" tabindex="-1">
      <ng-content />
    </main>
    <footer>
      <p>&copy; {{ year }} {{ name }}</p>
    </footer>
  `,
})
export class AdminFrame {
  protected readonly session = inject(AdminSession);
  protected readonly api = inject(ApiClient);
  private readonly router = inject(Router);

  protected readonly name = SITE_META[inject(SITE_KEY)].name;
  protected readonly year = new Date().getFullYear();
  protected readonly offline = ADMIN_OFFLINE_COPY;
  protected readonly nav = ADMIN_NAV;
  protected readonly signingOut = signal(false);
  protected readonly signOutProblem = signal('');

  protected async signOut(): Promise<void> {
    if (this.signingOut()) {
      return;
    }
    this.signingOut.set(true);
    this.signOutProblem.set('');
    try {
      const result = await this.session.signOut();
      if (result === 'signed-out') {
        await this.router.navigateByUrl('/login');
      } else {
        this.signOutProblem.set(result === 'offline' ? SIGN_OUT_OFFLINE_COPY : SIGN_OUT_FAILED_COPY);
      }
    } finally {
      this.signingOut.set(false);
    }
  }
}
