import { DOCUMENT, isPlatformBrowser } from '@angular/common';
import { DestroyRef, Injectable, PLATFORM_ID, inject } from '@angular/core';
import { NavigationEnd, Router } from '@angular/router';
import { SITE_KEY } from '../sites/site-key';
import { type BeaconEvent, MAX_BODY_BYTES, MAX_EVENTS, errorEvent, referrerOrigin, toPath, viewEvent, vitalEvent } from './beacon-events';
import { type Vitals, startVitals } from './vitals';

// The telemetry beacon of the public sites (the API side is POST /api/{site}/beacon, in docs/reference/telemetry.md): page views, web
// vitals and uncaught errors, with no cookie, no storage and no identifier. It sends the path (never the query or the
// fragment), the referrer's origin with the first view, the five web vitals, and error text cut to the API's limits.
//
// It runs only in the browser (nothing happens while a page is prerendered), never for the admin, and not at all when the
// browser says Global Privacy Control or Do Not Track. It queues events and sends them as one batch, by a keepalive `fetch`
// with `credentials: 'omit'`: at 20 events, when the page is hidden or leaves, and at most 10 seconds after the first queued
// event. It never uses `navigator.sendBeacon`, whose requests always carry the site's cookies (a visitor may hold a cookie of
// the public host from an earlier site), and the beacon promises none. A batch stays under the API's 16 KiB,
// because the API refuses a whole batch for one bad event or an oversized body, and the browser builds only events it accepts.
// It never retries, never logs, never shows anything and never throws into the page: a failure loses that batch, and
// no page depends on it (invariant 6).
const FLUSH_AFTER_MS = 10_000;
// {"events":[]} is 13 bytes, and a comma goes between events.
const ENVELOPE_BYTES = 13;
// A margin under the API's limit.
const MAX_BATCH_BYTES = MAX_BODY_BYTES - 256;
const MAX_ERRORS = 10;
// A browser lets the keepalive requests in flight hold at most 64 KiB of body in all, and refuses one past it. A batch is at
// most 16 KiB, so a page that sends a burst can pass it: that batch goes without keepalive (it still goes if the page stays).
const KEEPALIVE_LIMIT_BYTES = 64 * 1024;

function optedOut(): boolean {
  const nav = navigator as Navigator & { globalPrivacyControl?: boolean };
  const win = window as Window & { doNotTrack?: string };
  return nav.globalPrivacyControl === true || nav.doNotTrack === '1' || win.doNotTrack === '1';
}

const byteLength = (text: string) => new TextEncoder().encode(text).length;

@Injectable({ providedIn: 'root' })
export class Beacon {
  private readonly site = inject(SITE_KEY);
  private readonly router = inject(Router);
  private readonly doc = inject(DOCUMENT);
  private readonly browser = isPlatformBrowser(inject(PLATFORM_ID));
  private readonly destroyRef = inject(DestroyRef);

  private started = false;
  private queue: BeaconEvent[] = [];
  private queueBytes = 0;
  private timer: ReturnType<typeof setTimeout> | undefined;
  private path: string | null = null;
  // The path of the first completed navigation: the page the visitor loaded, which the web vitals are for.
  private landingPath: string | null = null;
  private lastViewPath: string | null = null;
  private firstView = true;
  private vitals: Vitals | undefined;
  private vitalsDone = false;
  private readonly errors = new Set<string>();
  // The body bytes of the keepalive requests not yet answered.
  private keepaliveBytes = 0;

  // Begins listening, once. Nothing here runs on the server, for the admin or for a visitor who opted out.
  start(): void {
    if (this.started || !this.browser || this.site === 'admin') {
      return;
    }
    try {
      if (optedOut()) {
        return;
      }
      this.started = true;
      this.path = toPath(window.location.pathname);
      this.vitals = startVitals();
      const navigations = this.router.events.subscribe((event) => {
        if (event instanceof NavigationEnd) {
          this.guard(() => this.onNavigated(event.urlAfterRedirects));
        }
      });
      const onVisibility = () => {
        if (this.doc.visibilityState === 'hidden') {
          this.guard(() => this.onLeaving());
        }
      };
      const onPageHide = () => this.guard(() => this.onLeaving());
      this.doc.addEventListener('visibilitychange', onVisibility);
      window.addEventListener('pagehide', onPageHide);
      // The application is the page's whole life, so this runs only when an application is torn down (a test's).
      this.destroyRef.onDestroy(() => {
        navigations.unsubscribe();
        this.doc.removeEventListener('visibilitychange', onVisibility);
        window.removeEventListener('pagehide', onPageHide);
        if (this.timer !== undefined) {
          clearTimeout(this.timer);
        }
        this.vitals?.collect();
      });
    } catch {
      // Telemetry never throws into the page.
    }
  }

