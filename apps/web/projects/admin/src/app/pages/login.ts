import { DOCUMENT } from '@angular/common';
import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { FormField, form, validate } from '@angular/forms/signals';
import { ActivatedRoute, Router } from '@angular/router';
import { type SignInResult, AdminSession } from '../session/admin-session';
import { safeNextPath } from '../session/next-path';

interface LoginModel {
  email: string;
  password: string;
}

// What the page says about a sign-in that did not work and belongs to no field. Written for the person at the page.
export const LOGIN_COPY = {
  offline: "Sign-in did not happen: the admin can't reach its server right now. Try again in a moment.",
  rateLimited: 'Too many sign-in attempts. Try again later.',
  failed: 'Sign-in did not work. Try again.',
} as const;

type Status =
  | { readonly kind: 'idle' }
  | { readonly kind: 'sending' }
  // A sentence for the alert region: the API's own for a 401, a 429 and the antiforgery check, ours for the rest.
  | { readonly kind: 'problem'; readonly message: string };

const FIELDS = [
  { path: 'email', id: 'login-email' },
  { path: 'password', id: 'login-password' },
] as const;

type FieldPath = (typeof FIELDS)[number]['path'];

// The sign-in page (/login). It posts to POST /api/admin/auth/login through AdminSession, which asks for a fresh
// antiforgery token first. Client checks state only that both fields are filled in: what an email address is, and whether
// the account exists, are the API's to say, and every failed sign-in gets the one 401 sentence, so nothing here tells which
// part was wrong. The page the admin was sent from comes back as `next`, which is untrusted and sanitised before it is used.
@Component({
  selector: 'aj-login',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [FormField],
  styleUrl: './login.css',
  template: `
    <section class="card" aria-labelledby="login-title">
      <h1 id="login-title">Sign in</h1>
      <p class="lede">Administration for Action Jackson Installs.</p>

      <form novalidate (submit)="submit($event)">
        <div class="field">
          <label for="login-email">Email</label>
          <input
            id="login-email"
            type="email"
            autocomplete="username"
            autocapitalize="none"
            spellcheck="false"
            [formField]="f.email"
            [attr.aria-invalid]="invalid('email')"
            [attr.aria-describedby]="describedBy('email')"
            (input)="clearServer('email')"
          />
          @if (errorText('email'); as text) {
            <p id="login-email-error" class="error"><span class="sr-only">Error: </span>{{ text }}</p>
          }
        </div>

        <div class="field">
          <label for="login-password">Password</label>
          <input
            id="login-password"
            type="password"
            autocomplete="current-password"
            [formField]="f.password"
            [attr.aria-invalid]="invalid('password')"
            [attr.aria-describedby]="describedBy('password')"
            (input)="clearServer('password')"
          />
          @if (errorText('password'); as text) {
            <p id="login-password-error" class="error"><span class="sr-only">Error: </span>{{ text }}</p>
          }
        </div>

        <button type="submit" class="submit" [disabled]="sending()">{{ sending() ? 'Signing in…' : 'Sign in' }}</button>
      </form>

      <div class="status" role="status" aria-live="polite">
        @if (sending()) {
          <p>Signing in…</p>
        }
      </div>
      <div class="status" role="alert">
        @if (problem(); as message) {
          <p class="notice">{{ message }}</p>
        }
      </div>
    </section>
  `,
})
export class Login {
  private readonly session = inject(AdminSession);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly document = inject(DOCUMENT);

  protected readonly model = signal<LoginModel>({ email: '', password: '' });
  protected readonly f = form(this.model, (path) => {
    validate(path.email, ({ value }) => (value().trim() ? undefined : { kind: 'required', message: 'Enter your email address.' }));
    validate(path.password, ({ value }) => (value() ? undefined : { kind: 'required', message: 'Enter your password.' }));
  });

