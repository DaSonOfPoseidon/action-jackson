import { withInterceptors } from '@angular/common/http';
import { HttpTestingController, type TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { provideSite } from '@aj/shared';
import { BehaviorSubject } from 'rxjs';
import { adminUnauthorizedInterceptor } from '../session/unauthorized.interceptor';
import { ID, UPDATED, detail, problem } from './appointment-fixtures';
import { AppointmentDetailPage } from './appointment-detail';
import { AppointmentMemory } from './appointment-filters';
import { answerFiles } from '../attachments/attachment-fixtures';

const turn = () => new Promise((resolve) => setTimeout(resolve, 0));
const URL = (site: string, id: string) => `/api/admin/${site}/appointments/${id}`;
const STARTS_URL = (site: string, id: string) => `${URL(site, id)}/availability`;
const NEXT_VERSION = '2026-11-23T12:00:00+00:00';

async function setup(site = 'lan', id = ID) {
  const params$ = new BehaviorSubject(convertToParamMap({ site, id }));
  TestBed.configureTestingModule({
    providers: [
      provideSite('admin', withInterceptors([adminUnauthorizedInterceptor])),
      provideHttpClientTesting(),
      provideRouter([]),
      { provide: ActivatedRoute, useValue: { snapshot: { paramMap: params$.value }, paramMap: params$ } },
    ],
  });
  const http = TestBed.inject(HttpTestingController);
  const fixture = TestBed.createComponent(AppointmentDetailPage);
  document.body.appendChild(fixture.nativeElement);
  await fixture.whenStable();
  const root = fixture.nativeElement as HTMLElement;
  const settle = async () => {
    await turn();
    await fixture.whenStable();
  };
  const open = async (body: object = detail()) => {
    http.expectOne(URL(site, id)).flush(body);
    await settle();
  };
  const $ = <T extends HTMLElement>(selector: string) => root.querySelector<T>(selector)!;
  const type = async (selector: string, value: string) => {
    const field = $<HTMLTextAreaElement>(selector);
    field.value = value;
    field.dispatchEvent(new Event('input', { bubbles: true }));
    await settle();
  };
  const pick = async (value: string) => {
    const select = $<HTMLSelectElement>('#detail-status');
    select.value = value;
    select.dispatchEvent(new Event('change', { bubbles: true }));
    await settle();
  };
  // A new date: the field says it, and the API is asked which starts are open that day.
  const pickDate = async (date: string, starts: readonly string[] = ['09:00', '10:00', '11:00']) => {
    await type('#detail-date', date);
    http.expectOne((r) => r.url === STARTS_URL(site, id) && r.params.get('date') === date).flush({ date, timeZone: 'America/Chicago', starts });
    await settle();
  };
  const pickTime = async (value: string) => {
    const select = $<HTMLSelectElement>('#detail-time');
    select.value = value;
    select.dispatchEvent(new Event('change', { bubbles: true }));
    await settle();
  };
  const save = async (): Promise<TestRequest> => {
    $<HTMLButtonElement>('button[type="submit"]').click();
    await settle();
    return http.expectOne({ method: 'PATCH', url: URL(site, id) });
  };
  const options = () => [...root.querySelectorAll<HTMLOptionElement>('#detail-status option')].map((o) => o.value);
  const select = () => $<HTMLSelectElement>('#detail-status');
  const saveButton = () => $<HTMLButtonElement>('button[type="submit"]');
  return { fixture, root, http, params$, settle, open, $, type, pick, pickDate, pickTime, save, options, select, saveButton };
}

describe('AppointmentDetailPage', () => {
  afterEach(() => {
    const http = TestBed.inject(HttpTestingController);
    answerFiles(http);
    http.verify();
  });

  describe('the appointment', () => {
    it('loads the appointment named by the address and says who, what and when, in Central Time', async () => {
      const { http, root, settle } = await setup('car', ID);
      expect(root.textContent).toContain('Loading the appointment…');
      http.expectOne(URL('car', ID)).flush(detail({ site: 'car', kindLabel: 'Audio install', customer: { name: 'Keisha Whitfield', email: 'k@example.test', phone: null, addressLines: [] } }));
      await settle();

      expect(root.querySelector('h1')!.textContent).toBe('Keisha Whitfield');
      expect(root.querySelector('.identity')!.textContent).toContain('Audio install');
      expect(root.querySelector('.identity')!.textContent).toContain('Car audio');
      expect(root.querySelector('.identity')!.textContent).toContain('Scheduled');
      expect(root.querySelector('.when')!.textContent).toBe('Mon, Nov 30, 2026, 9:00 AM – 11:00 AM Central Time');
      const facts = root.textContent!;
      expect(facts).toContain('k@example.test');
      expect(facts).toContain('Not given');
      expect(facts).toContain('2 hours');
      expect(root.querySelector('a[href="mailto:k@example.test"]')).not.toBeNull();
    });

    it('shows the customer\'s phone as a link that dials, the address, the quote and the dates', async () => {
      const { open, root } = await setup();
      await open();

      expect(root.querySelector('a[href="tel:5551234567"]')!.textContent).toBe('(555) 123-4567');
      expect(root.querySelector('dd .line')!.textContent).toBe('12 Elm Street');
      const text = root.textContent!;
      expect(text).toContain('Austin, TX 78701');
      expect(text).toContain('12345678');
      expect(text).toContain('Fri, Nov 20, 2026, 3:30 PM');
    });

    it('links the quote number to the quote of the same site, and says None when the appointment has no quote', async () => {
      const { root, settle, http } = await setup('car', ID);
      http.expectOne(URL('car', ID)).flush(detail({ site: 'car', quoteNumber: '87654321' }));
      await settle();

      expect(root.querySelector('a[href="/quotes/car/87654321"]')!.textContent).toBe('87654321');
    });

    it('says None, with no link, when the appointment has no quote', async () => {
      const { open, root } = await setup();
      await open(detail({ quoteNumber: null }));

      expect(root.querySelector('a[href^="/quotes/"]')).toBeNull();
      expect(root.textContent).toContain('None');
    });

    it('lists the history newest first, in words', async () => {
      const { open, root } = await setup();
      await open(
        detail({
          history: [
            { at: '2026-11-22T16:00:00+00:00', actor: 'admin@example.test', fromStatus: 'Scheduled', toStatus: 'Confirmed', fromStartsAt: null, toStartsAt: null },
            { at: '2026-11-22T15:00:00+00:00', actor: 'admin@example.test', fromStatus: 'Scheduled', toStatus: 'Scheduled', fromStartsAt: '2026-11-30T15:00:00+00:00', toStartsAt: '2026-12-01T16:00:00+00:00' },
            { at: '2026-11-22T14:00:00+00:00', actor: 'admin@example.test', fromStatus: 'Scheduled', toStatus: 'Scheduled', fromStartsAt: null, toStartsAt: null },
            { at: '2026-11-20T21:30:00+00:00', actor: 'customer', fromStatus: null, toStatus: 'Scheduled', fromStartsAt: null, toStartsAt: '2026-11-30T15:00:00+00:00' },
          ],
        }),
      );

      const lines = [...root.querySelectorAll('.history li')].map((li) => li.textContent!.replace(/\s+/g, ' ').trim());
      expect(lines).toEqual([
        'Sun, Nov 22, 2026, 10:00 AM status Scheduled to Confirmed by admin@example.test',
        'Sun, Nov 22, 2026, 9:00 AM moved from Mon, Nov 30, 2026, 9:00 AM to Tue, Dec 1, 2026, 10:00 AM by admin@example.test',
        'Sun, Nov 22, 2026, 8:00 AM Notes changed by admin@example.test',
        'Fri, Nov 20, 2026, 3:30 PM Booked as Scheduled for Mon, Nov 30, 2026, 9:00 AM by customer',
      ]);
    });

    it('says an appointment with no history has none', async () => {
      const { open, root } = await setup();
      await open(detail({ history: [] }));

      expect(root.querySelector('.history')).toBeNull();
      expect(root.textContent).toContain('No changes are recorded');
    });

    it('is not found, with no call, for a site or id that cannot name an appointment', async () => {
      const { root, settle } = await setup('main', 'x');
      await settle();

      expect(root.querySelector('h1')!.textContent).toBe('Appointment not found');
    });

    it('is not found for a 404', async () => {
      const { http, root, settle } = await setup();
      http.expectOne(URL('lan', ID)).flush(problem(404), { status: 404, statusText: 'Not Found' });
      await settle();

      expect(root.querySelector('h1')!.textContent).toBe('Appointment not found');
    });

    it('says it could not load, with Try again, for a 503, and shows the appointment after the retry', async () => {
      const { http, root, settle } = await setup();
      http.expectOne(URL('lan', ID)).flush(problem(503), { status: 503, statusText: 'Unavailable' });
      await settle();

      expect(root.querySelector('[role="alert"]')!.textContent).toContain("can't reach its server");
      root.querySelector<HTMLButtonElement>('[role="alert"] button')!.click();
      await settle();
      http.expectOne(URL('lan', ID)).flush(detail());
      await settle();

      expect(root.querySelector('h1')!.textContent).toBe('Jane Smith');
    });

    it('links back to the list the admin came from', async () => {
      const { open, root, fixture } = await setup();
      TestBed.inject(AppointmentMemory).params.set({ view: 'week', from: '2026-11-30' });
      await open();
      fixture.detectChanges();

      expect(root.querySelector('.back a')!.getAttribute('href')).toBe('/appointments?view=week&from=2026-11-30');
    });
  });

  describe('the status', () => {
    it('offers the current status and exactly the moves the API listed', async () => {
      const { open, options, select, saveButton, root } = await setup();
      await open(detail({ allowedStatuses: ['Confirmed', 'NeedsReview'] }));

      expect(options()).toEqual(['Scheduled', 'Confirmed', 'NeedsReview']);
      expect(select().value).toBe('Scheduled');
      expect(saveButton().disabled).toBe(true);
      expect(root.querySelector('#status-hint')!.textContent).toContain('Only the moves allowed from Scheduled are listed.');
    });

    it('says a completed appointment is final, disables the select and still takes notes', async () => {
      const { open, select, type, saveButton, root } = await setup();
      await open(detail({ status: 'Completed', allowedStatuses: [], rescheduleStatuses: ['Scheduled'] }));

      expect(select().disabled).toBe(true);
      expect(root.querySelector('#status-hint')!.textContent).toContain('final');
      expect(root.querySelector('#detail-date')).toBeNull();
      await type('#detail-notes', 'paid');
      expect(saveButton().disabled).toBe(false);
    });

    it('saves a move with the version the admin saw, and shows the answer', async () => {
      const { open, pick, save, settle, root, select, saveButton } = await setup();
      await open();
      await pick('Confirmed');
      expect(saveButton().disabled).toBe(false);

      const request = await save();
      expect(request.request.body).toEqual({ expectedStatus: 'Scheduled', expectedUpdatedAt: UPDATED, status: 'Confirmed' });
      expect(root.querySelector('.save-status [role="status"]')!.textContent).toContain('Saving…');
      request.flush(detail({ status: 'Confirmed', updatedAt: NEXT_VERSION, allowedStatuses: ['InProgress', 'Completed'] }));
      await settle();

      expect(root.querySelector('.confirm')!.textContent).toBe('Saved: moved from Scheduled to Confirmed.');
      expect(select().value).toBe('Confirmed');
      expect(root.querySelector('.identity')!.textContent).toContain('Confirmed');
      expect(saveButton().disabled).toBe(true);
    });

    it('sends the notes alone when only they changed, trimmed by the API, and counts them against the 4000', async () => {
      const { open, type, save, settle, root, $ } = await setup();
      await open(detail({ notes: 'Gate code 1234' }));
      await type('#detail-notes', 'Gate code 1234. Call first.');

      expect($('#notes-hint').textContent).toContain('27 of 4000');
      expect($<HTMLTextAreaElement>('#detail-notes').getAttribute('maxlength')).toBe('4000');
      const request = await save();
      expect(request.request.body).toEqual({ expectedStatus: 'Scheduled', expectedUpdatedAt: UPDATED, notes: 'Gate code 1234. Call first.' });
      request.flush(detail({ notes: 'Gate code 1234. Call first.', updatedAt: NEXT_VERSION }));
      await settle();

      expect(root.querySelector('.confirm')!.textContent).toBe('Saved: notes saved.');
    });

    it('says the notes were cleared when they are saved empty', async () => {
      const { open, type, save, settle, root } = await setup();
      await open(detail({ notes: 'old' }));
      await type('#detail-notes', '');
      (await save()).flush(detail({ notes: null, updatedAt: NEXT_VERSION }));
      await settle();

      expect(root.querySelector('.confirm')!.textContent).toBe('Saved: notes cleared.');
    });
  });

  describe('giving it a new time', () => {
    it('is offered while the chosen status is one the API lists, and not otherwise', async () => {
      const { open, pick, root } = await setup();
      await open();
      expect(root.querySelector('#detail-date')).not.toBeNull();

      await pick('Cancelled');
      expect(root.querySelector('#detail-date')).toBeNull();
      await pick('Confirmed');
      expect(root.querySelector('#detail-date')).not.toBeNull();
    });

    it('is not offered for a status the API does not list, whatever it is', async () => {
      const { open, root } = await setup();
      await open(detail({ status: 'InProgress', allowedStatuses: ['Completed'], rescheduleStatuses: ['Scheduled'] }));

      expect(root.querySelector('fieldset.reschedule')).toBeNull();
    });

    it('offers dates from today in Chicago, and no start time until a date is chosen', async () => {
      const { open, root } = await setup();
      await open();

      expect(root.querySelector<HTMLInputElement>('#detail-date')!.getAttribute('min')).toMatch(/^\d{4}-\d{2}-\d{2}$/);
      expect(root.querySelector('#detail-time')).toBeNull();
      expect(root.querySelector('.reschedule')!.textContent).toContain('Leave the date blank to keep Mon, Nov 30, 2026, 9:00 AM');
      expect(root.querySelector('.reschedule')!.textContent).toContain('The length stays 2 hours');
    });

    it('asks the API for the open starts of the chosen date and lists them as times in Central Time', async () => {
      const { open, pickDate, root } = await setup();
      await open();
      await pickDate('2026-12-01', ['08:00', '09:30', '13:00']);

      const labels = [...root.querySelectorAll<HTMLOptionElement>('#detail-time option')].map((o) => [o.value, o.textContent!.trim()]);
      expect(labels).toEqual([
        ['', 'Choose a start'],
        ['08:00', '8:00 AM'],
        ['09:30', '9:30 AM'],
        ['13:00', '1:00 PM'],
      ]);
      expect(root.querySelector('label[for="detail-time"]')!.textContent).toContain('Central Time');
      expect(root.querySelector('#time-hint')!.textContent).toContain('Only starts that are open are listed.');
    });

    it('says no start is open when the date has none, and cannot be saved', async () => {
      const { open, pickDate, root, saveButton } = await setup();
      await open();
      await pickDate('2026-12-25', []);

      expect(root.querySelector('#time-hint')!.textContent).toContain('No start is open on that date');
      expect(root.querySelector<HTMLSelectElement>('#detail-time')!.disabled).toBe(true);
      expect(saveButton().disabled).toBe(true);
    });

    it('saves a date and one of its starts with the version, and shows the new time', async () => {
      const { open, pickDate, pickTime, save, settle, root, saveButton, $ } = await setup();
      await open();
      await pickDate('2026-12-01');
      expect(saveButton().disabled).toBe(true);
      await pickTime('10:00');
      expect(saveButton().disabled).toBe(false);

      const request = await save();
      expect(request.request.body).toEqual({ expectedStatus: 'Scheduled', expectedUpdatedAt: UPDATED, date: '2026-12-01', time: '10:00' });
      request.flush(detail({ startsAt: '2026-12-01T16:00:00+00:00', endsAt: '2026-12-01T18:00:00+00:00', updatedAt: NEXT_VERSION }));
      await settle();

      expect(root.querySelector('.confirm')!.textContent).toBe('Saved: rescheduled to Tue, Dec 1, 2026, 10:00 AM.');
      expect(root.querySelector('.when')!.textContent).toContain('Tue, Dec 1, 2026, 10:00 AM – 12:00 PM');
      expect($<HTMLInputElement>('#detail-date').value).toBe('');
      expect(root.querySelector('#detail-time')).toBeNull();
      expect(saveButton().disabled).toBe(true);
    });

    it('sends a move and a new time together', async () => {
      const { open, pick, pickDate, pickTime, save, settle } = await setup();
      await open(detail({ status: 'Cancelled', allowedStatuses: ['Scheduled'], rescheduleStatuses: ['Scheduled', 'Confirmed', 'NeedsReview'] }));
      await pick('Scheduled');
      await pickDate('2026-12-02');
      await pickTime('09:00');

      const request = await save();
      expect(request.request.body).toEqual({
        expectedStatus: 'Cancelled',
        expectedUpdatedAt: UPDATED,
        status: 'Scheduled',
        date: '2026-12-02',
        time: '09:00',
      });
      request.flush(detail({ updatedAt: NEXT_VERSION }));
      await settle();
    });

    it('does not send the old time as a change: the appointment\'s own date and start are no new time', async () => {
      const { open, pickDate, pickTime, saveButton } = await setup();
      await open();
      await pickDate('2026-11-30', ['09:00', '10:00']);
      await pickTime('09:00');

      expect(saveButton().disabled).toBe(true);
    });

    it('drops the start chosen for one date when another date is chosen, and asks for the new date\'s starts', async () => {
      const { open, pickDate, pickTime, root, saveButton } = await setup();
      await open();
      await pickDate('2026-12-01');
      await pickTime('10:00');
      await pickDate('2026-12-02', ['14:00']);

      expect(root.querySelector<HTMLSelectElement>('#detail-time')!.value).toBe('');
      expect(saveButton().disabled).toBe(true);
    });

    it('ignores the starts of a date the admin has since left', async () => {
      const { open, http, type, settle, root } = await setup();
      await open();
      await type('#detail-date', '2026-12-01');
      const stale = http.expectOne((r) => r.url === STARTS_URL('lan', ID) && r.params.get('date') === '2026-12-01');
      await type('#detail-date', '2026-12-02');
      http.expectOne((r) => r.url === STARTS_URL('lan', ID) && r.params.get('date') === '2026-12-02').flush({ date: '2026-12-02', starts: ['15:00'] });
      await settle();
      stale.flush({ date: '2026-12-01', starts: ['08:00', '09:00'] });
      await settle();

      expect([...root.querySelectorAll<HTMLOptionElement>('#detail-time option')].map((o) => o.value)).toEqual(['', '15:00']);
    });

    it('says it could not find the starts, and Try again asks again', async () => {
      const { open, http, type, settle, root } = await setup();
      await open();
      await type('#detail-date', '2026-12-01');
      http.expectOne((r) => r.url === STARTS_URL('lan', ID)).flush(problem(503), { status: 503, statusText: 'Unavailable' });
      await settle();

      const alert = root.querySelector('fieldset [role="alert"]')!;
      expect(alert.textContent).toContain("can't reach its server");
      alert.querySelector<HTMLButtonElement>('button')!.click();
      await settle();
      http.expectOne((r) => r.url === STARTS_URL('lan', ID)).flush({ date: '2026-12-01', starts: ['09:00'] });
      await settle();

      expect(root.querySelectorAll('#detail-time option')).toHaveLength(2);
    });

    it('shows the API\'s sentence next to the time when the save is refused for it', async () => {
      const { open, pickDate, pickTime, save, settle, root } = await setup();
      await open();
      await pickDate('2026-12-01');
      await pickTime('10:00');
      (await save()).flush(problem(400, { errors: { time: ['We have no appointments at that time.'] } }), { status: 400, statusText: 'Bad Request' });
      await settle();

      expect(root.querySelector('#time-error')!.textContent).toContain('We have no appointments at that time.');
      expect(root.querySelector('#detail-time')!.getAttribute('aria-invalid')).toBe('true');
      expect(root.querySelector('#detail-time')!.getAttribute('aria-describedby')).toContain('time-error');
      expect(root.querySelector('.notice h2')!.textContent).toBe('1 problem to fix');
      expect(root.querySelector('.notice a')!.textContent).toBe('New start time: We have no appointments at that time.');
    });
  });

  describe('an edit made while the save is out', () => {
    it('keeps the notes typed after the click, and the next save sends them against the new version', async () => {
      const { open, type, save, settle, $ } = await setup();
      await open();
      await type('#detail-notes', 'one');
      const first = await save();
      await type('#detail-notes', 'one and two');
      first.flush(detail({ notes: 'one', updatedAt: NEXT_VERSION }));
      await settle();

      expect($<HTMLTextAreaElement>('#detail-notes').value).toBe('one and two');
      const second = await save();
      expect(second.request.body).toEqual({ expectedStatus: 'Scheduled', expectedUpdatedAt: NEXT_VERSION, notes: 'one and two' });
      second.flush(detail({ notes: 'one and two' }));
      await settle();
    });

    it('keeps a new time typed after the click, and asks for its starts again', async () => {
      const { open, type, save, settle, http, root } = await setup();
      await open();
      await type('#detail-notes', 'note');
      const first = await save();
      await type('#detail-date', '2026-12-03');
      http.expectOne((r) => r.url === STARTS_URL('lan', ID) && r.params.get('date') === '2026-12-03').flush({ date: '2026-12-03', starts: ['09:00'] });
      await settle();
      first.flush(detail({ notes: 'note', updatedAt: NEXT_VERSION }));
      await settle();

      expect(root.querySelector<HTMLInputElement>('#detail-date')!.value).toBe('2026-12-03');
      http.expectOne((r) => r.url === STARTS_URL('lan', ID) && r.params.get('date') === '2026-12-03').flush({ date: '2026-12-03', starts: ['09:00'] });
      await settle();
    });

    it('puts a move back to the saved status when the new answer no longer allows it', async () => {
      const { open, pick, save, settle, select, saveButton } = await setup();
      await open();
      await pick('Confirmed');
      const first = await save();
      await pick('NoShow');
      first.flush(detail({ status: 'Confirmed', allowedStatuses: ['InProgress', 'Completed'], updatedAt: NEXT_VERSION }));
      await settle();

      expect(select().value).toBe('Confirmed');
      expect(saveButton().disabled).toBe(true);
    });

    it('sends nothing for a second click while the first save is out', async () => {
      const { open, type, http, root, settle } = await setup();
      await open();
      await type('#detail-notes', 'x');
      const form = root.querySelector('form')!;
      form.dispatchEvent(new Event('submit', { cancelable: true }));
      form.dispatchEvent(new Event('submit', { cancelable: true }));
      await settle();

      http.expectOne({ method: 'PATCH', url: URL('lan', ID) }).flush(detail({ notes: 'x' }));
      await settle();
    });
  });

  describe('when the save is refused', () => {
    it('shows the API\'s sentence for a 409 with Reload, which loads the appointment again and drops the draft', async () => {
      const { open, pick, type, save, root, settle, http, select, $ } = await setup();
      await open();
      await pick('Cancelled');
      await type('#detail-notes', 'my draft');
      (await save()).flush(problem(409, { detail: 'This appointment changed since you opened it; reload it.' }), { status: 409, statusText: 'Conflict' });
      await settle();

      expect(root.querySelector('[role="alert"]')!.textContent).toContain('This appointment changed since you opened it; reload it.');
      // The draft is still in the form until the admin reloads.
      expect(select().value).toBe('Cancelled');
      const reload = root.querySelector<HTMLButtonElement>('[role="alert"] button')!;
      expect(reload.textContent).toBe('Reload this appointment');
      reload.click();
      await settle();
      http.expectOne(URL('lan', ID)).flush(detail({ status: 'Confirmed', allowedStatuses: ['InProgress'], updatedAt: NEXT_VERSION }));
      await settle();

      expect(select().value).toBe('Confirmed');
      expect($<HTMLTextAreaElement>('#detail-notes').value).toBe('');
      expect(root.querySelector('[role="alert"]')!.textContent!.trim()).toBe('');
    });

    it('shows the time that is not available as the API says it, and keeps the form', async () => {
      const { open, pickDate, pickTime, save, root, settle } = await setup();
      await open();
      await pickDate('2026-12-01');
      await pickTime('10:00');
      (await save()).flush(problem(409, { detail: "That time isn't available." }), { status: 409, statusText: 'Conflict' });
      await settle();

      expect(root.querySelector('.save-status [role="alert"]')!.textContent).toContain("That time isn't available.");
      expect(root.querySelector<HTMLSelectElement>('#detail-time')!.value).toBe('10:00');
    });

    it('says it could not save when the server cannot be reached, and keeps the draft', async () => {
      const { open, type, save, root, settle, $ } = await setup();
      await open();
      await type('#detail-notes', 'keep me');
      (await save()).flush(problem(503), { status: 503, statusText: 'Unavailable' });
      await settle();

      expect(root.querySelector('.save-status [role="alert"]')!.textContent).toContain("can't reach its server");
      expect($<HTMLTextAreaElement>('#detail-notes').value).toBe('keep me');
      expect($<HTMLButtonElement>('button[type="submit"]').disabled).toBe(false);
    });

    it('goes to not found when the appointment is gone', async () => {
      const { open, type, save, root, settle } = await setup();
      await open();
      await type('#detail-notes', 'x');
      (await save()).flush(problem(404), { status: 404, statusText: 'Not Found' });
      await settle();

      expect(root.querySelector('h1')!.textContent).toBe('Appointment not found');
    });

    it('shows the API\'s sentence for the status and the notes next to their fields', async () => {
      const { open, pick, save, root, settle } = await setup();
      await open();
      await pick('Confirmed');
      (await save()).flush(problem(400, { errors: { status: ['Choose a status from the list.'], notes: ['Notes must be at most 4000 characters.'] } }), {
        status: 400,
        statusText: 'Bad Request',
      });
      await settle();

      expect(root.querySelector('#status-error')!.textContent).toContain('Choose a status from the list.');
      expect(root.querySelector('#notes-error')!.textContent).toContain('Notes must be at most 4000 characters.');
      expect(root.querySelector('.notice h2')!.textContent).toBe('2 problems to fix');
    });
  });
});
