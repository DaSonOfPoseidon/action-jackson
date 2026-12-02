import { withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, type Params, Router, convertToParamMap, provideRouter } from '@angular/router';
import { provideSite } from '@aj/shared';
import { BehaviorSubject } from 'rxjs';
import { adminUnauthorizedInterceptor } from '../session/unauthorized.interceptor';
import { SettingsApi } from './settings-api';
import { parseSettings } from './settings-models';
import { LABOR_EFFECTS_COPY, SettingsPage } from './settings-page';

const turn = () => new Promise((resolve) => setTimeout(resolve, 0));
const URL = (site: string) => `/api/admin/${site}/settings`;
const VERSION = '2026-11-20T12:00:00+00:00';
const problem = (status: number, extra: object = {}) => ({ type: 'about:blank', title: 'Problem', status, ...extra });
const view = (overrides: object = {}) => ({ site: 'lan', laborRate: 50, updatedAt: VERSION, ...overrides });

async function setup(initial: Params = {}) {
  const query$ = new BehaviorSubject(convertToParamMap(initial));
  TestBed.configureTestingModule({
    providers: [
      provideSite('admin', withInterceptors([adminUnauthorizedInterceptor])),
      provideHttpClientTesting(),
      provideRouter([]),
      { provide: ActivatedRoute, useValue: { snapshot: { queryParamMap: query$.value }, queryParamMap: query$ } },
    ],
  });
  const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockImplementation(async (_commands, extras) => {
    query$.next(convertToParamMap(extras?.queryParams ?? {}));
    return true;
  });
  const http = TestBed.inject(HttpTestingController);
  const fixture = TestBed.createComponent(SettingsPage);
  document.body.appendChild(fixture.nativeElement);
  await fixture.whenStable();
  const root = fixture.nativeElement as HTMLElement;
  const settle = async () => {
    await turn();
    await fixture.whenStable();
  };
  const open = async (body: object = view(), site = 'lan') => {
    http.expectOne(URL(site)).flush(body);
    await settle();
  };
  const $ = <T extends HTMLElement>(selector: string) => root.querySelector<T>(selector)!;
  const type = async (value: string) => {
    const field = $<HTMLInputElement>('#labor-rate');
    field.value = value;
    field.dispatchEvent(new Event('input', { bubbles: true }));
    await settle();
  };
  const submit = async () => {
    $<HTMLButtonElement>('form button[type="submit"]').click();
    await settle();
  };
  return { fixture, root, http, navigate, query$, settle, open, $, type, submit };
}

describe('parseSettings', () => {
  it('reads an answer with a rate or with none', () => {
    expect(parseSettings(view())).toEqual({ site: 'lan', laborRate: 50, updatedAt: VERSION });
    expect(parseSettings(view({ laborRate: null }))).toEqual({ site: 'lan', laborRate: null, updatedAt: VERSION });
  });

  it.each([null, [], 'x', view({ site: 'main' }), view({ laborRate: '50' }), view({ updatedAt: undefined })])('refuses %j', (body) => {
    expect(parseSettings(body)).toBeNull();
  });
});

describe('SettingsApi', () => {
  afterEach(() => TestBed.inject(HttpTestingController, null)?.verify());

  it('is not found without a call for a site that is not lan or car', async () => {
    TestBed.configureTestingModule({ providers: [provideSite('admin'), provideHttpClientTesting(), provideRouter([])] });

    expect(await TestBed.inject(SettingsApi).get('main')).toEqual({ kind: 'not-found' });
  });

  it('puts the rate and the version', async () => {
    TestBed.configureTestingModule({ providers: [provideSite('admin'), provideHttpClientTesting(), provideRouter([])] });
    const result = TestBed.inject(SettingsApi).saveLaborRate('car', 52.5, VERSION);
    const request = TestBed.inject(HttpTestingController).expectOne(URL('car'));
    expect(request.request.method).toBe('PUT');
    expect(request.request.body).toEqual({ laborRate: 52.5, expectedUpdatedAt: VERSION });
    request.flush(view({ site: 'car', laborRate: 52.5 }));

    expect(await result).toMatchObject({ kind: 'ok', value: { site: 'car', laborRate: 52.5 } });
  });
});

