import { withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, Router, convertToParamMap, provideRouter } from '@angular/router';
import { provideSite } from '@aj/shared';
import { BehaviorSubject } from 'rxjs';
import { adminUnauthorizedInterceptor } from '../session/unauthorized.interceptor';
import { RefusalDetailPage } from './refusal-detail';
import { RefusalListMemory } from './refusal-filters';
import { ID, OTHER_ID, detailJson, problem } from './refusal-fixtures';

const turn = () => new Promise((resolve) => setTimeout(resolve, 0));
const URL = (site = 'lan', id = ID) => `/api/admin/${site}/offline-refusals/${id}`;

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
  const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
  const fixture = TestBed.createComponent(RefusalDetailPage);
  document.body.appendChild(fixture.nativeElement);
  await fixture.whenStable();
  const root = fixture.nativeElement as HTMLElement;
  const settle = async () => {
    await turn();
    await fixture.whenStable();
  };
  const open = async (body: object = detailJson(), url = URL(site, id)) => {
    http.expectOne(url).flush(body);
    await settle();
  };
  const $ = <T extends HTMLElement>(selector: string) => root.querySelector<T>(selector)!;
  const buttonWithText = (text: string) => [...root.querySelectorAll<HTMLButtonElement>('button')].find((b) => b.textContent!.trim() === text)!;
  const click = async (button: HTMLElement) => {
    button.click();
    await settle();
  };
  const facts = (panel: string) =>
    [...root.querySelectorAll(`${panel} .facts dt`)].map((dt) => `${dt.textContent!.trim()}: ${dt.nextElementSibling!.textContent!.trim()}`);
  return { fixture, root, http, params$, navigate, settle, open, $, buttonWithText, click, facts };
}

