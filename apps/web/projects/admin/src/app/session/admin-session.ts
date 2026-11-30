import { Injectable, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { type ApiProblem, ApiClient, isOffline, mapFieldErrors } from '@aj/shared';

// What GET /api/admin/auth/me says about the signed-in admin.
export interface AdminUser {
  readonly email: string;
  readonly roles: readonly string[];
}

// signed-in and signed-out are the API's answers (200 and 401). unavailable is no answer (the edge's 503, no connection,
// a 5xx, a body that is not what the API sends): the page says it cannot tell, and never takes that for "signed out".
export type SessionCheck = 'signed-in' | 'signed-out' | 'unavailable';

export type SignInResult =
  | { readonly kind: 'signed-in' }
  // A 400 with field errors, by the field's name in the request (email, password), plus one generic message for an error
  // that belongs to neither.
  | { readonly kind: 'invalid'; readonly errors: Readonly<Record<string, readonly string[]>>; readonly other: readonly string[] }
  // The 401, for every kind of failure: its sentence says nothing about which part was wrong.
  | { readonly kind: 'rejected'; readonly detail: string }
  | { readonly kind: 'rate-limited'; readonly detail?: string; readonly retryAfter?: number }
  | { readonly kind: 'offline' }
  | { readonly kind: 'failed'; readonly detail?: string };

export type SignOutResult = 'signed-out' | 'offline' | 'failed';

export const LOGIN_FIELDS = ['email', 'password'] as const;

export const WRONG_CREDENTIALS = 'Email or password is incorrect.';
const UNREADABLE = 'Your sign-in could not be read. Check both fields and try again.';
const NOT_KEPT = 'You were signed in, but this browser did not keep the session. The admin works only over https.';

function parseUser(body: unknown): AdminUser | null {
  if (typeof body !== 'object' || body === null || Array.isArray(body)) {
    return null;
  }
  const { email, roles } = body as { email?: unknown; roles?: unknown };
  if (typeof email !== 'string' || email.length === 0 || !Array.isArray(roles) || !roles.every((role) => typeof role === 'string')) {
    return null;
  }
  return { email, roles: roles as string[] };
}

// The admin's session, as far as this page knows it. The session itself is the API's cookie, which the page cannot read:
// the page asks (GET auth/me) and remembers the answer. Every state-changing call carries the antiforgery token the page
// asked for just before (Angular's HttpClient sends the XSRF-TOKEN cookie back as X-XSRF-TOKEN), so no attempt reuses an
// old token, and the token is bound to whoever the request is for.
@Injectable({ providedIn: 'root' })
export class AdminSession {
  private readonly api = inject(ApiClient);
  private readonly userState = signal<AdminUser | null>(null);
  private readonly unavailableState = signal(false);

  // The signed-in admin, or null when signed out or not yet known.
  readonly user = this.userState.asReadonly();
  // True while the last check got no answer.
  readonly unavailable = this.unavailableState.asReadonly();

  async check(): Promise<SessionCheck> {
    try {
      const user = parseUser(await firstValueFrom(this.api.get<unknown>('auth/me')));
      if (user) {
        this.userState.set(user);
        this.unavailableState.set(false);
        return 'signed-in';
      }
    } catch (error) {
      if ((error as ApiProblem).status === 401) {
        this.clear();
        return 'signed-out';
      }
    }
    this.userState.set(null);
    this.unavailableState.set(true);
    return 'unavailable';
  }

  // Forgets the user: a sign-out, or an answer of 401 to any admin call.
  clear(): void {
    this.userState.set(null);
    this.unavailableState.set(false);
  }

  async signIn(email: string, password: string): Promise<SignInResult> {
    try {
      // A fresh token for every attempt, so a second try never depends on the first one's.
      await firstValueFrom(this.api.get('auth/antiforgery'));
      await firstValueFrom(this.api.post('auth/login', { email: email.trim(), password }));
    } catch (error) {
      return this.signInFailure(error as ApiProblem);
    }
    const checked = await this.check();
    if (checked === 'signed-in') {
      return { kind: 'signed-in' };
    }
    // The login answered 204 and the next call has no session: the browser dropped the cookie (it is Secure, and a plain
    // http page cannot keep it), or the answer was lost.
    return checked === 'signed-out' ? { kind: 'failed', detail: NOT_KEPT } : { kind: 'offline' };
  }

  async signOut(): Promise<SignOutResult> {
    try {
      await firstValueFrom(this.api.get('auth/antiforgery'));
      await firstValueFrom(this.api.post('auth/logout', undefined));
    } catch (error) {
      const problem = error as ApiProblem;
      // A 401 means there was no session to end.
      if (problem.status !== 401) {
        return isOffline(problem) ? 'offline' : 'failed';
      }
    }
    this.clear();
    return 'signed-out';
  }

  private signInFailure(problem: ApiProblem): SignInResult {
    if (isOffline(problem)) {
      return { kind: 'offline' };
    }
    switch (problem.status) {
      case 400: {
        const sorted = mapFieldErrors(problem.errors, LOGIN_FIELDS, UNREADABLE);
        if (Object.keys(sorted.byField).length > 0 || sorted.other.length > 0) {
          return { kind: 'invalid', errors: sorted.byField, other: sorted.other };
        }
        // No field: the antiforgery check, whose sentence is written for the person at the page.
        return { kind: 'failed', detail: problem.detail };
      }
      case 401:
        return { kind: 'rejected', detail: problem.detail ?? WRONG_CREDENTIALS };
      case 429:
        return { kind: 'rate-limited', detail: problem.detail, retryAfter: problem.retryAfter };
      default:
        return { kind: 'failed' };
    }
  }
}
