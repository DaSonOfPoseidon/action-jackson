import { withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, type Params, Router, convertToParamMap, provideRouter } from '@angular/router';
import { provideSite } from '@aj/shared';
import { BehaviorSubject } from 'rxjs';
import { adminUnauthorizedInterceptor } from '../session/unauthorized.interceptor';
import { SettingsApi } from './settings-api';
import { parseSettings } from './settings-models';
import { INSTALL_EFFECTS_COPY, LABOR_EFFECTS_COPY, SettingsPage } from './settings-page';

const turn = () => new Promise((resolve) => setTimeout(resolve, 0));
const URL = (site: string) => `/api/admin/${site}/settings`;
const VERSION = '2026-11-20T12:00:00+00:00';
const problem = (status: number, extra: object = {}) => ({ type: 'about:blank', title: 'Problem', status, ...extra });
const view = (overrides: object = {}) => ({ site: 'lan', laborRate: 50, updatedAt: VERSION, ...overrides });
const TIMES = { 'car-audio': 120, 'remote-start': 120, security: 120, lighting: 120 };
const carView = (overrides: object = {}) => view({ site: 'car', installMinutes: TIMES, ...overrides });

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
    expect(parseSettings(view())).toEqual({ site: 'lan', laborRate: 50, updatedAt: VERSION, installMinutes: null });
    expect(parseSettings(view({ laborRate: null }))).toEqual({ site: 'lan', laborRate: null, updatedAt: VERSION, installMinutes: null });
  });

  it('reads the car times by service', () => {
    expect(parseSettings(carView())).toEqual({ site: 'car', laborRate: 50, updatedAt: VERSION, installMinutes: TIMES });
  });

  it.each([null, [], 'x', view({ site: 'main' }), view({ laborRate: '50' }), view({ updatedAt: undefined }), carView({ installMinutes: [] }), carView({ installMinutes: { security: '90' } }), carView({ installMinutes: { security: 90.5 } })])('refuses %j', (body) => {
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
    const result = TestBed.inject(SettingsApi).save('car', { laborRate: 52.5 }, VERSION);
    const request = TestBed.inject(HttpTestingController).expectOne(URL('car'));
    expect(request.request.method).toBe('PUT');
    expect(request.request.body).toEqual({ laborRate: 52.5, expectedUpdatedAt: VERSION });
    request.flush(view({ site: 'car', laborRate: 52.5 }));

    expect(await result).toMatchObject({ kind: 'ok', value: { site: 'car', laborRate: 52.5 } });
  });

  it('puts the times that changed with the rate', async () => {
    TestBed.configureTestingModule({ providers: [provideSite('admin'), provideHttpClientTesting(), provideRouter([])] });
    const result = TestBed.inject(SettingsApi).save('car', { laborRate: 50, installMinutes: { security: 90 } }, VERSION);
    const request = TestBed.inject(HttpTestingController).expectOne(URL('car'));
    expect(request.request.body).toEqual({ laborRate: 50, installMinutes: { security: 90 }, expectedUpdatedAt: VERSION });
    request.flush(carView({ installMinutes: { ...TIMES, security: 90 } }));

    expect(await result).toMatchObject({ kind: 'ok', value: { installMinutes: { security: 90 } } });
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

  describe('the car site', () => {
    const car = { site: 'car' };
    const typeTime = async (settle: () => Promise<void>, root: HTMLElement, service: string, value: string) => {
      const field = root.querySelector<HTMLInputElement>(`#install-${service}`)!;
      field.value = value;
      field.dispatchEvent(new Event('input', { bubbles: true }));
      await settle();
    };

    it('has no install time fields for lan', async () => {
      const { root, open } = await setup();
      await open();

      expect(root.querySelector('.times')).toBeNull();
      expect(root.querySelector('form button[type="submit"]')!.textContent).toContain('Save labor rate');
    });

    it('shows a field for each contract service with the API times and says what they do', async () => {
      const { root, open } = await setup(car);
      await open(carView({ installMinutes: { ...TIMES, security: 45 } }), 'car');

      const labels = [...root.querySelectorAll('.times label')].map((label) => label.textContent!.trim());
      expect(labels).toEqual([
        'Install time: Car audio (minutes)',
        'Install time: Remote start (minutes)',
        'Install time: Security and dash cams (minutes)',
        'Install time: Lighting and accessories (minutes)',
      ]);
      expect((root.querySelector('#install-security') as HTMLInputElement).value).toBe('45');
      expect((root.querySelector('#install-car-audio') as HTMLInputElement).value).toBe('120');
      expect(root.querySelector('.times')!.textContent).toContain(INSTALL_EFFECTS_COPY);
      expect(root.querySelector('.times')!.textContent).toContain('Whole minutes from 0 to 480, in steps of 15.');
      expect(INSTALL_EFFECTS_COPY).toContain('rounded up to the whole hour');
      expect(INSTALL_EFFECTS_COPY).toContain('1 to 8 hours');
      expect(INSTALL_EFFECTS_COPY).toContain('keeps its length');
      expect(root.querySelector('form button[type="submit"]')!.textContent).toContain('Save settings');
    });

    it('sends only the times that changed, with the rate and the version, and shows what the API saved', async () => {
      const { root, http, open, settle, submit } = await setup(car);
      await open(carView(), 'car');
      const save = () => root.querySelector<HTMLButtonElement>('form button[type="submit"]')!;
      expect(save().disabled).toBe(true);

      await typeTime(settle, root, 'security', '90');
      expect(save().disabled).toBe(false);
      await submit();
      const request = http.expectOne({ method: 'PUT', url: URL('car') });
      expect(request.request.body).toEqual({ laborRate: 50, installMinutes: { security: 90 }, expectedUpdatedAt: VERSION });
      request.flush(carView({ installMinutes: { ...TIMES, security: 90 }, updatedAt: '2026-11-20T12:05:00+00:00' }));
      await settle();

      expect((root.querySelector('#install-security') as HTMLInputElement).value).toBe('90');
      expect(root.textContent).toContain('Saved: the settings are updated.');
      expect(save().disabled).toBe(true);
    });

    it('saves a changed rate alone without sending any time', async () => {
      const { root, http, open, settle, type, submit } = await setup(car);
      await open(carView(), 'car');

      await type('55');
      await submit();
      const request = http.expectOne({ method: 'PUT', url: URL('car') });
      expect(request.request.body).toEqual({ laborRate: 55, expectedUpdatedAt: VERSION });
      request.flush(carView({ laborRate: 55 }));
      await settle();

      expect(root.textContent).toContain('Saved: the settings are updated.');
    });

    it.each(['', ' ', '9x', '1.5', '-15', '1e2'])('says "%s" is not a whole number of minutes without a call', async (text) => {
      const { root, open, settle, submit } = await setup(car);
      await open(carView(), 'car');

      await typeTime(settle, root, 'lighting', text);
      // A field of spaces is empty to the page, and the time was not empty, so it is a change to save.
      await submit();

      expect(root.querySelector('#time-error-lighting')).not.toBeNull();
      expect(root.querySelector('#install-lighting')!.getAttribute('aria-invalid')).toBe('true');
      expect(root.querySelector('#install-security')!.getAttribute('aria-invalid')).toBeNull();
    });

    it('puts the API sentence under the field of the time it is about and keeps what was typed', async () => {
      const { root, http, open, settle, submit } = await setup(car);
      await open(carView(), 'car');

      await typeTime(settle, root, 'remote-start', '100');
      await submit();
      http.expectOne({ method: 'PUT', url: URL('car') }).flush(
        problem(400, { errors: { 'installMinutes.remote-start': ['The time must be a whole number of minutes from 0 to 480, in steps of 15.'] } }),
        { status: 400, statusText: 'Bad' },
      );
      await settle();

      expect(root.querySelector('#time-error-remote-start')!.textContent).toContain('in steps of 15');
      expect((root.querySelector('#install-remote-start') as HTMLInputElement).value).toBe('100');
      expect(root.querySelector('#install-car-audio')!.getAttribute('aria-invalid')).toBeNull();

      await typeTime(settle, root, 'remote-start', '105');
      expect(root.querySelector('#time-error-remote-start')).toBeNull();
    });

    it('offers to reload on a 409 and keeps the other fields', async () => {
      const { root, http, open, settle, submit } = await setup(car);
      await open(carView(), 'car');

      await typeTime(settle, root, 'security', '60');
      await submit();
      http.expectOne({ method: 'PUT', url: URL('car') }).flush(problem(409, { detail: 'These settings changed since you opened them; reload them.' }), { status: 409, statusText: 'Conflict' });
      await settle();
      expect(root.textContent).toContain('These settings changed since you opened them; reload them.');

      root.querySelector<HTMLButtonElement>('.status button')!.click();
      await settle();
      http.expectOne(URL('car')).flush(carView({ installMinutes: { ...TIMES, security: 30 }, updatedAt: '2026-11-20T12:09:00+00:00' }));
      await settle();

      expect((root.querySelector('#install-security') as HTMLInputElement).value).toBe('30');
    });

    it('keeps a time typed while a save is out', async () => {
      const { root, http, open, settle, submit } = await setup(car);
      await open(carView(), 'car');

      await typeTime(settle, root, 'security', '60');
      await submit();
      const request = http.expectOne({ method: 'PUT', url: URL('car') });
      await typeTime(settle, root, 'lighting', '30');
      request.flush(carView({ installMinutes: { ...TIMES, security: 60 }, updatedAt: '2026-11-20T12:05:00+00:00' }));
      await settle();

      expect((root.querySelector('#install-security') as HTMLInputElement).value).toBe('60');
      expect((root.querySelector('#install-lighting') as HTMLInputElement).value).toBe('30');
      expect(root.querySelector<HTMLButtonElement>('form button[type="submit"]')!.disabled).toBe(false);
    });
  });
});