describe('SettingsPage', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('loads the site named by the address (lan when it names none) and shows the rate from the API, formatted', async () => {
    const { root, http, settle } = await setup();
    expect(root.textContent).toContain('Loading the settings…');
    http.expectOne(URL('lan')).flush(view({ laborRate: 47.5 }));
    await settle();

    expect(root.querySelector('h1')!.textContent).toBe('Settings');
    expect(root.querySelector('.current-rate')!.textContent).toContain('$47.50 an hour');
    expect((root.querySelector('#labor-rate') as HTMLInputElement).value).toBe('47.5');
    expect(root.textContent).toContain(LABOR_EFFECTS_COPY);
  });

  it('asks for another site when the select changes, and keeps lan out of the address', async () => {
    const { http, navigate, settle, open, $ } = await setup();
    await open();

    const select = $<HTMLSelectElement>('#settings-site');
    select.value = 'car';
    select.dispatchEvent(new Event('change', { bubbles: true }));
    await settle();

    expect(navigate).toHaveBeenCalledWith([], expect.objectContaining({ queryParams: { site: 'car' } }));
    http.expectOne(URL('car')).flush(view({ site: 'car', laborRate: 60 }));
    await settle();
    expect(($('#labor-rate') as HTMLInputElement).value).toBe('60');
  });

  it('says a site with no usable rate has none', async () => {
    const { root, open } = await setup();
    await open(view({ laborRate: null }));

    expect(root.querySelector('.current-rate')!.textContent).toContain("No usable labor rate is set");
    expect((root.querySelector('#labor-rate') as HTMLInputElement).value).toBe('');
  });

  it('keeps Save off until the rate changes, then sends the number and the version it saw', async () => {
    const { root, http, open, type, submit, settle } = await setup();
    await open();
    const save = () => root.querySelector<HTMLButtonElement>('form button[type="submit"]')!;
    expect(save().disabled).toBe(true);

    await type('55.25');
    expect(save().disabled).toBe(false);
    await submit();
    const request = http.expectOne({ method: 'PUT', url: URL('lan') });
    expect(request.request.body).toEqual({ laborRate: 55.25, expectedUpdatedAt: VERSION });
    request.flush(view({ laborRate: 55.25, updatedAt: '2026-11-20T12:05:00+00:00' }));
    await settle();

    expect(root.querySelector('.current-rate')!.textContent).toContain('$55.25 an hour');
    expect(root.textContent).toContain('Saved: the labor rate is updated.');
    expect(save().disabled).toBe(true);
  });

  it.each(['abc', '1,5', '5.', ''])('says "%s" is not a rate without a call', async (text) => {
    const { root, open, type, submit } = await setup();
    await open();

    // A field of spaces is empty to the page, and the rate was not empty, so it is a change to save.
    await type(text === '' ? ' ' : text);
    await submit();

    expect(root.querySelector('#rate-error')).not.toBeNull();
    expect(root.querySelector('#labor-rate')!.getAttribute('aria-invalid')).toBe('true');
  });

  it('puts the API sentence under the field for a 400 and keeps what was typed', async () => {
    const { root, http, open, type, submit, settle } = await setup();
    await open();

    await type('10000');
    await submit();
    http.expectOne({ method: 'PUT', url: URL('lan') }).flush(
      problem(400, { errors: { laborRate: ['The labor rate must be over 0 and at most 9999.99, with at most 2 decimals.'] } }),
      { status: 400, statusText: 'Bad' },
    );
    await settle();

    expect(root.querySelector('#rate-error')!.textContent).toContain('at most 9999.99');
    expect((root.querySelector('#labor-rate') as HTMLInputElement).value).toBe('10000');
    expect(root.querySelector('.current-rate')!.textContent).toContain('$50.00 an hour');
  });

  it('offers to reload on a 409 and reloads the settings', async () => {
    const { root, http, open, type, submit, settle, $ } = await setup();
    await open();

    await type('61');
    await submit();
    http.expectOne({ method: 'PUT', url: URL('lan') }).flush(problem(409, { detail: 'These settings changed since you opened them; reload them.' }), { status: 409, statusText: 'Conflict' });
    await settle();
    expect(root.textContent).toContain('These settings changed since you opened them; reload them.');

    root.querySelector<HTMLButtonElement>('.status button')!.click();
    await settle();
    http.expectOne(URL('lan')).flush(view({ laborRate: 58, updatedAt: '2026-11-20T12:09:00+00:00' }));
    await settle();

    expect(($('#labor-rate') as HTMLInputElement).value).toBe('58');
  });

  it('says the server cannot be reached for a load that fails offline, and tries again', async () => {
    const { root, http, settle } = await setup();
    http.expectOne(URL('lan')).flush(problem(503), { status: 503, statusText: 'Unavailable' });
    await settle();
    expect(root.textContent).toContain("can't reach its server");

    root.querySelector<HTMLButtonElement>('aj-admin-status button')!.click();
    await settle();
    http.expectOne(URL('lan')).flush(view());
    await settle();

    expect(root.querySelector('.current-rate')!.textContent).toContain('$50.00');
  });

  it('keeps an edit typed while a save is out', async () => {
    const { root, http, open, type, submit, settle } = await setup();
    await open();

    await type('55');
    await submit();
    const request = http.expectOne({ method: 'PUT', url: URL('lan') });
    await type('56');
    request.flush(view({ laborRate: 55, updatedAt: '2026-11-20T12:05:00+00:00' }));
    await settle();

    expect((root.querySelector('#labor-rate') as HTMLInputElement).value).toBe('56');
    expect(root.querySelector<HTMLButtonElement>('form button[type="submit"]')!.disabled).toBe(false);
  });
});
