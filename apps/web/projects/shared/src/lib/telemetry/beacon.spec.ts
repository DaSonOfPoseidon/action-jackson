import { Component, ErrorHandler, PLATFORM_ID } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, type Routes, provideRouter } from '@angular/router';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { SITE_KEY } from '../sites/site-key';
import type { SiteKey } from '../sites/site-registry';
import { Beacon } from './beacon';
import { provideTelemetry } from './telemetry';

@Component({ selector: 'aj-test-page', template: '' })
class TestPage {}

const routes: Routes = [{ path: '**', component: TestPage }];

// What the browser was asked to send, as parsed bodies.
let sent: { url: string; body: { events: Record<string, unknown>[] }; via: 'beacon' | 'fetch' }[] = [];
let sendBeacon: ReturnType<typeof vi.fn>;
let fetchMock: ReturnType<typeof vi.fn>;

const hidden = () => {
  Object.defineProperty(document, 'visibilityState', { value: 'hidden', configurable: true });
  document.dispatchEvent(new Event('visibilitychange'));
};
const visible = () => {
  Object.defineProperty(document, 'visibilityState', { value: 'visible', configurable: true });
  document.dispatchEvent(new Event('visibilitychange'));
};
const types = () => sent.flatMap((s) => s.body.events.map((e) => e['type']));

async function setup(options: { platform?: 'browser' | 'server'; site?: SiteKey } = {}) {
  TestBed.configureTestingModule({
    providers: [
      provideRouter(routes),
      provideTelemetry(),
      { provide: SITE_KEY, useValue: options.site ?? 'lan' },
      { provide: PLATFORM_ID, useValue: options.platform ?? 'browser' },
    ],
  });
  const router = TestBed.inject(Router);
  TestBed.inject(Beacon);
  return { router, go: (url: string) => router.navigateByUrl(url) };
}

function setNavigator(values: Record<string, unknown>) {
  for (const [key, value] of Object.entries(values)) {
    Object.defineProperty(navigator, key, { value, configurable: true, writable: true });
  }
}

