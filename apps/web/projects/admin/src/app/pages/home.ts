import { DOCUMENT } from '@angular/common';
import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { Router } from '@angular/router';
import { AdminSession } from '../session/admin-session';
import { loginUrl } from '../session/next-path';

// The admin's home page, behind the session guard. The admin's sections (quotes, schedule, invoices, ...) arrive in later
// units; until then it says who is signed in. With no answer from the API it says it cannot tell, and offers another try.
@Component({
  selector: 'aj-admin-home',
  changeDetection: ChangeDetectionStrategy.OnPush,
  styleUrl: './home.css',
  template: `
    <h1>Admin</h1>
    @if (session.user(); as user) {
      <p>Signed in as <strong class="email">{{ user.email }}</strong>.</p>
      <p>The admin sections arrive in later units.</p>
    }
    <div role="status" aria-live="polite">
      @if (!session.user() && session.unavailable()) {
        <p class="notice">Your session could not be checked right now, because the admin can't reach its server.</p>
        <button type="button" class="retry" [disabled]="checking()" (click)="retry()">Try again</button>
      }
    </div>
  `,
})
export class Home {
  protected readonly session = inject(AdminSession);
  private readonly router = inject(Router);
  private readonly document = inject(DOCUMENT);

  protected readonly checking = signal(false);

  protected async retry(): Promise<void> {
    this.checking.set(true);
    try {
      if ((await this.session.check()) === 'signed-out') {
        await this.router.navigateByUrl(loginUrl(this.router.url, this.document.location.origin));
      }
    } finally {
      this.checking.set(false);
    }
  }
}