  protected readonly status = signal<Status>({ kind: 'idle' });
  protected readonly sending = computed(() => this.status().kind === 'sending');
  protected readonly problem = computed(() => {
    const status = this.status();
    return status.kind === 'problem' ? status.message : '';
  });

  // Set once a submit was tried: from then on every field shows its client error, not only the ones already left.
  private readonly attempted = signal(false);
  // The API's messages by field, from its last 400. A field's messages go when the admin changes it.
  private readonly serverErrors = signal<Readonly<Partial<Record<FieldPath, readonly string[]>>>>({});

  private readonly messages = computed(() => {
    const shown: Partial<Record<FieldPath, readonly string[]>> = {};
    const attempted = this.attempted();
    const server = this.serverErrors();
    for (const { path } of FIELDS) {
      const state = this.f[path]();
      const client = attempted || state.touched() ? state.errors().flatMap((error) => (error.message ? [error.message] : [])) : [];
      const list = client.length > 0 ? client : (server[path] ?? []);
      if (list.length > 0) {
        shown[path] = list;
      }
    }
    return shown;
  });

  protected errorText(path: FieldPath): string {
    return this.messages()[path]?.join(' ') ?? '';
  }

  protected invalid(path: FieldPath): 'true' | null {
    return this.messages()[path] ? 'true' : null;
  }

  protected describedBy(path: FieldPath): string | null {
    return this.messages()[path] ? `login-${path}-error` : null;
  }

  protected clearServer(path: FieldPath): void {
    if (this.serverErrors()[path]) {
      this.serverErrors.update(({ [path]: _gone, ...rest }) => rest);
    }
  }

  protected async submit(event: Event): Promise<void> {
    // Never a native submit: the credentials are sent below, or nothing is, and never in a URL.
    event.preventDefault();
    // One request at a time: a second Enter arrives before the button shows it is disabled.
    if (this.sending()) {
      return;
    }
    this.attempted.set(true);
    const firstInvalid = FIELDS.find(({ path }) => this.messages()[path]);
    if (firstInvalid) {
      this.status.set({ kind: 'idle' });
      this.focus(firstInvalid.id);
      return;
    }

    this.status.set({ kind: 'sending' });
    this.serverErrors.set({});
    const { email, password } = this.model();
    this.apply(await this.session.signIn(email, password));
  }

  private apply(result: SignInResult): void {
    switch (result.kind) {
      case 'signed-in': {
        this.status.set({ kind: 'idle' });
        this.model.set({ email: '', password: '' });
        const next = safeNextPath(this.route.snapshot.queryParamMap.get('next'), this.document.location.origin);
        void this.router.navigateByUrl(next);
        return;
      }
      case 'invalid': {
        const errors: Partial<Record<FieldPath, readonly string[]>> = {};
        for (const { path } of FIELDS) {
          if (result.errors[path]) {
            errors[path] = result.errors[path];
          }
        }
        this.serverErrors.set(errors);
        this.status.set(result.other.length > 0 ? { kind: 'problem', message: result.other.join(' ') } : { kind: 'idle' });
        const first = FIELDS.find(({ path }) => errors[path]);
        if (first) {
          this.focus(first.id);
        }
        return;
      }
      case 'rejected':
        // The password is cleared, and the admin goes back to it; the email stays.
        this.model.update((model) => ({ ...model, password: '' }));
        this.status.set({ kind: 'problem', message: result.detail });
        this.focus('login-password');
        return;
      case 'rate-limited':
        this.status.set({ kind: 'problem', message: result.detail ?? LOGIN_COPY.rateLimited });
        return;
      case 'offline':
        this.status.set({ kind: 'problem', message: LOGIN_COPY.offline });
        return;
      case 'failed':
        this.status.set({ kind: 'problem', message: result.detail ?? LOGIN_COPY.failed });
        return;
    }
  }

  // The control is on again once the request is over: the page that disabled the button moved focus off it.
  private focus(id: string): void {
    queueMicrotask(() => this.document.getElementById(id)?.focus());
  }
}
