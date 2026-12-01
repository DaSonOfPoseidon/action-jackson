import { withInterceptors } from '@angular/common/http';
import { HttpTestingController, type TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, type Params, Router, convertToParamMap, provideRouter } from '@angular/router';
import { provideSite } from '@aj/shared';
import { BehaviorSubject } from 'rxjs';
import { adminUnauthorizedInterceptor } from '../session/unauthorized.interceptor';
import { type OpeningRule } from './availability-models';
import { AvailabilityPage } from './availability-page';

const turn = () => new Promise((resolve) => setTimeout(resolve, 0));
const URL = (site: string, rest = '') => `/api/admin/${site}/availability${rest}`;
const problem = (status: number, extra: object = {}) => ({ type: 'about:blank', title: 'Problem', status, ...extra });

const EVERY_DAY: OpeningRule[] = [0, 1, 2, 3, 4, 5, 6].map((dayOfWeek) => ({ dayOfWeek, opens: '08:00', closes: '18:00', slotMinutes: 60 }));

function view(overrides: object = {}) {
  return { site: 'lan', timeZone: 'America/Chicago', rules: EVERY_DAY, blackouts: [], version: 'v1', ...overrides };
}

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
  const fixture = TestBed.createComponent(AvailabilityPage);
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
  const type = async (selector: string, value: string) => {
    const field = $<HTMLInputElement>(selector);
    field.value = value;
    field.dispatchEvent(new Event('input', { bubbles: true }));
    await settle();
  };
  const check = async (selector: string, checked: boolean) => {
    const box = $<HTMLInputElement>(selector);
    box.checked = checked;
    box.dispatchEvent(new Event('change', { bubbles: true }));
    await settle();
  };
  const saveRules = async (): Promise<TestRequest> => {
    $<HTMLButtonElement>('form button[type="submit"]').click();
    await settle();
    return http.expectOne({ method: 'PUT', url: URL('lan', '/rules') });
  };
  const saveButton = () => root.querySelector<HTMLButtonElement>('form button[type="submit"]')!;
  return { fixture, root, http, navigate, query$, settle, open, $, type, check, saveRules, saveButton };
}

