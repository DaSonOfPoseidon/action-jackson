import { withInterceptors } from '@angular/common/http';
import { HttpTestingController, type TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { provideSite } from '@aj/shared';
import { BehaviorSubject } from 'rxjs';
import { adminUnauthorizedInterceptor } from '../session/unauthorized.interceptor';
import { ConsultationDetailPage } from './consultation-detail';
import { ListMemory } from './consultation-filters';
import { UPDATED, carDetail, detail, problem } from './consultation-fixtures';

const turn = () => new Promise((resolve) => setTimeout(resolve, 0));
const URL = (site: string, number: string) => `/api/admin/${site}/consultations/${number}`;

async function setup(site = 'lan', number = '12345678') {
  const params$ = new BehaviorSubject(convertToParamMap({ site, requestNumber: number }));
  TestBed.configureTestingModule({
    providers: [
      provideSite('admin', withInterceptors([adminUnauthorizedInterceptor])),
      provideHttpClientTesting(),
      provideRouter([]),
      { provide: ActivatedRoute, useValue: { snapshot: { paramMap: params$.value }, paramMap: params$ } },
    ],
  });
  const http = TestBed.inject(HttpTestingController);
  const fixture = TestBed.createComponent(ConsultationDetailPage);
  document.body.appendChild(fixture.nativeElement);
  await fixture.whenStable();
  const root = fixture.nativeElement as HTMLElement;
  const settle = async () => {
    await turn();
    await fixture.whenStable();
  };
  const open = async (body: object = detail()) => {
    http.expectOne(URL(site, number)).flush(body);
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
  const save = async (): Promise<TestRequest> => {
    $<HTMLButtonElement>('button[type="submit"]').click();
    await settle();
    return http.expectOne({ method: 'PATCH', url: URL(site, number) });
  };
  const options = () => [...root.querySelectorAll<HTMLOptionElement>('#detail-status option')].map((o) => o.value);
  return { fixture, root, http, params$, settle, open, $, type, pick, save, options };
}

describe('ConsultationDetailPage', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('says a car customer\'s request in words: the vehicle, the services and the message, as text and without lan\'s fields', async () => {
    const { open, root } = await setup('car', '87654321');
    await open(carDetail());

    const rows = [...root.querySelectorAll('.facts dt')].map((dt) => [dt.textContent, dt.nextElementSibling!.textContent]);
    expect(rows).toContainEqual(['Vehicle', '2019 Ford F-150 XLT']);
    expect(rows).toContainEqual(['Services', 'Car audio, Remote start']);
    expect(rows).toContainEqual(['Message', 'Two subs <b>please</b>']);
    expect(root.querySelector('.message b')).toBeNull();
    for (const lan of ['Home size', 'Internet provider', 'Current issues', 'Package']) {
      expect(root.textContent).not.toContain(lan);
    }
    expect(root.querySelector('h1')!.textContent).toBe('Keisha Whitfield');
  });

  it('shows a car request with no vehicle given as not given, and still offers the status moves', async () => {
    const { open, root, options } = await setup('car', '87654321');
    await open(carDetail({ details: { squareFootage: null, isp: null, currentIssues: [], interestedServices: [], interestedPackage: null, car: { vehicle: null, interestedServices: [], message: null } } }));

    const rows = [...root.querySelectorAll('.facts dt')].map((dt) => [dt.textContent, dt.nextElementSibling!.textContent]);
    expect(rows).toContainEqual(['Vehicle', 'Not given']);
    expect(rows).toContainEqual(['Services', 'None selected']);
    expect(options()).toContain('Contacted');
  });

  it('keeps a lan request as it was: its own fields, and no vehicle', async () => {
    const { open, root } = await setup();
    await open(detail());

    expect(root.textContent).toContain('Home size');
    expect(root.textContent).toContain('1,500 - 2,500 sq ft');
    expect(root.textContent).not.toContain('Vehicle');
  });

  it('loads the request named by the address and shows every field the customer sent', async () => {
    const { http, root, settle } = await setup('car', '87654321');
    expect(root.textContent).toContain('Loading the request…');
    http.expectOne(URL('car', '87654321')).flush(
      detail({
        site: 'car',
        requestNumber: '87654321',
        name: 'Keisha Whitfield',
        phone: null,
        message: 'Call after five.',
      }),
    );
    await settle();

    expect(root.querySelector('h1')!.textContent).toBe('Keisha Whitfield');
    expect(root.querySelector('.identity')!.textContent).toContain('Request 87654321');
    expect(root.querySelector('.identity')!.textContent).toContain('Car audio');
    const facts = root.textContent!;
    for (const text of ['jane@example.test', 'Not given', '1,500 - 2,500 sq ft', 'Cox', 'Weak WiFi, Dead zones', 'Networking, Cameras', 'Call after five.', 'Nov 20, 2026, 3:30 PM']) {
      expect(facts, text).toContain(text);
    }
    expect(root.querySelector('a[href="mailto:jane@example.test"]')).not.toBeNull();
  });

  it('links a phone number a phone can dial', async () => {
    const { open, root } = await setup();
    await open();

    expect(root.querySelector('a[href="tel:5551234567"]')!.textContent).toBe('(555) 123-4567');
  });

  it('does not ask the API for a request that cannot exist, and says it was not found', async () => {
    const { http, root, settle } = await setup('main', '12345678');
    await settle();

    http.expectNone(() => true);
    expect(root.textContent).toContain('Request not found');
  });

  it('says not found for a 404', async () => {
    const { http, root, settle } = await setup();
    http.expectOne(URL('lan', '12345678')).flush(problem(404), { status: 404, statusText: 'Not Found' });
    await settle();

    expect(root.textContent).toContain('Request not found');
    expect(root.querySelector('form')).toBeNull();
  });

  it('says it could not load, and Try again loads again', async () => {
    const { http, root, settle } = await setup();
    http.expectOne(URL('lan', '12345678')).flush(problem(503), { status: 503, statusText: 'Unavailable' });
    await settle();
    expect(root.querySelector('[role="alert"]')!.textContent).toContain("can't reach its server");

    root.querySelector<HTMLButtonElement>('[role="alert"] button')!.click();
    await settle();
    http.expectOne(URL('lan', '12345678')).flush(detail());
    await settle();

    expect(root.querySelector('h1')!.textContent).toBe('Jane Smith');
  });

  it('links back to the list the admin came from', async () => {
    const { open, root } = await setup();
    TestBed.inject(ListMemory).params.set({ site: 'lan', status: 'New' });
    await open();

    expect(root.querySelector('.back a')!.getAttribute('href')).toBe('/consultations?site=lan&status=New');
  });

  describe('the status select', () => {
    it('offers the current status and exactly the moves the API listed', async () => {
      const { open, options } = await setup();
      await open(detail({ status: 'Booked', allowedStatuses: ['Quoted', 'Completed', 'Closed'] }));

      expect(options()).toEqual(['Booked', 'Quoted', 'Completed', 'Closed']);
    });

    it('offers nothing but the current status, and says why, for a request with no moves', async () => {
      const { open, options, $ } = await setup();
      await open(detail({ status: 'Completed', allowedStatuses: [] }));

      expect(options()).toEqual(['Completed']);
      expect($<HTMLSelectElement>('#detail-status').disabled).toBe(true);
      expect($('#status-hint').textContent).toContain('final');
    });

    it('says which status is current', async () => {
      const { open, root } = await setup();
      await open(detail({ status: 'ConsultationScheduled' }));

      expect(root.querySelector('#detail-status option')!.textContent!.trim()).toBe('Consultation scheduled (current)');
    });
  });

  describe('saving', () => {
    it('is off until something changes', async () => {
      const { open, $, pick, type } = await setup();
      await open();
      expect($<HTMLButtonElement>('button[type="submit"]').disabled).toBe(true);

      await pick('Contacted');
      expect($<HTMLButtonElement>('button[type="submit"]').disabled).toBe(false);
      await pick('New');
      expect($<HTMLButtonElement>('button[type="submit"]').disabled).toBe(true);
      await type('#detail-notes', 'a note');
      expect($<HTMLButtonElement>('button[type="submit"]').disabled).toBe(false);
    });

    it('sends the status it saw and the move, then shows the answer and says what was saved', async () => {
      const { open, pick, save, root, settle, $ } = await setup();
      await open();
      await pick('Contacted');
      const request = await save();
      expect(request.request.body).toEqual({ expectedStatus: 'New', expectedUpdatedAt: UPDATED, status: 'Contacted' });
      expect($<HTMLButtonElement>('button[type="submit"]').disabled).toBe(true);
      request.flush(detail({ status: 'Contacted', allowedStatuses: ['ConsultationScheduled', 'Closed', 'New'] }));
      await settle();

      expect(root.querySelector('[role="status"] .confirm')!.textContent).toBe('Saved: moved from New to Contacted.');
      expect(root.querySelector('.identity')!.textContent).toContain('Contacted');
      expect(root.querySelector('#detail-status option')!.textContent).toContain('Contacted (current)');
      expect($<HTMLButtonElement>('button[type="submit"]').disabled).toBe(true);
    });

    it('sends the notes alone when only they changed, and keeps what the API sent back', async () => {
      const { open, type, save, root, settle, $ } = await setup();
      await open();
      await type('#detail-notes', '  Left a voicemail.  ');
      const request = await save();
      expect(request.request.body).toEqual({ expectedStatus: 'New', expectedUpdatedAt: UPDATED, adminNotes: '  Left a voicemail.  ' });
      request.flush(detail({ adminNotes: 'Left a voicemail.' }));
      await settle();

      expect(root.querySelector('.confirm')!.textContent).toBe('Saved: notes saved.');
      expect($<HTMLTextAreaElement>('#detail-notes').value).toBe('Left a voicemail.');
    });

    it('sends the version it holds, exactly as it came, and the new one after a save', async () => {
      const { open, type, save, settle } = await setup();
      await open(detail({ updatedAt: '2026-11-20T21:30:00.123456+00:00' }));
      await type('#detail-notes', 'one');
      const first = await save();
      expect(first.request.body.expectedUpdatedAt).toBe('2026-11-20T21:30:00.123456+00:00');
      first.flush(detail({ adminNotes: 'one', updatedAt: '2026-11-23T12:00:00.000001+00:00' }));
      await settle();

      await type('#detail-notes', 'two');
      const second = await save();
      expect(second.request.body.expectedUpdatedAt).toBe('2026-11-23T12:00:00.000001+00:00');
      second.flush(detail({ adminNotes: 'two' }));
      await settle();
    });

    it('sends both, and clears the notes when they are emptied', async () => {
      const { open, type, pick, save, root, settle } = await setup();
      await open(detail({ adminNotes: 'old' }));
      await type('#detail-notes', '');
      await pick('Closed');
      const request = await save();
      expect(request.request.body).toEqual({ expectedStatus: 'New', expectedUpdatedAt: UPDATED, status: 'Closed', adminNotes: '' });
      request.flush(detail({ status: 'Closed', adminNotes: null, allowedStatuses: ['New'] }));
      await settle();

      expect(root.querySelector('.confirm')!.textContent).toBe('Saved: moved from New to Closed and notes cleared.');
    });

    it('counts the notes against the 4000 the API keeps and stops the field there', async () => {
      const { open, type, $ } = await setup();
      await open();
      await type('#detail-notes', 'a'.repeat(120));

      expect($('#notes-hint').textContent).toContain('120 of 4000 characters');
      expect($('#detail-notes').getAttribute('maxlength')).toBe('4000');
    });

    describe('an edit made while the save is out', () => {
      const select = (root: HTMLElement) => root.querySelector<HTMLSelectElement>('#detail-status')!;

      it('keeps the notes typed after the click, and the next save sends them against the new version', async () => {
        const { open, type, save, root, settle, $ } = await setup();
        await open();
        await type('#detail-notes', 'one');
        const first = await save();
        await type('#detail-notes', 'one and two');
        first.flush(detail({ adminNotes: 'one', updatedAt: '2026-11-23T12:00:00+00:00' }));
        await settle();

        expect($<HTMLTextAreaElement>('#detail-notes').value).toBe('one and two');
        expect($('#notes-hint').textContent).toContain('11 of 4000');
        expect($<HTMLButtonElement>('button[type="submit"]').disabled).toBe(false);
        expect(root.querySelector('.confirm')!.textContent).toBe('Saved: notes saved.');

        const second = await save();
        expect(second.request.body).toEqual({ expectedStatus: 'New', expectedUpdatedAt: '2026-11-23T12:00:00+00:00', adminNotes: 'one and two' });
        second.flush(detail({ adminNotes: 'one and two' }));
        await settle();
      });

      it('keeps a move picked after the click when the new answer still allows it', async () => {
        const { open, type, pick, save, root, settle, $ } = await setup();
        await open();
        await type('#detail-notes', 'note');
        const first = await save();
        await pick('Closed');
        first.flush(detail({ adminNotes: 'note', updatedAt: '2026-11-23T12:00:00+00:00' }));
        await settle();

        expect(select(root).value).toBe('Closed');
        expect($<HTMLButtonElement>('button[type="submit"]').disabled).toBe(false);
        const second = await save();
        expect(second.request.body).toEqual({ expectedStatus: 'New', expectedUpdatedAt: '2026-11-23T12:00:00+00:00', status: 'Closed' });
        second.flush(detail({ status: 'Closed', adminNotes: 'note', allowedStatuses: ['New'] }));
        await settle();
      });

      it('puts a move back to the saved status when the new answer no longer allows it', async () => {
        const { open, pick, save, root, settle, $ } = await setup();
        await open();
        await pick('Booked');
        const first = await save();
        await pick('Contacted');
        first.flush(detail({ status: 'Booked', allowedStatuses: ['Quoted', 'Completed', 'Closed'] }));
        await settle();

        expect(select(root).value).toBe('Booked');
        expect($<HTMLButtonElement>('button[type="submit"]').disabled).toBe(true);
      });

      it('still brings the form back to the answer when nothing was edited during the save', async () => {
        const { open, type, save, root, settle, $ } = await setup();
        await open();
        await type('#detail-notes', '  padded  ');
        (await save()).flush(detail({ adminNotes: 'padded' }));
        await settle();

        expect($<HTMLTextAreaElement>('#detail-notes').value).toBe('padded');
        expect(select(root).value).toBe('New');
        expect($<HTMLButtonElement>('button[type="submit"]').disabled).toBe(true);
      });
    });

    it('sends nothing for a second click while the first save is out', async () => {
      const { open, type, http, root, settle } = await setup();
      await open();
      await type('#detail-notes', 'x');
      const form = root.querySelector('form')!;
      form.dispatchEvent(new Event('submit', { cancelable: true }));
      form.dispatchEvent(new Event('submit', { cancelable: true }));
      await settle();

      http.expectOne({ method: 'PATCH', url: URL('lan', '12345678') }).flush(detail({ adminNotes: 'x' }));
      await settle();
    });
  });

  describe('when the save is refused', () => {
    it('shows the API\'s sentence for a 409 with Reload, which loads the request again and drops the draft', async () => {
      const { open, pick, type, save, root, settle, http, $ } = await setup();
      await open();
      await pick('Closed');
      await type('#detail-notes', 'my draft');
      (await save()).flush(problem(409, { detail: 'This request changed since you opened it; reload it.' }), { status: 409, statusText: 'Conflict' });
      await settle();

      expect(root.querySelector('[role="alert"]')!.textContent).toContain('This request changed since you opened it; reload it.');
      const reload = root.querySelector<HTMLButtonElement>('[role="alert"] button')!;
      expect(reload.textContent).toBe('Reload this request');
      reload.click();
      await settle();
      http.expectOne(URL('lan', '12345678')).flush(detail({ status: 'Contacted', allowedStatuses: ['ConsultationScheduled', 'New', 'Closed'], adminNotes: 'theirs' }));
      await settle();

      expect(root.querySelector('[role="alert"]')!.textContent!.trim()).toBe('');
      expect($<HTMLTextAreaElement>('#detail-notes').value).toBe('theirs');
      expect($('.identity').textContent).toContain('Contacted');
    });

    it('shows a refused move\'s sentence and leaves the form as it was', async () => {
      const { open, pick, save, root, settle, $ } = await setup();
      await open();
      await pick('Closed');
      (await save()).flush(problem(409, { detail: 'A Completed request can\'t move to Closed.' }), { status: 409, statusText: 'Conflict' });
      await settle();

      expect(root.querySelector('[role="alert"]')!.textContent).toContain("A Completed request can't move to Closed.");
      expect($<HTMLSelectElement>('#detail-status').value).toBe('Closed');
    });

    it('puts the API\'s messages of a 400 on the field, marks it invalid and lists it in the summary; editing clears it', async () => {
      const { open, type, save, root, settle, $ } = await setup();
      await open();
      await type('#detail-notes', 'bad');
      (await save()).flush(problem(400, { errors: { adminNotes: ['Admin notes must be at most 4000 characters.'] } }), { status: 400, statusText: 'Bad Request' });
      await settle();

      expect($('#detail-notes').getAttribute('aria-invalid')).toBe('true');
      expect($('#detail-notes').getAttribute('aria-describedby')).toContain('adminNotes-error');
      expect($('#adminNotes-error').textContent).toContain('Error: Admin notes must be at most 4000 characters.');
      expect(root.querySelector('[role="alert"] .summary-title')!.textContent).toBe('1 problem to fix');
      expect(root.querySelector('[role="alert"] a')!.textContent).toBe('Admin notes: Admin notes must be at most 4000 characters.');

      await type('#detail-notes', 'better');
      expect($('#detail-notes').getAttribute('aria-invalid')).toBeNull();
      expect(root.querySelector('#adminNotes-error')).toBeNull();
    });

    it('says the request is gone for a 404 on save', async () => {
      const { open, type, save, root, settle } = await setup();
      await open();
      await type('#detail-notes', 'x');
      (await save()).flush(problem(404), { status: 404, statusText: 'Not Found' });
      await settle();

      expect(root.textContent).toContain('Request not found');
    });

    it('says it could not save when the server cannot be reached, and keeps the draft', async () => {
      const { open, type, save, root, settle, $ } = await setup();
      await open();
      await type('#detail-notes', 'keep me');
      (await save()).flush(problem(503), { status: 503, statusText: 'Unavailable' });
      await settle();

      expect(root.querySelector('[role="alert"]')!.textContent).toContain("can't reach its server");
      expect($<HTMLTextAreaElement>('#detail-notes').value).toBe('keep me');
      expect($<HTMLButtonElement>('button[type="submit"]').disabled).toBe(false);
    });
  });

  it('loads the other request when the address changes, and ignores the answer for the one it left', async () => {
    const { http, params$, settle, root } = await setup('lan', '11111111');
    const first = http.expectOne(URL('lan', '11111111'));
    params$.next(convertToParamMap({ site: 'car', requestNumber: '22222222' }));
    await settle();
    const second = http.expectOne(URL('car', '22222222'));

    first.flush(detail({ requestNumber: '11111111', name: 'Old Person' }));
    await settle();
    expect(root.querySelector('h1')).toBeNull();
    second.flush(detail({ site: 'car', requestNumber: '22222222', name: 'New Person' }));
    await settle();

    expect(root.querySelector('h1')!.textContent).toBe('New Person');
  });
});