describe('RefusalDetailPage', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('shows who, when it was sent and refused, and why', async () => {
    const { open, root, facts } = await setup();
    await open();

    expect(root.querySelector('h1')!.textContent).toBe('Jane Smith');
    expect(root.textContent).toContain('Booking request');
    expect(root.textContent).toContain('Networking');
    expect(facts('[aria-labelledby="who-title"]')).toEqual([
      'Name: Jane Smith',
      'Email: jane@example.test',
      'Phone: (555) 123-4567',
      'Sent: Nov 20, 2026, 3:30 PM',
      'Refused: Nov 20, 2026, 5:10 PM',
    ]);
    const why = root.querySelector('[aria-labelledby="why-title"]')!.textContent!;
    expect(why).toContain('That time is no longer open.');
    expect(why).toContain('Pick another day.');
    expect(why).toContain('409');
    expect(why).toContain('date');
    expect(why).toContain('That day is closed.');
  });

  it('shows what they asked for in words, and a link to the quote the booking names', async () => {
    const { open, root, facts } = await setup();
    await open();

    expect(facts('[aria-labelledby="asked-title"]')).toEqual([
      'Quote number: 12345678',
      'What for: Site Survey',
      'Requested time: Nov 24, 2026, 9:00 AM Central Time',
      'Length: 120 minutes',
      'Notes: Side door',
    ]);
    const link = root.querySelector<HTMLAnchorElement>('[aria-labelledby="asked-title"] a')!;
    expect(link.getAttribute('href')).toBe('/quotes?site=lan&q=12345678');
  });

  it('has no quote link for a consultation, and says a car consultation in words', async () => {
    const { open, root, facts } = await setup('car');
    await open(
      detailJson({
        site: 'car',
        kind: 'consultation',
        body: { vehicle: { year: 2019, make: 'Ford', model: 'F-150' }, interestedServices: ['car-audio'], message: 'Two subs', customer: { name: 'x' } },
      }),
    );

    expect(facts('[aria-labelledby="asked-title"]')).toEqual(['Vehicle: 2019 Ford F-150', 'Services: Car audio', 'Message: Two subs']);
    expect(root.querySelector('[aria-labelledby="asked-title"] a')).toBeNull();
  });

  it('shows the whole request as it was sent, as text, inside a details element that starts closed', async () => {
    const { open, root } = await setup();
    await open(detailJson({ body: { notes: '<img src=x onerror=alert(1)>', honeypot: 'bot' } }));

    const details = root.querySelector('details')!;
    expect(details.open).toBe(false);
    expect(details.querySelector('summary')!.textContent).toBe('The request as it was sent');
    expect(details.querySelector('pre')!.textContent).toBe(JSON.stringify({ notes: '<img src=x onerror=alert(1)>', honeypot: 'bot' }, null, 2));
    expect(root.querySelector('img')).toBeNull();
  });

  it('shows a body that was not JSON as it was sent', async () => {
    const { open, root } = await setup();
    await open(detailJson({ body: '<b>not json {' }));

    expect(root.querySelector('details pre')!.textContent).toBe('<b>not json {');
    expect(root.querySelector('details b')).toBeNull();
  });

  it('says the request could not be read, with no details element, when the body is null', async () => {
    const { open, root } = await setup();
    await open(detailJson({ body: null }));

    expect(root.textContent).toContain('The request could not be read, so only the reason is kept.');
    expect(root.querySelector('details')).toBeNull();
    expect(root.querySelector('[aria-labelledby="asked-title"] .facts')).toBeNull();
    expect(root.querySelector('[aria-labelledby="why-title"]')!.textContent).toContain('That time is no longer open.');
  });

  it('shows a request it can read nothing in words from, without breaking', async () => {
    const { open, root } = await setup();
    await open(detailJson({ body: [1, 2] }));

    expect(root.querySelector('details pre')!.textContent).toBe(JSON.stringify([1, 2], null, 2));
    expect(root.querySelector('[aria-labelledby="asked-title"]')!.textContent).toContain('Nothing in it');
  });

  it('shows a detail with every nullable null and no errors', async () => {
    const { open, root, facts } = await setup();
    await open(detailJson({ name: null, email: null, phone: null, detail: null, errors: {}, idempotencyKey: null }));

    expect(root.querySelector('h1')!.textContent).toBe('No name given');
    expect(facts('[aria-labelledby="who-title"]').slice(0, 3)).toEqual(['Name: Not given', 'Email: Not given', 'Phone: Not given']);
    expect(root.querySelector('[aria-labelledby="why-title"] .errors')).toBeNull();
  });

  it('shows HTML in the name, title, detail and error as text', async () => {
    const { open, root } = await setup();
    await open(
      detailJson({
        name: '<img src=x onerror=alert(1)>',
        title: '<script>t</script>',
        detail: '<b>d</b>',
        errors: { '<i>path</i>': ['<u>message</u>'] },
      }),
    );

    for (const tag of ['img', 'script', 'b', 'i', 'u']) {
      expect(root.querySelector(tag)).toBeNull();
    }
    expect(root.textContent).toContain('<script>t</script>');
    expect(root.textContent).toContain('<u>message</u>');
  });

  describe('links', () => {
    it('links a plain email and phone', async () => {
      const { open, root } = await setup();
      await open();

      const hrefs = [...root.querySelectorAll('[aria-labelledby="who-title"] a')].map((a) => a.getAttribute('href'));
      expect(hrefs).toEqual(['mailto:jane@example.test', 'tel:5551234567']);
    });

    it('leaves an email with a header in it, and a phone that is not a number, as text', async () => {
      const { open, root } = await setup();
      await open(detailJson({ email: 'a@b.co?bcc=x@y.z', phone: 'call me' }));

      expect(root.querySelector('[aria-labelledby="who-title"] a')).toBeNull();
      expect(root.querySelector('[aria-labelledby="who-title"]')!.textContent).toContain('a@b.co?bcc=x@y.z');
      expect(root.querySelector('[aria-labelledby="who-title"]')!.textContent).toContain('call me');
    });
  });

  it('does not call for a site or id that cannot exist, and says there is no such request', async () => {
    const { root, http, settle } = await setup('main', ID);
    await settle();

    http.expectNone(() => true);
    expect(root.textContent).toContain('Request not found');
  });

  it('says there is no such request for a 404', async () => {
    const { http, root, settle } = await setup();
    http.expectOne(URL()).flush(problem(404), { status: 404, statusText: 'Not Found' });
    await settle();

    expect(root.textContent).toContain('Request not found');
    expect(root.querySelector('details')).toBeNull();
  });

  it('says it could not load, and Try again asks again', async () => {
    const { http, root, settle, $ } = await setup();
    http.expectOne(URL()).flush(problem(503), { status: 503, statusText: 'Unavailable' });
    await settle();

    expect(root.querySelector('[role="alert"]')!.textContent).toContain("can't reach its server");
    $<HTMLButtonElement>('[role="alert"] button').click();
    await settle();
    http.expectOne(URL()).flush(detailJson());
    await settle();

    expect(root.querySelector('h1')!.textContent).toBe('Jane Smith');
  });

  it('links back to the list with the site the admin had picked', async () => {
    const { open, root } = await setup();
    TestBed.inject(RefusalListMemory).params.set({ site: 'car' });
    await open();

    expect(root.querySelector('.back a')!.getAttribute('href')).toBe('/refused-requests?site=car');
  });

  it('loads the next request when the address changes to it', async () => {
    const { open, params$, http, root, settle } = await setup();
    await open();
    params$.next(convertToParamMap({ site: 'car', id: OTHER_ID }));
    await settle();
    http.expectOne(URL('car', OTHER_ID)).flush(detailJson({ site: 'car', id: OTHER_ID, name: 'Other' }));
    await settle();

    expect(root.querySelector('h1')!.textContent).toBe('Other');
  });

  describe('Mark as answered', () => {
    const answerFirst = /remove[s]? the request for good, with the customer's name, email and phone, so answer them first/i;

    it('asks first, says what it removes, and sends nothing until the admin says yes', async () => {
      const { open, root, buttonWithText, click, http } = await setup();
      await open();

      expect(root.textContent).toMatch(answerFirst);
      expect(root.textContent).not.toContain('Yes, remove it');
      await click(buttonWithText('Mark as answered'));

      expect(root.textContent).toContain('Yes, remove it');
      expect(root.textContent).toContain('Keep it');
      http.expectNone(() => true);
    });

    it('keeps the request when the admin keeps it', async () => {
      const { open, root, buttonWithText, click, http } = await setup();
      await open();
      await click(buttonWithText('Mark as answered'));
      await click(buttonWithText('Keep it'));

      expect(root.textContent).not.toContain('Yes, remove it');
      expect(buttonWithText('Mark as answered')).toBeDefined();
      http.expectNone(() => true);
    });

    it('deletes it, and goes back to the list with the filter, for a 204', async () => {
      const { open, buttonWithText, click, http, navigate, settle } = await setup();
      TestBed.inject(RefusalListMemory).params.set({ site: 'lan' });
      await open();
      await click(buttonWithText('Mark as answered'));
      await click(buttonWithText('Yes, remove it'));
      const request = http.expectOne(URL());
      expect(request.request.method).toBe('DELETE');
      request.flush(null, { status: 204, statusText: 'No Content' });
      await settle();

      expect(navigate).toHaveBeenCalledWith(['/refused-requests'], { queryParams: { site: 'lan' } });
    });

    it('counts a 404 as done: it is gone, which is what the admin wanted', async () => {
      const { open, buttonWithText, click, http, navigate, settle } = await setup();
      await open();
      await click(buttonWithText('Mark as answered'));
      await click(buttonWithText('Yes, remove it'));
      http.expectOne(URL()).flush(problem(404), { status: 404, statusText: 'Not Found' });
      await settle();

      expect(navigate).toHaveBeenCalledWith(['/refused-requests'], { queryParams: {} });
    });

    it('is busy while it runs and never sends twice', async () => {
      const { open, buttonWithText, click, http, settle, root } = await setup();
      await open();
      await click(buttonWithText('Mark as answered'));
      const yes = buttonWithText('Yes, remove it');
      yes.click();
      yes.click();
      await settle();

      expect(buttonWithText('Removing…').disabled).toBe(true);
      expect(buttonWithText('Keep it').disabled).toBe(true);
      expect(root.querySelector('[aria-busy="true"]')).not.toBeNull();
      http.expectOne(URL()).flush(null, { status: 204, statusText: 'No Content' });
      await settle();
    });

    it('says the status and keeps the page for a failure', async () => {
      const { open, root, buttonWithText, click, http, navigate, settle } = await setup();
      await open();
      await click(buttonWithText('Mark as answered'));
      await click(buttonWithText('Yes, remove it'));
      http.expectOne(URL()).flush(problem(500), { status: 500, statusText: 'Server Error' });
      await settle();

      expect(navigate).not.toHaveBeenCalled();
      expect(root.querySelector('h1')!.textContent).toBe('Jane Smith');
      expect(root.querySelector('[aria-labelledby="answered-title"] [role="alert"]')!.textContent).toContain('did not work');
      expect(buttonWithText('Mark as answered')).toBeDefined();
    });

    it('says the admin cannot reach its server, and keeps the page, when offline', async () => {
      const { open, root, buttonWithText, click, http, navigate, settle } = await setup();
      await open();
      await click(buttonWithText('Mark as answered'));
      await click(buttonWithText('Yes, remove it'));
      http.expectOne(URL()).flush(problem(503), { status: 503, statusText: 'Unavailable' });
      await settle();

      expect(navigate).not.toHaveBeenCalled();
      expect(root.querySelector('[aria-labelledby="answered-title"] [role="alert"]')!.textContent).toContain("can't reach its server");
    });

    it('does not navigate when the page was destroyed while the call was out', async () => {
      const { open, fixture, buttonWithText, click, http, navigate, settle } = await setup();
      await open();
      await click(buttonWithText('Mark as answered'));
      await click(buttonWithText('Yes, remove it'));
      const request = http.expectOne(URL());
      fixture.destroy();
      request.flush(null, { status: 204, statusText: 'No Content' });
      await settle();

      expect(navigate).not.toHaveBeenCalled();
    });

    it('does not navigate when the admin moved to another request while the call was out', async () => {
      const { open, params$, buttonWithText, click, http, navigate, settle } = await setup();
      await open();
      await click(buttonWithText('Mark as answered'));
      await click(buttonWithText('Yes, remove it'));
      const request = http.expectOne(URL());
      params$.next(convertToParamMap({ site: 'car', id: OTHER_ID }));
      await settle();
      request.flush(null, { status: 204, statusText: 'No Content' });
      await settle();
      http.expectOne(URL('car', OTHER_ID)).flush(detailJson({ site: 'car', id: OTHER_ID }));
      await settle();

      expect(navigate).not.toHaveBeenCalled();
    });
  });
});
