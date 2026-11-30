import { withInterceptors } from '@angular/common/http';
import { HttpTestingController, type TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { type ComponentFixture, TestBed } from '@angular/core/testing';
import { ActivatedRoute, Router, convertToParamMap, provideRouter } from '@angular/router';
import { provideSite } from '@aj/shared';
import { adminUnauthorizedInterceptor } from '../session/unauthorized.interceptor';
import { Login } from './login';

// The page in a browser-like document (jsdom), with the API answered by the test. `next` is the page's query parameter.
async function setup(next: string | null = null) {
  TestBed.configureTestingModule({
    providers: [
      provideSite('admin', withInterceptors([adminUnauthorizedInterceptor])),
      provideHttpClientTesting(),
      provideRouter([]),
      { provide: ActivatedRoute, useValue: { snapshot: { queryParamMap: convertToParamMap(next === null ? {} : { next }) } } },
    ],
  });
  const navigateSpy = vi.spyOn(TestBed.inject(Router), 'navigateByUrl').mockResolvedValue(true);
  const fixture = TestBed.createComponent(Login);
  document.body.appendChild(fixture.nativeElement);
  await fixture.whenStable();
  return { fixture, http: TestBed.inject(HttpTestingController), navigateSpy };
}

const turn = () => new Promise((resolve) => setTimeout(resolve, 0));

class Page {
  constructor(private readonly fixture: ComponentFixture<Login>) {}

  get root(): HTMLElement {
    return this.fixture.nativeElement as HTMLElement;
  }

  $<T extends HTMLElement = HTMLElement>(selector: string): T {
    const found = this.root.querySelector<T>(selector);
    if (!found) {
      throw new Error(`no element matches ${selector}`);
    }
    return found;
  }

  async settle(): Promise<void> {
    await turn();
    await this.fixture.whenStable();
  }

  async type(id: string, value: string): Promise<void> {
    const input = this.$<HTMLInputElement>('#' + id);
    input.value = value;
    input.dispatchEvent(new Event('input', { bubbles: true }));
    await this.settle();
  }

  async submit(): Promise<void> {
    this.$<HTMLButtonElement>('button[type="submit"]').click();
    await this.settle();
  }

  text(selector: string): string {
    return this.$(selector).textContent!.replace(/\s+/g, ' ').trim();
  }

  get alert(): string {
    return this.text('[role="alert"]');
  }
}

const NO_CONTENT = { status: 204, statusText: 'No Content' };

// Answers the antiforgery call and returns the login request.
async function loginRequest(http: HttpTestingController): Promise<TestRequest> {
  http.expectOne({ method: 'GET', url: '/api/admin/auth/antiforgery' }).flush(null, NO_CONTENT);
  await turn();
  return http.expectOne({ method: 'POST', url: '/api/admin/auth/login' });
}

describe('Login', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('has a labelled email and password field with the autocomplete tokens, and one h1', async () => {
    const { fixture } = await setup();
    const page = new Page(fixture);

    expect(page.$('h1').textContent).toBe('Sign in');
    expect(page.$('label[for="login-email"]').textContent).toBe('Email');
    expect(page.$('#login-email').getAttribute('autocomplete')).toBe('username');
    expect(page.$('#login-password').getAttribute('autocomplete')).toBe('current-password');
    expect(page.$('#login-password').getAttribute('type')).toBe('password');
    expect(page.$('form').getAttribute('action')).toBeNull();
  });

  it('sends nothing, and says what is missing, when a field is empty', async () => {
    const { fixture, http } = await setup();
    const page = new Page(fixture);
    await page.submit();

    http.expectNone('/api/admin/auth/antiforgery');
    expect(page.text('#login-email-error')).toBe('Error: Enter your email address.');
    expect(page.text('#login-password-error')).toBe('Error: Enter your password.');
    expect(page.$('#login-email').getAttribute('aria-invalid')).toBe('true');
    expect(page.$('#login-email').getAttribute('aria-describedby')).toBe('login-email-error');
  });

  it('asks for a token, then posts the trimmed email and the password, and goes to the home page', async () => {
    const { fixture, http, navigateSpy } = await setup();
    const page = new Page(fixture);
    await page.type('login-email', '  admin@example.test ');
    await page.type('login-password', 'correct horse battery');
    await page.submit();
    expect(page.$<HTMLButtonElement>('button[type="submit"]').disabled).toBe(true);

    const login = await loginRequest(http);
    expect(login.request.body).toEqual({ email: 'admin@example.test', password: 'correct horse battery' });
    login.flush(null, NO_CONTENT);
    await turn();
    http.expectOne('/api/admin/auth/me').flush({ email: 'admin@example.test', roles: ['superadmin'] });
    await page.settle();

    expect(navigateSpy).toHaveBeenCalledWith('/');
    expect(page.$<HTMLInputElement>('#login-password').value).toBe('');
  });

  it('sends one request however many times the form is submitted while it is out', async () => {
    const { fixture, http } = await setup();
    const page = new Page(fixture);
    await page.type('login-email', 'admin@example.test');
    await page.type('login-password', 'secret');
    page.$('form').dispatchEvent(new Event('submit', { cancelable: true }));
    page.$('form').dispatchEvent(new Event('submit', { cancelable: true }));
    await page.settle();

    http.expectOne('/api/admin/auth/antiforgery').flush(null, NO_CONTENT);
    await turn();
    http.expectOne('/api/admin/auth/login').flush({ title: 'Unauthorized', status: 401 }, { status: 401, statusText: 'Unauthorized' });
    await page.settle();
  });

  it('says the API\'s sentence on a wrong password, clears the password, keeps the email and focuses the password', async () => {
    const { fixture, http, navigateSpy } = await setup();
    const page = new Page(fixture);
    await page.type('login-email', 'admin@example.test');
    await page.type('login-password', 'wrong');
    await page.submit();
    (await loginRequest(http)).flush(
      { title: 'Unauthorized', status: 401, detail: 'Email or password is incorrect.' },
      { status: 401, statusText: 'Unauthorized' },
    );
    await page.settle();
    await page.settle();

    expect(page.alert).toBe('Email or password is incorrect.');
    expect(page.$<HTMLInputElement>('#login-password').value).toBe('');
    expect(page.$<HTMLInputElement>('#login-email').value).toBe('admin@example.test');
    expect(document.activeElement).toBe(page.$('#login-password'));
    expect(navigateSpy).not.toHaveBeenCalled();
    expect(page.$<HTMLButtonElement>('button[type="submit"]').disabled).toBe(false);
  });

  it('says the 429 sentence', async () => {
    const { fixture, http } = await setup();
    const page = new Page(fixture);
    await page.type('login-email', 'admin@example.test');
    await page.type('login-password', 'wrong');
    await page.submit();
    (await loginRequest(http)).flush(
      { title: 'Too Many Requests', status: 429, detail: 'Too many failed sign-in attempts from this IP, please try again in 15 minutes.' },
      { status: 429, statusText: 'Too Many Requests', headers: { 'Retry-After': '900' } },
    );
    await page.settle();

    expect(page.alert).toBe('Too many failed sign-in attempts from this IP, please try again in 15 minutes.');
    expect(page.$<HTMLInputElement>('#login-password').value).toBe('wrong');
  });

  it('shows the API\'s field errors on the fields and drops one when the field is edited', async () => {
    const { fixture, http } = await setup();
    const page = new Page(fixture);
    await page.type('login-email', 'not an address');
    await page.type('login-password', 'secret');
    await page.submit();
    (await loginRequest(http)).flush(
      { title: 'One or more validation errors occurred.', status: 400, errors: { email: ['Enter a valid email address.'] } },
      { status: 400, statusText: 'Bad Request' },
    );
    await page.settle();
    await page.settle();

    expect(page.text('#login-email-error')).toBe('Error: Enter a valid email address.');
    expect(document.activeElement).toBe(page.$('#login-email'));

    await page.type('login-email', 'admin@example.test');
    expect(page.root.querySelector('#login-email-error')).toBeNull();
  });

  it('shows the API\'s sentence when the antiforgery check fails', async () => {
    const { fixture, http } = await setup();
    const page = new Page(fixture);
    await page.type('login-email', 'admin@example.test');
    await page.type('login-password', 'secret');
    await page.submit();
    (await loginRequest(http)).flush(
      { title: 'Bad Request', status: 400, detail: "The request's antiforgery token is missing or invalid. Reload the page and try again." },
      { status: 400, statusText: 'Bad Request' },
    );
    await page.settle();

    expect(page.alert).toBe("The request's antiforgery token is missing or invalid. Reload the page and try again.");
  });

  it('says it is offline, and keeps both fields, when the edge answers 503', async () => {
    const { fixture, http } = await setup();
    const page = new Page(fixture);
    await page.type('login-email', 'admin@example.test');
    await page.type('login-password', 'secret');
    await page.submit();
    http
      .expectOne('/api/admin/auth/antiforgery')
      .flush({ title: 'Service Unavailable', status: 503 }, { status: 503, statusText: 'Service Unavailable', headers: { 'Retry-After': '30' } });
    await page.settle();

    http.expectNone('/api/admin/auth/login');
    expect(page.alert).toContain("can't reach its server");
    expect(page.$<HTMLInputElement>('#login-password').value).toBe('secret');
  });

  it('follows a safe next, and only a safe one', async () => {
    for (const [next, expected] of [
      ['/quotes/7?tab=a', '/quotes/7?tab=a'],
      ['//evil.example', '/'],
      ['/\\evil.example', '/'],
      ['https://evil.example/x', '/'],
      ['/login', '/'],
      [null, '/'],
    ] as const) {
      TestBed.resetTestingModule();
      const { fixture, http, navigateSpy } = await setup(next);
      const page = new Page(fixture);
      await page.type('login-email', 'admin@example.test');
      await page.type('login-password', 'secret');
      await page.submit();
      (await loginRequest(http)).flush(null, NO_CONTENT);
      await turn();
      http.expectOne('/api/admin/auth/me').flush({ email: 'admin@example.test', roles: ['admin'] });
      await page.settle();

      expect(navigateSpy, String(next)).toHaveBeenCalledWith(expected);
    }
  });
});
