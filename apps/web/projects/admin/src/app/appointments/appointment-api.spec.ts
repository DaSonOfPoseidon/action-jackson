import { withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { provideSite } from '@aj/shared';
import { adminUnauthorizedInterceptor } from '../session/unauthorized.interceptor';
import { AppointmentApi, isAppointmentRoute } from './appointment-api';
import { ID, UPDATED, detail, item, problem } from './appointment-fixtures';

function setup() {
  TestBed.configureTestingModule({
    providers: [provideSite('admin', withInterceptors([adminUnauthorizedInterceptor])), provideHttpClientTesting(), provideRouter([])],
  });
  return { api: TestBed.inject(AppointmentApi), http: TestBed.inject(HttpTestingController) };
}

const LIST = (r: { url: string }) => r.url === '/api/admin/appointments';
const ONE = `/api/admin/lan/appointments/${ID}`;
const RANGE = { site: null, status: null, q: '', from: '2026-11-30', to: '2026-12-06' } as const;

describe('isAppointmentRoute', () => {
  it('accepts a business site and a hyphenated id only', () => {
    expect(isAppointmentRoute('lan', ID)).toBe(true);
    expect(isAppointmentRoute('car', ID)).toBe(true);
    for (const [site, id] of [
      ['main', ID],
      ['LAN', ID],
      ['lan', ID.toUpperCase()],
      ['lan', ID.replaceAll('-', '')],
      ['lan', `{${ID}}`],
      ['lan', '../x'],
      ['lan', ''],
      ['', ID],
    ]) {
      expect(isAppointmentRoute(site, id)).toBe(false);
    }
  });
});

describe('AppointmentApi', () => {
  afterEach(() => TestBed.inject(HttpTestingController, null)?.verify());

  describe('list', () => {
    it('asks for the two dates and nothing else when no filter is set', async () => {
      const { api, http } = setup();
      const result = api.list(RANGE);
      const request = http.expectOne(LIST);
      expect(request.request.method).toBe('GET');
      expect(request.request.params.keys().sort()).toEqual(['from', 'to']);
      expect(request.request.params.get('from')).toBe('2026-11-30');
      expect(request.request.params.get('to')).toBe('2026-12-06');
      request.flush({ items: [item()], truncated: false });

      expect(await result).toEqual({ kind: 'ok', value: { items: [item()], truncated: false } });
    });

    it('sends the site, the status and the trimmed search', async () => {
      const { api, http } = setup();
      const result = api.list({ ...RANGE, site: 'car', status: 'NeedsReview', q: ' a b ' });
      const request = http.expectOne(LIST);
      expect(request.request.params.get('site')).toBe('car');
      expect(request.request.params.get('status')).toBe('NeedsReview');
      expect(request.request.params.get('q')).toBe('a b');
      request.flush({ items: [], truncated: false });
      await result;
    });

    it('is a failure, not a list, for an answer it cannot read', async () => {
      const { api, http } = setup();
      const result = api.list(RANGE);
      http.expectOne(LIST).flush({ items: 'nope' });

      expect(await result).toMatchObject({ kind: 'failed' });
    });

    it('says offline for a 503 and says the 429 sentence', async () => {
      const { api, http } = setup();
      const offline = api.list(RANGE);
      http.expectOne(LIST).flush(problem(503), { status: 503, statusText: 'Unavailable' });
      expect(await offline).toEqual({ kind: 'offline' });

      const limited = api.list(RANGE);
      http.expectOne(LIST).flush(problem(429, { detail: 'Slow down.' }), { status: 429, statusText: 'Too Many Requests' });
      expect(await limited).toMatchObject({ kind: 'rate-limited', detail: 'Slow down.' });
    });
  });

  describe('get', () => {
    it('reads one appointment of a site', async () => {
      const { api, http } = setup();
      const result = api.get('lan', ID);
      http.expectOne(ONE).flush(detail());

      expect(await result).toEqual({ kind: 'ok', value: detail() });
    });

    it('is not found, with no call, for a site or an id that cannot name an appointment', async () => {
      const { api } = setup();

      expect(await api.get('main', ID)).toEqual({ kind: 'not-found' });
      expect(await api.get('lan', '../../auth/me')).toEqual({ kind: 'not-found' });
      expect(await api.get('lan', 'not-an-id')).toEqual({ kind: 'not-found' });
    });

    it('is not found for a 404', async () => {
      const { api, http } = setup();
      const result = api.get('lan', ID);
      http.expectOne(ONE).flush(problem(404), { status: 404, statusText: 'Not Found' });

      expect(await result).toEqual({ kind: 'not-found' });
    });
  });

  describe('starts', () => {
    it('asks for the open starts of a date of this appointment', async () => {
      const { api, http } = setup();
      const result = api.starts('lan', ID, '2026-12-01');
      const request = http.expectOne((r) => r.url === `${ONE}/availability`);
      expect(request.request.params.get('date')).toBe('2026-12-01');
      request.flush({ date: '2026-12-01', timeZone: 'America/Chicago', starts: ['09:00', '10:00'] });

      expect(await result).toEqual({ kind: 'ok', value: { date: '2026-12-01', starts: ['09:00', '10:00'] } });
    });

    it('is not found, with no call, for a date that is not a day', async () => {
      const { api } = setup();

      expect(await api.starts('lan', ID, '2026-02-30')).toEqual({ kind: 'not-found' });
      expect(await api.starts('lan', ID, '')).toEqual({ kind: 'not-found' });
      expect(await api.starts('main', ID, '2026-12-01')).toEqual({ kind: 'not-found' });
    });
  });

  describe('save', () => {
    const change = { expectedStatus: 'Scheduled', expectedUpdatedAt: UPDATED, status: 'Confirmed' } as const;

    it('patches the appointment with the version the admin saw and what changed', async () => {
      const { api, http } = setup();
      const result = api.save('lan', ID, change);
      const request = http.expectOne({ method: 'PATCH', url: ONE });
      expect(request.request.body).toEqual(change);
      request.flush(detail({ status: 'Confirmed' }));

      expect(await result).toMatchObject({ kind: 'ok', value: { status: 'Confirmed' } });
    });

    it('says the API\'s sentence for a 409', async () => {
      const { api, http } = setup();
      const result = api.save('lan', ID, change);
      http.expectOne({ method: 'PATCH', url: ONE }).flush(problem(409, { detail: "That time isn't available." }), { status: 409, statusText: 'Conflict' });

      expect(await result).toEqual({ kind: 'conflict', detail: "That time isn't available." });
    });

    it('sorts a 400 onto the status, notes, date and time fields, and the rest into one generic message', async () => {
      const { api, http } = setup();
      const result = api.save('lan', ID, change);
      http
        .expectOne({ method: 'PATCH', url: ONE })
        .flush(
          problem(400, { errors: { time: ['We have no appointments at that time.'], date: ['Choose a date and time that are still ahead.'], extra: ['x'] } }),
          { status: 400, statusText: 'Bad Request' },
        );

      expect(await result).toEqual({
        kind: 'invalid',
        byField: { time: ['We have no appointments at that time.'], date: ['Choose a date and time that are still ahead.'] },
        other: ['The change could not be read. Reload the request and try again.'],
      });
    });

    it('is not found, with no call, for an id that cannot name an appointment', async () => {
      const { api } = setup();

      expect(await api.save('lan', 'nope', change)).toEqual({ kind: 'not-found' });
    });
  });
});
