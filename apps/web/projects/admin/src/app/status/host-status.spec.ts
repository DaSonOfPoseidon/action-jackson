import { withInterceptors } from '@angular/common/http';
import { HttpTestingController, type TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { provideSite } from '@aj/shared';
import { adminUnauthorizedInterceptor } from '../session/unauthorized.interceptor';
import { problem } from '../telemetry/telemetry-fixtures';
import { HostStatusPanel } from './host-status';
import { hostStatus } from './host-status-fixtures';
import { parseHostStatus } from './host-status-models';

const turn = () => new Promise((resolve) => setTimeout(resolve, 0));
const STATUS = (r: { url: string }) => r.url === '/api/admin/status';
const HEALTHZ = (r: { url: string }) => r.url === '/healthz';

async function setup() {
  TestBed.configureTestingModule({
    providers: [provideSite('admin', withInterceptors([adminUnauthorizedInterceptor])), provideHttpClientTesting(), provideRouter([])],
  });
  const http = TestBed.inject(HttpTestingController);
  const fixture = TestBed.createComponent(HostStatusPanel);
  document.body.appendChild(fixture.nativeElement);
  await fixture.whenStable();
  const root = fixture.nativeElement as HTMLElement;
  const settle = async () => {
    await turn();
    await fixture.whenStable();
  };
  // Answers both calls the panel makes when it opens (or when Check again is pressed).
  const answer = async (status: object | { fail: number }, edge: object | { fail: number } = { status: 'ok' }) => {
    const reply = (request: TestRequest, body: object | { fail: number }) => {
      if ('fail' in body) {
        request.flush(problem(body.fail), { status: body.fail, statusText: 'Failed' });
      } else {
        request.flush(body);
      }
    };
    reply(http.expectOne(STATUS), status);
    reply(http.expectOne(HEALTHZ), edge);
    await settle();
  };
  const check = (name: string) => root.querySelector(`[data-check="${name}"]`)!.textContent!.replace(/\s+/g, ' ').trim();
  const notices = () => [...root.querySelectorAll('.notice')].map((n) => n.textContent!.replace(/\s+/g, ' ').trim());
  return { fixture, root, http, settle, answer, check, notices };
}

describe('HostStatusPanel', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('asks the API for its status and the edge for its health, and says it is checking until both answer', async () => {
    const { root, answer, check } = await setup();

    expect(root.textContent).toContain('Checking the host…');
    expect(check('pc')).toBe('Checking…');
    expect(check('edge')).toBe('Checking…');
    await answer(hostStatus());

    expect(root.textContent).not.toContain('Checking the host…');
  });

  it('shows a well host: the PC, the database and the edge up, nothing in the outbox', async () => {
    const { answer, check, notices } = await setup();

    await answer(hostStatus({ outbox: { pending: 0, failed: 0, oldestPendingAt: null } }));

    expect(check('pc')).toBe('✓Up');
    expect(check('db')).toBe('✓Up');
    expect(check('edge')).toBe('✓Up');
    expect(check('outbox')).toBe('0 waiting, 0 failed');
    expect(check('smtp')).toBe('SMTP is set.');
    expect(notices()).toEqual([]);
  });

  it('says the PC is not answering and still shows the edge as up, with the rest unknown', async () => {
    const { answer, check, notices } = await setup();

    await answer({ fail: 503 }, { status: 'ok' });

    expect(check('pc')).toBe('Not answering');
    expect(check('edge')).toBe('✓Up');
    expect(check('db')).toBe("Unknown: the PC's status could not be read.");
    expect(check('outbox')).toBe("Unknown: the PC's status could not be read.");
    expect(check('smtp')).toBe("Unknown: the PC's status could not be read.");
    expect(notices()).toEqual(['The PC is not answering, so the API, the database and the email outbox cannot be checked.']);
  });

  it('says the PC answered with an error, which is not "not answering"', async () => {
    const { answer, check, notices } = await setup();

    await answer({ fail: 500 });

    expect(check('pc')).toBe('Answered with an error');
    expect(check('db')).toBe("Unknown: the PC's status could not be read.");
    // The sign-in check reads the database on every request, so a 5xx here is most likely an outage that the status handler never got
    // to report: the page says that, as a likelihood it cannot confirm.
    expect(notices()).toEqual([
      'The PC answered with a server error before it could read its status. Signing in is checked against the database on every request, so the usual cause is a database that is not answering, but this page cannot tell. Check again in a moment.',
    ]);
  });

  it('says the same for any 5xx but the 503 (which is "not answering")', async () => {
    const { answer, check, notices } = await setup();

    await answer({ fail: 502 });

    expect(check('pc')).toBe('Answered with an error');
    expect(notices()[0]).toContain('server error');
  });

  it('keeps the plain wording for an error that is not a 5xx (a 429 or a body it cannot read)', async () => {
    const { answer, check, notices } = await setup();

    await answer({ fail: 429 });

    expect(check('pc')).toBe('Answered with an error');
    expect(notices()).toEqual(['The PC answered, but its status could not be read. Check again in a moment.']);
  });

  it('says the edge did not answer when its health check fails or says something else', async () => {
    const first = await setup();
    await first.answer(hostStatus(), { fail: 503 });
    expect(first.check('edge')).toBe('Not answering');
    expect(first.notices()).toEqual(['The Pi (the edge) did not answer its health check.']);
  });

  it('does not take any 200 for a well edge', async () => {
    const { answer, check } = await setup();

    await answer(hostStatus(), { status: 'degraded' });

    expect(check('edge')).toBe('Not answering');
  });

  it('says the database is not answering when the API says so, and shows no outbox', async () => {
    const { answer, check, notices } = await setup();

    await answer(hostStatus({ db: 'down', outbox: null }));

    expect(check('pc')).toBe('✓Up');
    expect(check('db')).toBe('Not answering');
    expect(check('outbox')).toBe("Unknown: the PC's status could not be read.");
    expect(notices()).toEqual(['The database is not answering.']);
  });

  it('counts what waits and what failed, and says when the longest waiting email was queued, in Chicago time', async () => {
    const { answer, check } = await setup();

    await answer(hostStatus({ outbox: { pending: 3, failed: 1, oldestPendingAt: '2026-11-29T18:30:00+00:00' } }));

    expect(check('outbox')).toContain('3 waiting, 1 failed');
    expect(check('outbox')).toContain('The longest waiting was queued Sun, Nov 29, 2026, 12:30 PM (Chicago time).');
  });

  it('says failed email in words, with the pointer to issue 15 when SMTP is not set', async () => {
    const { answer, notices } = await setup();

    await answer(hostStatus({ smtpConfigured: false, outbox: { pending: 0, failed: 2, oldestPendingAt: null } }));

    expect(notices()).toEqual(['2 emails have failed to send and will not be tried again. SMTP is not set (issue #15), so no email is delivered.']);
  });

  it('says failed email without the pointer when SMTP is set, and one email in the singular', async () => {
    const { answer, notices } = await setup();

    await answer(hostStatus({ smtpConfigured: true, outbox: { pending: 0, failed: 1, oldestPendingAt: null } }));

    expect(notices()).toEqual(['1 email has failed to send and will not be tried again.']);
  });

  it('never says email is being sent when SMTP is not set: it says it waits and none is sent', async () => {
    const { root, answer, check, notices } = await setup();

    await answer(hostStatus({ smtpConfigured: false, outbox: { pending: 4, failed: 0, oldestPendingAt: '2026-11-29T18:30:00+00:00' } }));

    expect(check('smtp')).toBe('SMTP is not set (issue #15): queued email waits and none is sent.');
    expect(notices()).toEqual(['4 queued emails wait and none is sent, because SMTP is not set (issue #15).']);
    expect(root.textContent).not.toMatch(/being sent|are sent|is sending/i);
  });

  it('makes no claim about waiting email when SMTP is set beyond its count', async () => {
    const { answer, notices } = await setup();

    await answer(hostStatus({ smtpConfigured: true, outbox: { pending: 4, failed: 0, oldestPendingAt: '2026-11-29T18:30:00+00:00' } }));

    expect(notices()).toEqual([]);
  });

  it('checks again from the button, which waits while a check is out', async () => {
    const { root, settle, answer, check } = await setup();
    await answer(hostStatus());
    const button = [...root.querySelectorAll('button')].find((b) => b.textContent!.trim() === 'Check again')!;
    expect(button.disabled).toBe(false);

    button.click();
    await settle();
    expect(button.disabled).toBe(true);
    expect(check('pc')).toBe('Checking…');
    await answer(hostStatus({ outbox: { pending: 9, failed: 0, oldestPendingAt: null } }));

    expect(button.disabled).toBe(false);
    expect(check('outbox')).toBe('9 waiting, 0 failed');
  });
});

describe('parseHostStatus', () => {
  it('reads an answer, with or without an outbox', () => {
    expect(parseHostStatus(hostStatus())).toEqual(hostStatus());
    expect(parseHostStatus(hostStatus({ db: 'down', outbox: null }))).toEqual(hostStatus({ db: 'down', outbox: null }));
  });

  it.each([
    ['not an object', 'x'],
    ['a db that is neither ok nor down', { ...hostStatus(), db: 'maybe' }],
    ['no smtpConfigured', { ...hostStatus(), smtpConfigured: undefined }],
    ['no serverTime', { ...hostStatus(), serverTime: undefined }],
    ['no outbox at all', { db: 'ok', smtpConfigured: true, serverTime: 'x' }],
    ['a negative pending count', { ...hostStatus(), outbox: { pending: -1, failed: 0, oldestPendingAt: null } }],
    ['an oldest pending that is not text', { ...hostStatus(), outbox: { pending: 1, failed: 0, oldestPendingAt: 5 } }],
  ])('refuses %s', (_name, body) => {
    expect(parseHostStatus(body)).toBeNull();
  });
});
