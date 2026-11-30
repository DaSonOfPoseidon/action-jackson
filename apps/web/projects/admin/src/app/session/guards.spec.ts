import { HttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ChangeDetectionStrategy, Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { provideSite } from '@aj/shared';
import { AdminSession } from './admin-session';
import { signedInGuard, signedOutGuard } from './guards';
import { adminUnauthorizedInterceptor } from './unauthorized.interceptor';

@Component({ selector: 'aj-stub', changeDetection: ChangeDetectionStrategy.OnPush, template: '' })
class Stub {}

function setup() {
  TestBed.configureTestingModule({
    providers: [
      provideSite('admin', withInterceptors([adminUnauthorizedInterceptor])),
      provideHttpClientTesting(),
      provideRouter([
        { path: 'login', canActivate: [signedOutGuard], component: Stub },
        {
          path: '',
          canActivate: [signedInGuard],
          children: [
            { path: '', component: Stub },
            { path: 'quotes/:id', component: Stub },
            { path: '**', component: Stub },
          ],
        },
      ]),
    ],
  });
  return { router: TestBed.inject(Router), http: TestBed.inject(HttpTestingController), session: TestBed.inject(AdminSession) };
}

const ME = { email: 'a@example.test', roles: ['superadmin'] };
const unauthorized = { status: 401, statusText: 'Unauthorized' };
const unavailable = { status: 503, statusText: 'Unavailable' };
const turn = () => new Promise((resolve) => setTimeout(resolve, 0));

describe('the admin routes', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  describe('signedInGuard', () => {
    it('sends a signed-out visitor to the sign-in page, coming back to the page they asked for', async () => {
      const { router, http } = setup();
      const navigation = router.navigateByUrl('/quotes/7?tab=a#top');
      await turn();
      http.expectOne('/api/admin/auth/me').flush({ title: 'Unauthorized', status: 401 }, unauthorized);
      // The sign-in page's own guard asks again, inside the same navigation.
      await turn();
      http.expectOne('/api/admin/auth/me').flush({ title: 'Unauthorized', status: 401 }, unauthorized);
      await navigation;

      expect(router.url).toBe('/login?next=%2Fquotes%2F7%3Ftab%3Da%23top');
    });

    it('asks to come back to / when the visitor asked for the home page', async () => {
      const { router, http } = setup();
      const navigation = router.navigateByUrl('/');
      await turn();
      http.expectOne('/api/admin/auth/me').flush({ title: 'Unauthorized', status: 401 }, unauthorized);
      await turn();
      http.expectOne('/api/admin/auth/me').flush({ title: 'Unauthorized', status: 401 }, unauthorized);
      await navigation;

      expect(router.url).toBe('/login?next=%2F');
    });

    it('opens the page for a signed-in admin and keeps who they are', async () => {
      const { router, http, session } = setup();
      const navigation = router.navigateByUrl('/quotes/7');
      await turn();
      http.expectOne('/api/admin/auth/me').flush(ME);

      expect(await navigation).toBe(true);
      expect(router.url).toBe('/quotes/7');
      expect(session.user()).toEqual(ME);
    });

    it('does not ask again for a session it already knows', async () => {
      const { router, http } = setup();
      const first = router.navigateByUrl('/');
      await turn();
      http.expectOne('/api/admin/auth/me').flush(ME);
      await first;

      await router.navigateByUrl('/quotes/7');

      http.expectNone('/api/admin/auth/me');
      expect(router.url).toBe('/quotes/7');
    });

    it('opens the page, not the sign-in page, when the API cannot answer', async () => {
      const { router, http, session } = setup();
      const navigation = router.navigateByUrl('/');
      await turn();
      http.expectOne('/api/admin/auth/me').flush({ title: 'Service Unavailable', status: 503 }, unavailable);

      expect(await navigation).toBe(true);
      expect(router.url).toBe('/');
      expect(session.unavailable()).toBe(true);
    });

    it('treats an unknown path like any other: it needs a session first', async () => {
      const { router, http } = setup();
      const navigation = router.navigateByUrl('/nothing/here');
      await turn();
      http.expectOne('/api/admin/auth/me').flush({ title: 'Unauthorized', status: 401 }, unauthorized);
      await turn();
      http.expectOne('/api/admin/auth/me').flush({ title: 'Unauthorized', status: 401 }, unauthorized);
      await navigation;

      expect(router.url).toBe('/login?next=%2Fnothing%2Fhere');
    });
  });

  describe('signedOutGuard', () => {
    it('shows the sign-in page to a signed-out visitor', async () => {
      const { router, http } = setup();
      const navigation = router.navigateByUrl('/login?next=%2Fquotes');
      await turn();
      http.expectOne('/api/admin/auth/me').flush({ title: 'Unauthorized', status: 401 }, unauthorized);

      expect(await navigation).toBe(true);
      expect(router.url).toBe('/login?next=%2Fquotes');
    });

    it('sends a signed-in admin to the home page', async () => {
      const { router, http } = setup();
      const navigation = router.navigateByUrl('/login');
      await turn();
      http.expectOne('/api/admin/auth/me').flush(ME);
      await navigation;

      expect(router.url).toBe('/');
    });

    it('shows the sign-in page when the API cannot answer, so its offline notice can say so', async () => {
      const { router, http } = setup();
      const navigation = router.navigateByUrl('/login');
      await turn();
      http.expectOne('/api/admin/auth/me').flush({ title: 'Service Unavailable', status: 503 }, unavailable);

      expect(await navigation).toBe(true);
      expect(router.url).toBe('/login');
    });
  });

  describe('adminUnauthorizedInterceptor', () => {
    async function signedInAt(url: string) {
      const made = setup();
      const first = made.router.navigateByUrl(url);
      await turn();
      made.http.expectOne('/api/admin/auth/me').flush(ME);
      await first;
      return made;
    }

    it('sends the admin to sign in again, back to this page, when an admin call is answered 401', async () => {
      const { router, http, session } = await signedInAt('/quotes/7?tab=a');
      const failure = new Promise<unknown>((resolve) => TestBed.inject(HttpClient).get('/api/admin/quotes').subscribe({ error: resolve }));
      http.expectOne('/api/admin/quotes').flush({ title: 'Unauthorized', status: 401 }, unauthorized);
      await failure;
      await turn();
      http.expectOne('/api/admin/auth/me').flush({ title: 'Unauthorized', status: 401 }, unauthorized);
      await turn();

      expect(session.user()).toBeNull();
      expect(router.url).toBe('/login?next=%2Fquotes%2F7%3Ftab%3Da');
    });

    it('lets the caller see the failure', async () => {
      const { http } = await signedInAt('/');
      const failure = new Promise<{ status: number }>((resolve) => TestBed.inject(HttpClient).get('/api/admin/quotes').subscribe({ error: resolve }));
      http.expectOne('/api/admin/quotes').flush({}, unauthorized);

      expect((await failure).status).toBe(401);
      await turn();
      http.expectOne('/api/admin/auth/me').flush({}, unauthorized);
    });

    it.each(['/api/admin/auth/me', '/api/admin/auth/login', '/api/admin/auth/logout'])('leaves a 401 of %s to its caller', async (path) => {
      const { router, http, session } = await signedInAt('/quotes/7');
      const failure = new Promise((resolve) => TestBed.inject(HttpClient).get(path).subscribe({ error: resolve }));
      http.expectOne(path).flush({}, unauthorized);
      await failure;
      await turn();

      expect(router.url).toBe('/quotes/7');
      expect(session.user()).toEqual(ME);
    });

    it('ignores other statuses and other APIs', async () => {
      const { router, http } = await signedInAt('/quotes/7');
      const first = new Promise((resolve) => TestBed.inject(HttpClient).get('/api/admin/quotes').subscribe({ error: resolve }));
      http.expectOne('/api/admin/quotes').flush({}, { status: 500, statusText: 'Error' });
      await first;
      const second = new Promise((resolve) => TestBed.inject(HttpClient).get('/api/lan/quotes').subscribe({ error: resolve }));
      http.expectOne('/api/lan/quotes').flush({}, unauthorized);
      await second;
      await turn();

      expect(router.url).toBe('/quotes/7');
    });

    it('does not send the admin round again on the sign-in page', async () => {
      const { router, http } = setup();
      const navigation = router.navigateByUrl('/login');
      await turn();
      http.expectOne('/api/admin/auth/me').flush({}, unauthorized);
      await navigation;
      const failure = new Promise((resolve) => TestBed.inject(HttpClient).get('/api/admin/quotes').subscribe({ error: resolve }));
      http.expectOne('/api/admin/quotes').flush({}, unauthorized);
      await failure;
      await turn();

      expect(router.url).toBe('/login');
    });
  });
});