describe('AvailabilityPage', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  describe('the rules', () => {
    it('loads the site named by the address (lan when it names none) and has a row for each day, Monday first', async () => {
      const { root, http, settle } = await setup();
      expect(root.textContent).toContain('Loading the opening hours…');
      http.expectOne(URL('lan')).flush(view({ rules: [{ dayOfWeek: 1, opens: '09:00', closes: '17:00', slotMinutes: 30 }] }));
      await settle();

      const days = [...root.querySelectorAll('fieldset.day legend')].map((l) => l.textContent);
      expect(days).toEqual(['Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday', 'Sunday']);
      expect(root.querySelector<HTMLInputElement>('#open-1')!.checked).toBe(true);
      expect(root.querySelector<HTMLInputElement>('#opens-1')!.value).toBe('09:00');
      expect(root.querySelector<HTMLInputElement>('#closes-1')!.value).toBe('17:00');
      expect(root.querySelector<HTMLInputElement>('#step-1')!.value).toBe('30');
      expect(root.querySelector<HTMLInputElement>('#open-2')!.checked).toBe(false);
      expect(root.querySelector<HTMLInputElement>('#opens-2')!.disabled).toBe(true);
    });

    it('puts every checkbox and its label on one line, the label naming the day', async () => {
      const { open, root } = await setup();
      await open();

      for (const line of root.querySelectorAll('.open-line')) {
        const box = line.querySelector<HTMLInputElement>('input[type="checkbox"]')!;
        const label = line.querySelector<HTMLLabelElement>('label')!;
        expect(label.htmlFor).toBe(box.id);
        expect(label.textContent).toMatch(/^Open on (Monday|Tuesday|Wednesday|Thursday|Friday|Saturday|Sunday)$/);
        // The two are siblings in one flex row that never wraps: no line break can come between them.
        expect(box.parentElement).toBe(line);
        expect(label.parentElement).toBe(line);
      }
    });

    it('says the car site has no opening hours yet, and lets the first day be opened', async () => {
      const { root, http, settle, check, $, saveRules } = await setup({ site: 'car' });
      http.expectOne(URL('car')).flush(view({ site: 'car', rules: [], version: 'v0' }));
      await settle();

      expect(root.textContent).toContain('No opening hours yet.');
      expect(root.querySelectorAll('fieldset.day.closed')).toHaveLength(7);
      expect($<HTMLButtonElement>('form button[type="submit"]').disabled).toBe(true);
      await check('#open-6', true);
      $<HTMLButtonElement>('form button[type="submit"]').click();
      await settle();
      const request = http.expectOne({ method: 'PUT', url: URL('car', '/rules') });
      expect(request.request.body).toEqual({ rules: [{ dayOfWeek: 6, opens: '08:00', closes: '18:00', slotMinutes: 60 }], expectedVersion: 'v0' });
      request.flush(view({ site: 'car', rules: [{ dayOfWeek: 6, opens: '08:00', closes: '18:00', slotMinutes: 60 }], version: 'v1' }));
      await settle();
      expect(saveRules).toBeTypeOf('function');
    });

    it('saves the open days only, with the version the admin saw', async () => {
      const { open, type, check, saveRules, settle, root, saveButton } = await setup();
      await open();
      expect(saveButton().disabled).toBe(true);
      await type('#closes-1', '16:30');
      await type('#step-1', '30');
      for (const day of [0, 2, 3, 4, 5, 6]) {
        await check(`#open-${day}`, false);
      }
      expect(saveButton().disabled).toBe(false);

      const request = await saveRules();
      expect(request.request.body).toEqual({ rules: [{ dayOfWeek: 1, opens: '08:00', closes: '16:30', slotMinutes: 30 }], expectedVersion: 'v1' });
      expect(root.querySelector('.status [role="status"]')!.textContent).toContain('Saving…');
      request.flush(view({ rules: [{ dayOfWeek: 1, opens: '08:00', closes: '16:30', slotMinutes: 30 }], version: 'v2' }));
      await settle();

      expect(root.querySelector('.confirm')!.textContent).toBe('Saved: the opening hours are updated.');
      expect(saveButton().disabled).toBe(true);
      expect(root.querySelector<HTMLInputElement>('#open-2')!.checked).toBe(false);
    });

    it('sends the next save against the version the last one answered', async () => {
      const { open, type, saveRules, settle } = await setup();
      await open();
      await type('#closes-1', '17:00');
      (await saveRules()).flush(view({ version: 'v2' }));
      await settle();
      await type('#closes-1', '16:00');

      const second = await saveRules();
      expect((second.request.body as { expectedVersion: string }).expectedVersion).toBe('v2');
      second.flush(view({ version: 'v3' }));
      await settle();
    });

    it('refuses to send a set with no open day, in the API\'s own words, and calls nothing', async () => {
      const { open, check, root, settle, $ } = await setup();
      await open();
      for (const day of [0, 1, 2, 3, 4, 5, 6]) {
        await check(`#open-${day}`, false);
      }
      $<HTMLButtonElement>('form button[type="submit"]').click();
      await settle();

      expect(root.querySelector('.notice')!.textContent).toContain('Keep at least one open day: close a day with a blackout date instead.');
    });

    it('shows the API\'s sentences row by row, under the day\'s name', async () => {
      const { open, type, saveRules, settle, root } = await setup();
      await open();
      await type('#closes-2', '07:00');
      await type('#step-3', '5');
      (await saveRules()).flush(
        problem(400, { errors: { 'rules[1].closes': ['The closing time must be after the opening time.'], 'rules[2].slotMinutes': ['The step must be from 15 to 240 minutes.'] } }),
        { status: 400, statusText: 'Bad Request' },
      );
      await settle();

      const lines = [...root.querySelectorAll('.status .notice li')].map((li) => li.textContent);
      expect(lines).toEqual(['Tuesday: The closing time must be after the opening time.', 'Wednesday: The step must be from 15 to 240 minutes.']);
      expect(root.querySelector<HTMLInputElement>('#closes-2')!.value).toBe('07:00');
    });

    it('says a set changed by someone else is a 409 and offers to reload it, which brings the saved rules back', async () => {
      const { open, type, saveRules, settle, root, http, $ } = await setup();
      await open();
      await type('#closes-1', '16:00');
      (await saveRules()).flush(problem(409, { detail: 'The opening hours changed since you opened them; reload them.' }), { status: 409, statusText: 'Conflict' });
      await settle();

      expect(root.querySelector('.status [role="alert"]')!.textContent).toContain('The opening hours changed since you opened them; reload them.');
      expect($<HTMLInputElement>('#closes-1').value).toBe('16:00');
      const reload = root.querySelector<HTMLButtonElement>('.status [role="alert"] button')!;
      expect(reload.textContent).toBe('Reload the opening hours');
      reload.click();
      await settle();
      http.expectOne(URL('lan')).flush(view({ version: 'v9' }));
      await settle();

      expect($<HTMLInputElement>('#closes-1').value).toBe('18:00');
    });

    it('keeps what is typed while the save is out, and sends it next', async () => {
      const { open, type, saveRules, settle, $ } = await setup();
      await open();
      await type('#closes-1', '17:00');
      const first = await saveRules();
      await type('#closes-2', '16:00');
      first.flush(view({ rules: EVERY_DAY.map((rule) => (rule.dayOfWeek === 1 ? { ...rule, closes: '17:00' } : rule)), version: 'v2' }));
      await settle();

      expect($<HTMLInputElement>('#closes-2').value).toBe('16:00');
      expect($<HTMLButtonElement>('form button[type="submit"]').disabled).toBe(false);
      const second = await saveRules();
      expect(second.request.body).toMatchObject({ expectedVersion: 'v2' });
      second.flush(view({ version: 'v3' }));
      await settle();
    });

    it('says it could not save when the server cannot be reached, and keeps the form', async () => {
      const { open, type, saveRules, settle, root, $ } = await setup();
      await open();
      await type('#closes-1', '17:00');
      (await saveRules()).flush(problem(503), { status: 503, statusText: 'Unavailable' });
      await settle();

      expect(root.querySelector('.status [role="alert"]')!.textContent).toContain("can't reach its server");
      expect($<HTMLInputElement>('#closes-1').value).toBe('17:00');
    });
  });

  describe('the site', () => {
    it('is chosen in the address, and a change of it loads the other site', async () => {
      const { open, root, navigate, query$, http, settle } = await setup();
      await open();
      const select = root.querySelector<HTMLSelectElement>('#availability-site')!;
      expect(select.value).toBe('lan');
      select.value = 'car';
      select.dispatchEvent(new Event('change'));
      await settle();

      expect(navigate).toHaveBeenCalledWith([], expect.objectContaining({ queryParams: { site: 'car' } }));
      expect(query$.value.get('site')).toBe('car');
      http.expectOne(URL('car')).flush(view({ site: 'car', rules: [], version: 'v0' }));
      await settle();
      expect(root.textContent).toContain('No opening hours yet.');
    });

    it('treats a site it does not know as lan', async () => {
      const { http, settle } = await setup({ site: 'main' });
      http.expectOne(URL('lan')).flush(view());
      await settle();
    });

    it('ignores an answer for a site the admin has since left', async () => {
      const { http, query$, settle, root } = await setup();
      const old = http.expectOne(URL('lan'));
      query$.next(convertToParamMap({ site: 'car' }));
      await settle();
      http.expectOne(URL('car')).flush(view({ site: 'car', rules: [], version: 'v0' }));
      await settle();
      old.flush(view());
      await settle();

      expect(root.textContent).toContain('No opening hours yet.');
    });
  });

  describe('the blackout dates', () => {
    const WITH_TWO = { blackouts: [{ date: '2026-12-25', reason: 'Christmas' }, { date: '2027-01-01', reason: '' }] };

    it('lists them with their reasons, and Remove buttons that name the date', async () => {
      const { open, root } = await setup();
      await open(view(WITH_TWO));

      const rows = [...root.querySelectorAll('.blackouts li')].map((li) => li.textContent!.replace(/\s+/g, ' ').trim());
      expect(rows).toEqual(['Dec 25, 2026 Christmas Remove', 'Jan 1, 2027 No reason given Remove']);
      expect(root.querySelector('.blackouts button')!.getAttribute('aria-label')).toBe('Remove the blackout on Dec 25, 2026');
    });

    it('says there are none, and the add form is there', async () => {
      const { open, root } = await setup();
      await open();

      expect(root.textContent).toContain('No blackout dates from today on.');
      expect(root.querySelector<HTMLInputElement>('#blackout-date')!.getAttribute('min')).toMatch(/^\d{4}-\d{2}-\d{2}$/);
      expect(root.querySelector<HTMLButtonElement>('.add button[type="submit"]')!.disabled).toBe(true);
    });

    it('adds a date and its reason, shows it in order, and clears the form', async () => {
      const { open, type, http, settle, root, $ } = await setup();
      await open(view(WITH_TWO));
      await type('#blackout-date', '2026-12-31');
      await type('#blackout-reason', 'New Year\'s Eve');
      $<HTMLButtonElement>('.add button[type="submit"]').click();
      await settle();

      const request = http.expectOne({ method: 'POST', url: URL('lan', '/blackouts') });
      expect(request.request.body).toEqual({ date: '2026-12-31', reason: 'New Year\'s Eve' });
      request.flush({ date: '2026-12-31', reason: 'New Year\'s Eve' }, { status: 201, statusText: 'Created' });
      await settle();

      expect([...root.querySelectorAll('.blackouts .date')].map((d) => d.textContent)).toEqual(['Dec 25, 2026', 'Dec 31, 2026', 'Jan 1, 2027']);
      expect($<HTMLInputElement>('#blackout-date').value).toBe('');
      expect($<HTMLInputElement>('#blackout-reason').value).toBe('');
      expect(root.querySelectorAll('.confirm')[0].textContent).toBe('Dec 31, 2026 is a blackout date.');
    });

    it('sends no reason when there is none', async () => {
      const { open, type, http, settle, $ } = await setup();
      await open();
      await type('#blackout-date', '2026-12-31');
      $<HTMLButtonElement>('.add button[type="submit"]').click();
      await settle();

      const request = http.expectOne({ method: 'POST', url: URL('lan', '/blackouts') });
      expect(request.request.body).toEqual({ date: '2026-12-31' });
      request.flush({ date: '2026-12-31', reason: '' }, { status: 201, statusText: 'Created' });
      await settle();
    });

    it('shows the API\'s sentence when a date has appointments, and keeps the form', async () => {
      const { open, type, http, settle, root, $ } = await setup();
      await open();
      await type('#blackout-date', '2026-12-02');
      $<HTMLButtonElement>('.add button[type="submit"]').click();
      await settle();
      http
        .expectOne({ method: 'POST', url: URL('lan', '/blackouts') })
        .flush(problem(409, { detail: '2 appointments are booked on December 2, 2026; move or cancel them first.' }), { status: 409, statusText: 'Conflict' });
      await settle();

      const alerts = [...root.querySelectorAll('.status [role="alert"]')].map((a) => a.textContent);
      expect(alerts.join(' ')).toContain('2 appointments are booked on December 2, 2026; move or cancel them first.');
      expect($<HTMLInputElement>('#blackout-date').value).toBe('2026-12-02');
      expect(root.querySelector('.blackouts')).toBeNull();
    });

    it('shows the API\'s sentence for a date that is not allowed', async () => {
      const { open, type, http, settle, root, $ } = await setup();
      await open();
      await type('#blackout-date', '2026-11-01');
      $<HTMLButtonElement>('.add button[type="submit"]').click();
      await settle();
      http
        .expectOne({ method: 'POST', url: URL('lan', '/blackouts') })
        .flush(problem(400, { errors: { date: ['Choose today or a later date.'] } }), { status: 400, statusText: 'Bad Request' });
      await settle();

      expect(root.querySelector('.add ~ .status .notice')!.textContent).toContain('Choose today or a later date.');
    });

    it('removes a date, and the list drops it', async () => {
      const { open, http, settle, root } = await setup();
      await open(view(WITH_TWO));
      root.querySelector<HTMLButtonElement>('.blackouts button')!.click();
      await settle();

      const request = http.expectOne({ method: 'DELETE', url: URL('lan', '/blackouts/2026-12-25') });
      request.flush(null, { status: 204, statusText: 'No Content' });
      await settle();

      expect([...root.querySelectorAll('.blackouts .date')].map((d) => d.textContent)).toEqual(['Jan 1, 2027']);
      expect(root.querySelectorAll('.confirm')[0].textContent).toBe('Dec 25, 2026 is open for bookings again.');
    });

    it('drops a date the API says is already gone', async () => {
      const { open, http, settle, root } = await setup();
      await open(view(WITH_TWO));
      root.querySelector<HTMLButtonElement>('.blackouts button')!.click();
      await settle();
      http.expectOne({ method: 'DELETE', url: URL('lan', '/blackouts/2026-12-25') }).flush(problem(404), { status: 404, statusText: 'Not Found' });
      await settle();

      expect(root.querySelectorAll('.blackouts li')).toHaveLength(1);
    });

    it('keeps the date and says so when removing it did not work', async () => {
      const { open, http, settle, root } = await setup();
      await open(view(WITH_TWO));
      root.querySelector<HTMLButtonElement>('.blackouts button')!.click();
      await settle();
      http.expectOne({ method: 'DELETE', url: URL('lan', '/blackouts/2026-12-25') }).flush(problem(503), { status: 503, statusText: 'Unavailable' });
      await settle();

      expect(root.querySelectorAll('.blackouts li')).toHaveLength(2);
      expect(root.querySelectorAll('.status [role="alert"]')[1].textContent).toContain("can't reach its server");
    });
  });

  describe('when it cannot load', () => {
    it('says so with Try again, which asks again', async () => {
      const { http, root, settle } = await setup();
      http.expectOne(URL('lan')).flush(problem(503), { status: 503, statusText: 'Unavailable' });
      await settle();

      expect(root.querySelector('[role="alert"]')!.textContent).toContain("can't reach its server");
      root.querySelector<HTMLButtonElement>('[role="alert"] button')!.click();
      await settle();
      http.expectOne(URL('lan')).flush(view());
      await settle();

      expect(root.querySelectorAll('fieldset.day')).toHaveLength(7);
    });
  });
});
