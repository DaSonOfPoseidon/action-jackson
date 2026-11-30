import { withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { provideSite } from '@aj/shared';
import { AdminSession } from '../session/admin-session';
import { adminUnauthorizedInterceptor } from '../session/unauthorized.interceptor';
import { Home } from './home';

const turn = () => new Promise((resolve) => setTimeout(resolve, 0));

async function setup() {
  TestBed.configureTestingModule({
    providers: [provideSite('admin', withInterceptors([adminUnauthorizedInterceptor])), provideHttpClientTesting(), provideRouter([])],
  });
  const http = TestBed.inject(HttpTestingController);
  const navigateSpy = vi.spyOn(TestBed.inject(Router), 'navigateByUrl').mockResolvedValue(true);
  const session = TestBed.inject(AdminSession);
  const fixture = TestBed.createComponent(Home);
  document.body.appendChild(fixture.nativeElement);
  await fixture.whenStable();
  const root = fixture.nativeElement as HTMLElement;
  const settle = async () => {
    await turn();
    await fixture.whenStable();
  };
  return { root, http, navigateSpy, session, settle };
}

describe('Home', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('says who is signed in and that the sections come later', async () => {
    const { root, http, session, settle } = await setup();
    const check = session.check();
    http.expectOne('/api/admin/auth/me').flush({ email: 'admin@example.test', roles: ['superadmin'] });
    await check;
    await settle();

    expect(root.querySelector('h1')!.textContent).toBe('Admin');
    expect(root.textContent).toContain('Signed in as admin@example.test.');
    expect(root.textContent).toContain('The admin sections arrive in later units.');
    expect(root.querySelector('.retry')).toBeNull();
  });

  it('says it cannot tell, and offers another try, when the API did not answer', async () => {
    const { root, http, session, settle } = await setup();
    const check = session.check();
    http.expectOne('/api/admin/auth/me').flush({ title: 'Service Unavailable', status: 503 }, { status: 503, statusText: 'Unavailable' });
    await check;
    await settle();

    expect(root.textContent).toContain('Your session could not be checked right now');
    expect(root.textContent).not.toContain('Signed in as');

    root.querySelector<HTMLButtonElement>('.retry')!.click();
    await settle();
    http.expectOne('/api/admin/auth/me').flush({ email: 'admin@example.test', roles: ['admin'] });
    await settle();

    expect(root.textContent).toContain('Signed in as admin@example.test.');
    expect(root.querySelector('.retry')).toBeNull();
  });

  it('goes to the sign-in page when the other try finds the session ended', async () => {
    const { root, http, navigateSpy, session, settle } = await setup();
    const check = session.check();
    http.expectOne('/api/admin/auth/me').flush({ title: 'Service Unavailable', status: 503 }, { status: 503, statusText: 'Unavailable' });
    await check;
    await settle();

    root.querySelector<HTMLButtonElement>('.retry')!.click();
    await settle();
    http.expectOne('/api/admin/auth/me').flush({ title: 'Unauthorized', status: 401 }, { status: 401, statusText: 'Unauthorized' });
    await settle();

    expect(navigateSpy).toHaveBeenCalledWith('/login?next=%2F');
  });
});