describe('Beacon', () => {
  beforeEach(() => {
    sent = [];
    vi.useFakeTimers();
    sendBeacon = vi.fn((url: string, body: string) => {
      sent.push({ url, body: JSON.parse(body), via: 'beacon' });
      return true;
    });
    fetchMock = vi.fn((url: string, init: { body: string }) => {
      sent.push({ url, body: JSON.parse(init.body), via: 'fetch' });
      return Promise.resolve(new Response(null, { status: 204 }));
    });
    setNavigator({ sendBeacon, globalPrivacyControl: undefined, doNotTrack: null });
    vi.stubGlobal('fetch', fetchMock);
    vi.stubGlobal('PerformanceObserver', undefined);
    vi.spyOn(performance, 'getEntriesByType').mockImplementation(() => []);
    Object.defineProperty(document, 'referrer', { value: '', configurable: true });
    visible();
  });

  afterEach(() => {
    vi.useRealTimers();
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
    setNavigator({ sendBeacon: undefined });
  });

  describe('page views', () => {
    it('sends the first view with the referrer origin only, at most 10 seconds after it', async () => {
      Object.defineProperty(document, 'referrer', { value: 'https://www.google.com/search?q=private', configurable: true });
      const { go } = await setup();
      await go('/about?token=abc#team');
      expect(sendBeacon).not.toHaveBeenCalled();
      vi.advanceTimersByTime(10_000);
      expect(sendBeacon).toHaveBeenCalledTimes(1);
      expect(sent[0]).toEqual({
        url: '/api/lan/beacon',
        via: 'beacon',
        body: { events: [{ type: 'view', path: '/about', referrer: 'https://www.google.com' }] },
      });
    });

    it('posts to the beacon of its own site', async () => {
      const { go } = await setup({ site: 'car' });
      await go('/');
      vi.advanceTimersByTime(10_000);
      expect(sent[0]?.url).toBe('/api/car/beacon');
    });

    it('sends the referrer with the first view only, and each later navigation is a view with a path alone', async () => {
      Object.defineProperty(document, 'referrer', { value: 'https://example.test/x', configurable: true });
      const { go } = await setup();
      await go('/');
      await go('/about');
      await go('/services/cameras/');
      vi.advanceTimersByTime(10_000);
      expect(sent[0]?.body.events).toEqual([
        { type: 'view', path: '/', referrer: 'https://example.test' },
        { type: 'view', path: '/about' },
        { type: 'view', path: '/services/cameras' },
      ]);
    });

    it('counts a navigation that only changes the fragment or the query once', async () => {
      const { go } = await setup();
      await go('/quote');
      await go('/quote#price');
      await go('/quote?x=1');
      vi.advanceTimersByTime(10_000);
      expect(types()).toEqual(['view']);
    });

    it('sends nothing more when nothing happened', async () => {
      await setup();
      vi.advanceTimersByTime(60_000);
      expect(sendBeacon).not.toHaveBeenCalled();
    });
  });

  describe('when it flushes', () => {
    it('sends at once at 20 events, and the 21st waits for the next send (two sends)', async () => {
      const { go } = await setup();
      for (let i = 1; i <= 20; i++) {
        await go(`/p${i}`);
      }
      expect(sendBeacon).toHaveBeenCalledTimes(1);
      expect(sent[0]?.body.events).toHaveLength(20);
      await go('/p21');
      expect(sendBeacon).toHaveBeenCalledTimes(1);
      vi.advanceTimersByTime(10_000);
      expect(sendBeacon).toHaveBeenCalledTimes(2);
      expect(sent[1]?.body.events).toHaveLength(1);
    });

    it('sends when the page becomes hidden', async () => {
      const { go } = await setup();
      await go('/');
      hidden();
      expect(sendBeacon).toHaveBeenCalledTimes(1);
      vi.advanceTimersByTime(60_000);
      expect(sendBeacon).toHaveBeenCalledTimes(1);
    });

    it('does not send when the page becomes visible', async () => {
      const { go } = await setup();
      await go('/');
      visible();
      expect(sendBeacon).not.toHaveBeenCalled();
    });

    it('sends on pagehide', async () => {
      const { go } = await setup();
      await go('/');
      window.dispatchEvent(new Event('pagehide'));
      expect(sendBeacon).toHaveBeenCalledTimes(1);
    });
  });

  describe('how it sends', () => {
    it('falls back to a keepalive fetch, without credentials, when there is no sendBeacon', async () => {
      setNavigator({ sendBeacon: undefined });
      const { go } = await setup();
      await go('/');
      hidden();
      expect(fetchMock).toHaveBeenCalledTimes(1);
      const [url, init] = fetchMock.mock.calls[0] as [string, RequestInit];
      expect(url).toBe('/api/lan/beacon');
      expect(init).toMatchObject({ method: 'POST', keepalive: true, credentials: 'omit' });
      expect(sent[0]?.via).toBe('fetch');
    });

    it('falls back to fetch when sendBeacon refuses the data', async () => {
      sendBeacon.mockReturnValue(false);
      const { go } = await setup();
      await go('/');
      hidden();
      expect(sendBeacon).toHaveBeenCalledTimes(1);
      expect(fetchMock).toHaveBeenCalledTimes(1);
    });

    it('never retries, never logs and never throws, whatever fails', async () => {
      const log = vi.spyOn(console, 'error').mockImplementation(() => undefined);
      const warn = vi.spyOn(console, 'warn').mockImplementation(() => undefined);
      sendBeacon.mockImplementation(() => {
        throw new Error('beacon failed');
      });
      fetchMock.mockImplementation(() => Promise.reject(new Error('offline')));
      const { go } = await setup();
      await go('/');
      expect(() => hidden()).not.toThrow();
      await vi.advanceTimersByTimeAsync(120_000);
      expect(sendBeacon).toHaveBeenCalledTimes(1);
      expect(fetchMock).toHaveBeenCalledTimes(0);
      expect(log).not.toHaveBeenCalled();
      expect(warn).not.toHaveBeenCalled();
    });

    it('swallows a failed fetch fallback', async () => {
      setNavigator({ sendBeacon: undefined });
      fetchMock.mockImplementation(() => Promise.reject(new Error('offline')));
      const { go } = await setup();
      await go('/');
      hidden();
      // A rejection nobody catches would fail the whole run (vitest reports it as an unhandled error).
      await vi.advanceTimersByTimeAsync(1000);
      expect(fetchMock).toHaveBeenCalledTimes(1);
    });

    it('keeps every body under the API limit of 16 KiB, by sending more often', async () => {
      const { go } = await setup();
      await go('/');
      const handler = TestBed.inject(ErrorHandler);
      vi.spyOn(console, 'error').mockImplementation(() => undefined);
      for (let i = 0; i < 10; i++) {
        const error = new Error(`failure ${i}`);
        // The widest text the API allows: 3 bytes a character in UTF-8.
        error.stack = '€'.repeat(4000);
        handler.handleError(error);
      }
      hidden();
      for (const item of sent) {
        expect(new TextEncoder().encode(JSON.stringify(item.body)).length).toBeLessThanOrEqual(16 * 1024);
        expect(item.body.events.length).toBeLessThanOrEqual(20);
      }
      expect(sent.length).toBeGreaterThan(1);
      expect(types().filter((t) => t === 'error')).toHaveLength(10);
      expect(types().filter((t) => t === 'view')).toHaveLength(1);
    });
  });

  describe('when it sends nothing', () => {
    it('during prerender: no listener, no timer, no call', async () => {
      const { go } = await setup({ platform: 'server' });
      await go('/about');
      hidden();
      window.dispatchEvent(new Event('pagehide'));
      vi.spyOn(console, 'error').mockImplementation(() => undefined);
      TestBed.inject(ErrorHandler).handleError(new Error('server side'));
      vi.advanceTimersByTime(60_000);
      expect(sendBeacon).not.toHaveBeenCalled();
      expect(fetchMock).not.toHaveBeenCalled();
    });

    it('for the admin app', async () => {
      const { go } = await setup({ site: 'admin' });
      await go('/');
      hidden();
      expect(sendBeacon).not.toHaveBeenCalled();
    });

    it('when the browser says Global Privacy Control', async () => {
      setNavigator({ globalPrivacyControl: true });
      const { go } = await setup();
      await go('/');
      hidden();
      vi.advanceTimersByTime(60_000);
      expect(sendBeacon).not.toHaveBeenCalled();
      expect(fetchMock).not.toHaveBeenCalled();
    });

    it('when the browser says Do Not Track', async () => {
      setNavigator({ doNotTrack: '1' });
      const { go } = await setup();
      await go('/');
      hidden();
      expect(sendBeacon).not.toHaveBeenCalled();
    });

    it('sends when Do Not Track is off ("0") and GPC is false', async () => {
      setNavigator({ doNotTrack: '0', globalPrivacyControl: false });
      const { go } = await setup();
      await go('/');
      hidden();
      expect(sendBeacon).toHaveBeenCalledTimes(1);
    });
  });

  describe('errors', () => {
    it('keeps the console handler, and queues the error for the page it happened on', async () => {
      const log = vi.spyOn(console, 'error').mockImplementation(() => undefined);
      const { go } = await setup();
      await go('/services/cameras');
      TestBed.inject(ErrorHandler).handleError(new RangeError('too far'));
      expect(log).toHaveBeenCalled();
      hidden();
      const error = sent.flatMap((s) => s.body.events).find((e) => e['type'] === 'error');
      expect(error).toMatchObject({ type: 'error', path: '/services/cameras', name: 'RangeError', message: 'too far' });
      expect(String(error?.['stack'])).toContain('too far');
    });

    it('sends the same message once, not 50 times', async () => {
      vi.spyOn(console, 'error').mockImplementation(() => undefined);
      const { go } = await setup();
      await go('/');
      const handler = TestBed.inject(ErrorHandler);
      for (let i = 0; i < 50; i++) {
        handler.handleError(new Error('same'));
      }
      hidden();
      expect(types().filter((t) => t === 'error')).toHaveLength(1);
    });

    it('sends at most 10 different errors per page load', async () => {
      const log = vi.spyOn(console, 'error').mockImplementation(() => undefined);
      const { go } = await setup();
      await go('/');
      const handler = TestBed.inject(ErrorHandler);
      for (let i = 0; i < 30; i++) {
        handler.handleError(new Error(`error ${i}`));
      }
      hidden();
      expect(types().filter((t) => t === 'error')).toHaveLength(10);
      // The console still got all of them.
      expect(log).toHaveBeenCalledTimes(30);
    });

    it('does not loop when the beacon itself throws: the error is swallowed, not handed back to the handler', async () => {
      const log = vi.spyOn(console, 'error').mockImplementation(() => undefined);
      const { go } = await setup();
      await go('/');
      const beacon = TestBed.inject(Beacon);
      const handler = TestBed.inject(ErrorHandler);
      vi.spyOn(beacon, 'reportError').mockImplementation(() => {
        throw new Error('beacon broke');
      });
      expect(() => handler.handleError(new Error('first'))).not.toThrow();
      expect(log).toHaveBeenCalledTimes(1);
    });

    it('does not send an error when opted out', async () => {
      vi.spyOn(console, 'error').mockImplementation(() => undefined);
      setNavigator({ globalPrivacyControl: true });
      await setup();
      TestBed.inject(ErrorHandler).handleError(new Error('x'));
      hidden();
      expect(sendBeacon).not.toHaveBeenCalled();
    });
  });

  describe('web vitals', () => {
    let observers: { type: string; deliver(entries: object[]): void }[] = [];

    beforeEach(() => {
      observers = [];
      vi.stubGlobal(
        'PerformanceObserver',
        class {
          static supportedEntryTypes = ['paint', 'largest-contentful-paint'];
          private type = '';
          constructor(private readonly callback: (list: { getEntries(): object[] }) => void) {}
          observe(options: { type: string }) {
            this.type = options.type;
            observers.push({ type: options.type, deliver: (entries) => this.callback({ getEntries: () => entries }) });
          }
          disconnect() {}
          takeRecords() {
            return [];
          }
        },
      );
      vi.spyOn(performance, 'getEntriesByType').mockImplementation(
        (type: string) => (type === 'navigation' ? ([{ responseStart: 90 }] as unknown as PerformanceEntryList) : []),
      );
    });

    it('reports once, at the first hidden, for the path the page was loaded at', async () => {
      const { go } = await setup();
      await go('/services/cameras');
      observers.find((o) => o.type === 'paint')?.deliver([{ name: 'first-contentful-paint', startTime: 150 }]);
      observers.find((o) => o.type === 'largest-contentful-paint')?.deliver([{ startTime: 800 }]);
      await go('/about');
      hidden();
      const vitals = sent.flatMap((s) => s.body.events).filter((e) => e['type'] === 'vital');
      expect(vitals).toEqual([
        { type: 'vital', path: '/services/cameras', metric: 'FCP', value: 150 },
        { type: 'vital', path: '/services/cameras', metric: 'LCP', value: 800 },
        { type: 'vital', path: '/services/cameras', metric: 'TTFB', value: 90 },
      ]);
      visible();
      hidden();
      window.dispatchEvent(new Event('pagehide'));
      expect(sent.flatMap((s) => s.body.events).filter((e) => e['type'] === 'vital')).toHaveLength(3);
    });

    it('reports on pagehide when the page is never seen hidden', async () => {
      const { go } = await setup();
      await go('/');
      window.dispatchEvent(new Event('pagehide'));
      expect(types()).toContain('vital');
    });

    it('sends no vital for an entry type the browser does not support', async () => {
      const { go } = await setup();
      await go('/');
      hidden();
      const metrics = sent.flatMap((s) => s.body.events).filter((e) => e['type'] === 'vital').map((e) => e['metric']);
      expect(metrics).toEqual(['TTFB']);
    });
  });
});
