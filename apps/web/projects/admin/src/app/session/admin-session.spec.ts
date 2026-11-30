import { withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { provideSite } from '@aj/shared';
import { AdminSession } from './admin-session';
import { adminUnauthorizedInterceptor } from './unauthorized.interceptor';

function setup() {
  TestBed.configureTestingModule({
    providers: [provideSite('admin', withInterceptors([adminUnauthorizedInterceptor])), provideHttpClientTesting(), provideRouter([])],
  });
  return { session: TestBed.inject(AdminSession), http: TestBed.inject(HttpTestingController) };
}

// Lets the promises of the session run between the test's answers.
const turn = () => new Promise((resolve) => setTimeout(resolve, 0));

const problem = (status: number, extra: object = {}) => ({ type: 'about:blank', title: 'Problem', status, ...extra });

describe('AdminSession', () => {
  afterEach(() => {
    TestBed.inject(HttpTestingController).verify();
    document.cookie = 'XSRF-TOKEN=; expires=Thu, 01 Jan 1970 00:00:00 GMT; path=/';
  });

  describe('check', () => {
    it('keeps the user of a 200', async () => {
      const { session, http } = setup();
      const result = session.check();
      http.expectOne('/api/admin/auth/me').flush({ email: 'a@example.test', roles: ['superadmin'] });

      expect(await result).toBe('signed-in');
      expect(session.user()).toEqual({ email: 'a@example.test', roles: ['superadmin'] });
      expect(session.unavailable()).toBe(false);
    });

    it('is signed out on a 401, and forgets the user', async () => {
      const { session, http } = setup();
      const first = session.check();
      http.expectOne('/api/admin/auth/me').flush({ email: 'a@example.test', roles: [] });
      await first;

      const result = session.check();
      http.expectOne('/api/admin/auth/me').flush(problem(401), { status: 401, statusText: 'Unauthorized' });

      expect(await result).toBe('signed-out');
      expect(session.user()).toBeNull();
    });

    it.each([
      ['a 503 from the edge', 503],
      ['a 500', 500],
      ['no answer', 0],
    ])('is unavailable, not signed out, on %s', async (_name, status) => {
      const { session, http } = setup();
      const result = session.check();
      const request = http.expectOne('/api/admin/auth/me');
      if (status === 0) {
        request.error(new ProgressEvent('error'));
      } else {
        request.flush(problem(status), { status, statusText: 'Error' });
      }

      expect(await result).toBe('unavailable');
      expect(session.user()).toBeNull();
      expect(session.unavailable()).toBe(true);
    });

    it.each([
      ['an answer that is not json', 'not json'],
      ['an object without an email', { roles: [] }],
      ['an email that is not text', { email: 4, roles: [] }],
      ['roles that are not a list', { email: 'a@example.test', roles: 'admin' }],
      ['null', null],
    ])('is unavailable for %s', async (_name, body) => {
      const { session, http } = setup();
      const result = session.check();
      http.expectOne('/api/admin/auth/me').flush(body);

      expect(await result).toBe('unavailable');
      expect(session.user()).toBeNull();
    });

    it('clears the unavailable flag when the next check works', async () => {
      const { session, http } = setup();
      const failed = session.check();
      http.expectOne('/api/admin/auth/me').flush(problem(503), { status: 503, statusText: 'Unavailable' });
      await failed;
      const worked = session.check();
      http.expectOne('/api/admin/auth/me').flush({ email: 'a@example.test', roles: ['admin'] });
      await worked;

      expect(session.unavailable()).toBe(false);
    });
  });

  describe('signIn', () => {
    it('asks for a fresh antiforgery token, posts the credentials with it, then reads the session', async () => {
      const { session, http } = setup();
      const result = session.signIn('  a@example.test ', 'secret password');

      // The browser keeps the cookie of the antiforgery answer before the page's next call.
      document.cookie = 'XSRF-TOKEN=token-from-the-api; path=/';
      http.expectOne({ method: 'GET', url: '/api/admin/auth/antiforgery' }).flush(null, { status: 204, statusText: 'No Content' });
      await turn();
      const login = http.expectOne({ method: 'POST', url: '/api/admin/auth/login' });
      expect(login.request.body).toEqual({ email: 'a@example.test', password: 'secret password' });
      expect(login.request.headers.get('X-XSRF-TOKEN')).toBe('token-from-the-api');
      login.flush(null, { status: 204, statusText: 'No Content' });
      await turn();
      http.expectOne({ method: 'GET', url: '/api/admin/auth/me' }).flush({ email: 'a@example.test', roles: ['superadmin'] });

      expect(await result).toEqual({ kind: 'signed-in' });
      expect(session.user()?.email).toBe('a@example.test');
    });

    async function failLogin(status: number, body: object, headers: Record<string, string> = {}) {
      const { session, http } = setup();
      const result = session.signIn('a@example.test', 'wrong');
      http.expectOne('/api/admin/auth/antiforgery').flush(null, { status: 204, statusText: 'No Content' });
      await turn();
      http.expectOne({ method: 'POST', url: '/api/admin/auth/login' }).flush(body, { status, statusText: 'Error', headers });
      return { result: await result, session };
    }

    it('says the API\'s sentence for a 401, and stays signed out', async () => {
      const { result, session } = await failLogin(401, problem(401, { detail: 'Email or password is incorrect.' }));

      expect(result).toEqual({ kind: 'rejected', detail: 'Email or password is incorrect.' });
      expect(session.user()).toBeNull();
    });

    it('has a sentence of its own for a 401 with none', async () => {
      const { result } = await failLogin(401, problem(401));

      expect(result).toEqual({ kind: 'rejected', detail: 'Email or password is incorrect.' });
    });

    it('maps a 400 validation problem onto the two fields', async () => {
      const { result } = await failLogin(
        400,
        problem(400, { errors: { email: ['Enter a valid email address.'], password: ['Enter your password.'] } }),
      );

      expect(result).toEqual({
        kind: 'invalid',
        errors: { email: ['Enter a valid email address.'], password: ['Enter your password.'] },
        other: [],
      });
    });

    it('reports an error for a field the form does not have as one generic message', async () => {
      const { result } = await failLogin(400, problem(400, { errors: { $: ['The JSON value could not be converted.'] } }));

      expect(result).toEqual({ kind: 'invalid', errors: {}, other: ['Your sign-in could not be read. Check both fields and try again.'] });
    });

    it('shows the API\'s detail for a 400 with no fields (the antiforgery check)', async () => {
      const { result } = await failLogin(
        400,
        problem(400, { detail: "The request's antiforgery token is missing or invalid. Reload the page and try again." }),
      );

      expect(result).toEqual({
        kind: 'failed',
        detail: "The request's antiforgery token is missing or invalid. Reload the page and try again.",
      });
    });

    it('passes on a 429 with its sentence and its wait', async () => {
      const { result } = await failLogin(
        429,
        problem(429, { detail: 'Too many failed sign-in attempts from this IP, please try again in 15 minutes.' }),
        { 'Retry-After': '900' },
      );

      expect(result).toEqual({
        kind: 'rate-limited',
        detail: 'Too many failed sign-in attempts from this IP, please try again in 15 minutes.',
        retryAfter: 900,
      });
    });

    it('is offline for the edge\'s 503', async () => {
      const { result } = await failLogin(503, problem(503, { detail: 'The service is unavailable.' }));

      expect(result).toEqual({ kind: 'offline' });
    });

    it('is offline when the antiforgery call cannot be answered, and never posts the credentials', async () => {
      const { session, http } = setup();
      const result = session.signIn('a@example.test', 'secret password');
      http.expectOne('/api/admin/auth/antiforgery').flush(problem(503), { status: 503, statusText: 'Unavailable' });

      expect(await result).toEqual({ kind: 'offline' });
      http.expectNone('/api/admin/auth/login');
    });

    it('is a plain failure for a 500, with no detail of the server\'s', async () => {
      const { result } = await failLogin(500, problem(500, { detail: 'secret internals' }));

      expect(result).toEqual({ kind: 'failed' });
    });

    it('says so when the sign-in worked but the browser kept no session', async () => {
      const { session, http } = setup();
      const result = session.signIn('a@example.test', 'secret password');
      http.expectOne('/api/admin/auth/antiforgery').flush(null, { status: 204, statusText: 'No Content' });
      await turn();
      http.expectOne({ method: 'POST', url: '/api/admin/auth/login' }).flush(null, { status: 204, statusText: 'No Content' });
      await turn();
      http.expectOne('/api/admin/auth/me').flush(problem(401), { status: 401, statusText: 'Unauthorized' });

      const outcome = await result;
      expect(outcome.kind).toBe('failed');
      expect(outcome).toMatchObject({ detail: expect.stringContaining('did not keep') });
      expect(session.user()).toBeNull();
    });
  });

  describe('signOut', () => {
    async function signedIn() {
      const made = setup();
      const check = made.session.check();
      made.http.expectOne('/api/admin/auth/me').flush({ email: 'a@example.test', roles: ['admin'] });
      await check;
      return made;
    }

    it('asks for a token, posts the logout with it, and forgets the user', async () => {
      const { session, http } = await signedIn();
      const result = session.signOut();
      document.cookie = 'XSRF-TOKEN=logout-token; path=/';
      http.expectOne({ method: 'GET', url: '/api/admin/auth/antiforgery' }).flush(null, { status: 204, statusText: 'No Content' });
      await turn();
      const logout = http.expectOne({ method: 'POST', url: '/api/admin/auth/logout' });
      expect(logout.request.headers.get('X-XSRF-TOKEN')).toBe('logout-token');
      logout.flush(null, { status: 204, statusText: 'No Content' });

      expect(await result).toBe('signed-out');
      expect(session.user()).toBeNull();
    });

    it('treats a 401 as signed out', async () => {
      const { session, http } = await signedIn();
      const result = session.signOut();
      http.expectOne('/api/admin/auth/antiforgery').flush(null, { status: 204, statusText: 'No Content' });
      await turn();
      http.expectOne('/api/admin/auth/logout').flush(problem(401), { status: 401, statusText: 'Unauthorized' });

      expect(await result).toBe('signed-out');
      expect(session.user()).toBeNull();
    });

    it('stays signed in when the edge is down, and says it is offline', async () => {
      const { session, http } = await signedIn();
      const result = session.signOut();
      http.expectOne('/api/admin/auth/antiforgery').flush(problem(503), { status: 503, statusText: 'Unavailable' });

      expect(await result).toBe('offline');
      expect(session.user()?.email).toBe('a@example.test');
    });

    it('stays signed in after another failure', async () => {
      const { session, http } = await signedIn();
      const result = session.signOut();
      http.expectOne('/api/admin/auth/antiforgery').flush(null, { status: 204, statusText: 'No Content' });
      await turn();
      http.expectOne('/api/admin/auth/logout').flush(problem(500), { status: 500, statusText: 'Error' });

      expect(await result).toBe('failed');
      expect(session.user()?.email).toBe('a@example.test');
    });
  });
});

describe('the XSRF header', () => {
  afterEach(() => {
    TestBed.inject(HttpTestingController).verify();
    document.cookie = 'XSRF-TOKEN=; expires=Thu, 01 Jan 1970 00:00:00 GMT; path=/';
  });

  it('is sent by the app\'s http client on a post to the admin API, from the XSRF-TOKEN cookie', async () => {
    const { session, http } = setup();
    document.cookie = 'XSRF-TOKEN=abc123; path=/';
    const result = session.signOut();
    http.expectOne('/api/admin/auth/antiforgery').flush(null, { status: 204, statusText: 'No Content' });
    await turn();
    const logout = http.expectOne('/api/admin/auth/logout');

    expect(logout.request.headers.get('X-XSRF-TOKEN')).toBe('abc123');
    logout.flush(null, { status: 204, statusText: 'No Content' });
    await result;
  });

  it('is not sent on a get', async () => {
    const { session, http } = setup();
    document.cookie = 'XSRF-TOKEN=abc123; path=/';
    const result = session.check();
    const me = http.expectOne('/api/admin/auth/me');

    expect(me.request.headers.has('X-XSRF-TOKEN')).toBe(false);
    me.flush({ email: 'a@example.test', roles: [] });
    await result;
  });
});
