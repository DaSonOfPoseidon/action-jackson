import { withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { ApiClient, provideSite } from '@aj/shared';
import { firstValueFrom } from 'rxjs';
import { AdminSession } from '../session/admin-session';
import { adminUnauthorizedInterceptor } from '../session/unauthorized.interceptor';
import { AdminFrame, SIGN_OUT_FAILED_COPY, SIGN_OUT_OFFLINE_COPY } from './admin-frame';

const turn = () => new Promise((resolve) => setTimeout(resolve, 0));
const NO_CONTENT = { status: 204, statusText: 'No Content' };

async function setup(signedIn: boolean) {
  TestBed.configureTestingModule({
    providers: [provideSite('admin', withInterceptors([adminUnauthorizedInterceptor])), provideHttpClientTesting(), provideRouter([])],
  });
  const http = TestBed.inject(HttpTestingController);
  const navigateSpy = vi.spyOn(TestBed.inject(Router), 'navigateByUrl').mockResolvedValue(true);
  if (signedIn) {
    const check = TestBed.inject(AdminSession).check();
    http.expectOne('/api/admin/auth/me').flush({ email: 'admin@example.test', roles: ['superadmin'] });
    await check;
  }
  const fixture = TestBed.createComponent(AdminFrame);
  document.body.appendChild(fixture.nativeElement);
  await fixture.whenStable();
  const root = fixture.nativeElement as HTMLElement;
  const settle = async () => {
    await turn();
    await fixture.whenStable();
  };
  return { fixture, root, http, navigateSpy, settle };
}

describe('AdminFrame', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('has a skip link first, a header, a main landmark and a footer', async () => {
    const { root } = await setup(false);

    expect(root.firstElementChild?.tagName).toBe('AJ-SKIP-LINK');
    expect(root.querySelector('header')).not.toBeNull();
    expect(root.querySelector('main#main')).not.toBeNull();
    expect(root.querySelector('footer')).not.toBeNull();
  });

  it('shows the sections, with the current one marked, to a signed-in admin only', async () => {
    const out = await setup(false);
    expect(out.root.querySelector('nav')).toBeNull();
    TestBed.resetTestingModule();

    const { root } = await setup(true);
    const links = [...root.querySelectorAll('nav[aria-label="Sections"] a')];

    expect(links.map((a) => a.textContent!.trim())).toEqual(['Home', 'Consultations', 'Quotes', 'Invoices', 'Appointments', 'Refused requests', 'Availability', 'Catalog', 'Vehicle prices', 'Visits', 'Errors', 'Performance', 'Settings']);
    expect(links.map((a) => a.getAttribute('href'))).toEqual(['/', '/consultations', '/quotes', '/invoices', '/appointments', '/refused-requests', '/availability', '/catalog', '/vehicle-prices', '/visits', '/errors', '/performance', '/settings']);
  });

  it('shows no email and no Sign out button to someone who is signed out', async () => {
    const { root } = await setup(false);

    expect(root.querySelector('.sign-out')).toBeNull();
    expect(root.textContent).not.toContain('Signed in as');
  });

  it('shows the email and a Sign out button to a signed-in admin', async () => {
    const { root } = await setup(true);

    expect(root.querySelector('header')!.textContent).toContain('admin@example.test');
    expect(root.querySelector<HTMLButtonElement>('.sign-out')!.textContent!.trim()).toBe('Sign out');
  });

  it('signs out, then goes to the sign-in page', async () => {
    const { root, http, navigateSpy, settle } = await setup(true);
    root.querySelector<HTMLButtonElement>('.sign-out')!.click();
    await settle();
    http.expectOne({ method: 'GET', url: '/api/admin/auth/antiforgery' }).flush(null, NO_CONTENT);
    await turn();
    http.expectOne({ method: 'POST', url: '/api/admin/auth/logout' }).flush(null, NO_CONTENT);
    await settle();

    expect(navigateSpy).toHaveBeenCalledWith('/login');
    expect(root.querySelector('.sign-out')).toBeNull();
  });

  it('says it is still signed in when signing out could not reach the server', async () => {
    const { root, http, navigateSpy, settle } = await setup(true);
    root.querySelector<HTMLButtonElement>('.sign-out')!.click();
    await settle();
    http.expectOne('/api/admin/auth/antiforgery').flush({ title: 'Service Unavailable', status: 503 }, { status: 503, statusText: 'Unavailable' });
    await settle();

    expect(root.querySelector('[role="alert"]')!.textContent!.trim()).toBe(SIGN_OUT_OFFLINE_COPY);
    expect(navigateSpy).not.toHaveBeenCalled();
    expect(root.querySelector('.sign-out')).not.toBeNull();
  });

  it('says it is still signed in when signing out failed', async () => {
    const { root, http, settle } = await setup(true);
    root.querySelector<HTMLButtonElement>('.sign-out')!.click();
    await settle();
    http.expectOne('/api/admin/auth/antiforgery').flush(null, NO_CONTENT);
    await turn();
    http.expectOne('/api/admin/auth/logout').flush({ title: 'Error', status: 500 }, { status: 500, statusText: 'Error' });
    await settle();

    expect(root.querySelector('[role="alert"]')!.textContent!.trim()).toBe(SIGN_OUT_FAILED_COPY);
  });

  it('has its own offline notice, which says nothing about bookings, while the API cannot be reached', async () => {
    const { root, http, settle } = await setup(false);
    const call = firstValueFrom(TestBed.inject(ApiClient).get('auth/me')).catch(() => undefined);
    http.expectOne('/api/admin/auth/me').flush({ title: 'Service Unavailable', status: 503 }, { status: 503, statusText: 'Unavailable' });
    await call;
    await settle();

    const notice = root.querySelector('[role="status"] .notice')!.textContent!;
    expect(notice).toContain("can't reach its server");
    expect(notice).not.toMatch(/booking|browse/i);
  });
});
