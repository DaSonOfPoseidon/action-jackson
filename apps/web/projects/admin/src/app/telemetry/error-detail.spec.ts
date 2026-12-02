import { withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { provideSite } from '@aj/shared';
import { BehaviorSubject } from 'rxjs';
import { adminUnauthorizedInterceptor } from '../session/unauthorized.interceptor';
import { ErrorDetailPage } from './error-detail';
import { ErrorListMemory } from './telemetry-filters';
import { errorDetail, problem } from './telemetry-fixtures';

const turn = () => new Promise((resolve) => setTimeout(resolve, 0));
const URL = (source: string, id: string) => `/api/admin/telemetry/errors/${source}/${id}`;

async function setup(source = 'browser', id = '12') {
  const params$ = new BehaviorSubject(convertToParamMap({ source, id }));
  TestBed.configureTestingModule({
    providers: [
      provideSite('admin', withInterceptors([adminUnauthorizedInterceptor])),
      provideHttpClientTesting(),
      provideRouter([]),
      { provide: ActivatedRoute, useValue: { snapshot: { paramMap: params$.value }, paramMap: params$ } },
    ],
  });
  const http = TestBed.inject(HttpTestingController);
  const fixture = TestBed.createComponent(ErrorDetailPage);
  document.body.appendChild(fixture.nativeElement);
  await fixture.whenStable();
  const root = fixture.nativeElement as HTMLElement;
  const settle = async () => {
    await turn();
    await fixture.whenStable();
  };
  const open = async (body: object = errorDetail()) => {
    http.expectOne(URL(source, id)).flush(body);
    await settle();
  };
  return { fixture, root, http, params$, settle, open };
}

describe('ErrorDetailPage', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('says it is loading, then shows what was reported with the counts and the Chicago times', async () => {
    const { http, root, open } = await setup();
    expect(root.textContent).toContain('Loading the error…');
    await open();

    expect(root.querySelector('h1')!.textContent).toBe('TypeError');
    expect(root.querySelector('.identity')!.textContent).toContain('Seen 1,234 times');
    expect(root.querySelector('.identity')!.textContent).toContain('Browser');
    expect(root.querySelector('.identity')!.textContent).toContain('Networking');
    const facts = root.querySelector('.facts')!.textContent!;
    expect(facts).toContain('Cannot read properties of undefined');
    expect(facts).toContain('/quote');
    expect(facts).toContain('Nov 20, 2026');
    expect(facts).toContain('Nov 30, 2026');
    expect(facts).toContain('Mozilla/5.0 test');
    expect(facts).toContain('ab12cd34');
  });

  it('shows the stack in a block that keeps its lines, as text', async () => {
    const { root, open } = await setup();
    await open(errorDetail({ stack: 'Error: <script>alert(1)</script>\n    at f (a.js:1:1)', message: '<b>bold?</b>' }));

    const stack = root.querySelector('pre.stack')!;
    expect(stack.textContent).toBe('Error: <script>alert(1)</script>\n    at f (a.js:1:1)');
    expect(root.querySelector('pre script, .message b')).toBeNull();
    expect(root.querySelector('.message')!.textContent).toBe('<b>bold?</b>');
  });

  it('says so when no stack was reported, and when there is no user agent or site', async () => {
    const { root, open } = await setup('api', '3');
    await open(errorDetail({ source: 'Api', id: 3, stack: '', userAgent: null, site: null, count: 1 }));

    expect(root.querySelector('pre')).toBeNull();
    expect(root.textContent).toContain('No stack was reported.');
    expect(root.textContent).toContain('Not recorded');
    expect(root.querySelector('.identity')!.textContent).toContain('Seen 1 time');
    expect(root.querySelector('.identity')!.textContent).not.toContain('Networking');
    expect(root.textContent).toContain('Request path');
  });

  it('links back to the list with the filters it had', async () => {
    const { root, open, fixture } = await setup();
    TestBed.inject(ErrorListMemory).params.set({ source: 'Api', q: 'boom' });
    await open();
    await fixture.whenStable();

    expect(root.querySelector('.back a')!.getAttribute('href')).toBe('/errors?source=Api&q=boom');
  });

  it.each([
    ['API', '1'],
    ['edge', '1'],
    ['api', '0'],
    ['api', 'abc'],
    ['api', '01'],
  ])('is "not found" with no call for %s/%s, which cannot name an error', async (source, id) => {
    const { root, settle } = await setup(source, id);
    await settle();

    expect(root.querySelector('h1')!.textContent).toBe('Error not found');
  });

  it('is "not found" for the API\'s 404', async () => {
    const { http, root, settle } = await setup('api', '99');
    http.expectOne(URL('api', '99')).flush(problem(404), { status: 404, statusText: 'Not Found' });
    await settle();

    expect(root.querySelector('h1')!.textContent).toBe('Error not found');
  });

  it('says it cannot reach the server, and Try again asks again', async () => {
    const { http, root, settle } = await setup();
    http.expectOne(URL('browser', '12')).flush(problem(503), { status: 503, statusText: 'Unavailable' });
    await settle();

    expect(root.querySelector('[role="alert"]')!.textContent).toContain("can't reach its server");
    root.querySelector<HTMLButtonElement>('[role="alert"] button')!.click();
    await settle();
    http.expectOne(URL('browser', '12')).flush(errorDetail());
    await settle();

    expect(root.querySelector('h1')!.textContent).toBe('TypeError');
  });

  it('drops the answer for an error the admin has since left', async () => {
    const { http, root, params$, settle } = await setup('browser', '12');
    const first = http.expectOne(URL('browser', '12'));
    params$.next(convertToParamMap({ source: 'api', id: '3' }));
    await settle();
    const second = http.expectOne(URL('api', '3'));

    first.flush(errorDetail({ type: 'Stale' }));
    await settle();
    expect(root.querySelector('h1')).toBeNull();
    second.flush(errorDetail({ source: 'Api', id: 3, type: 'Fresh' }));
    await settle();

    expect(root.querySelector('h1')!.textContent).toBe('Fresh');
  });
});