  // An uncaught error, from the error handler: at most 10 different messages per page load.
  reportError(error: unknown): void {
    if (!this.started) {
      return;
    }
    this.guard(() => {
      if (this.path === null) {
        return;
      }
      const event = errorEvent(this.path, error);
      if (event?.type !== 'error' || this.errors.has(event.message) || this.errors.size >= MAX_ERRORS) {
        return;
      }
      this.errors.add(event.message);
      this.add(event);
    });
  }

  // Everything the beacon does after start goes through here: a failure is swallowed, never handed to the error handler
  // (which would report it, and fail again).
  private guard(action: () => void): void {
    try {
      action();
    } catch {
      // Telemetry never throws into the page.
    }
  }

  private onNavigated(url: string): void {
    const path = toPath(url);
    if (path === null) {
      return;
    }
    this.path = path;
    this.landingPath ??= path;
    // A change of the query or the fragment alone is the same page.
    if (path === this.lastViewPath) {
      return;
    }
    this.lastViewPath = path;
    const referrer = this.firstView ? referrerOrigin(this.doc.referrer) : undefined;
    this.firstView = false;
    this.add(viewEvent(path, referrer));
  }

  // The page is hidden or going away: the web vitals are final (once per page load, for the path the page was loaded
  // at), and what is queued goes now.
  private onLeaving(): void {
    if (!this.vitalsDone) {
      this.vitalsDone = true;
      const path = this.landingPath ?? this.path;
      for (const reading of this.vitals?.collect() ?? []) {
        if (path !== null) {
          this.add(vitalEvent(path, reading.metric, reading.value));
        }
      }
    }
    this.flush();
  }

  private add(event: BeaconEvent | null): void {
    if (event === null) {
      return;
    }
    const bytes = byteLength(JSON.stringify(event));
    if (ENVELOPE_BYTES + bytes > MAX_BATCH_BYTES) {
      return;
    }
    // One more event must not take the batch over the limit: send what is queued first.
    if (this.queue.length > 0 && ENVELOPE_BYTES + this.queueBytes + 1 + bytes > MAX_BATCH_BYTES) {
      this.flush();
    }
    this.queueBytes += this.queue.length > 0 ? bytes + 1 : bytes;
    this.queue.push(event);
    if (this.queue.length >= MAX_EVENTS) {
      this.flush();
    } else {
      this.timer ??= setTimeout(() => this.guard(() => this.flush()), FLUSH_AFTER_MS);
    }
  }

  private flush(): void {
    if (this.timer !== undefined) {
      clearTimeout(this.timer);
      this.timer = undefined;
    }
    const events = this.queue;
    this.queue = [];
    this.queueBytes = 0;
    if (events.length > 0) {
      this.send(JSON.stringify({ events }));
    }
  }

  private send(body: string): void {
    const url = `/api/${this.site}/beacon`;
    try {
      if (typeof fetch !== 'function') {
        return;
      }
      const bytes = byteLength(body);
      const keepalive = this.keepaliveBytes + bytes <= KEEPALIVE_LIMIT_BYTES;
      // The answer is never read, and a failure is dropped: the batch is lost, not retried.
      const request = fetch(url, { method: 'POST', body, keepalive, credentials: 'omit', headers: { 'Content-Type': 'text/plain;charset=UTF-8' } });
      if (keepalive) {
        // Counted only once fetch took the call (a throw leaves nothing to free), and freed when it is answered or fails.
        this.keepaliveBytes += bytes;
        const settled = () => {
          this.keepaliveBytes -= bytes;
        };
        request.then(settled, settled);
      } else {
        request.catch(() => undefined);
      }
    } catch {
      // Telemetry never throws into the page.
    }
  }
}
