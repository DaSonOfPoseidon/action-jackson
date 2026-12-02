import type { Metric } from './beacon-events';

// The web vitals, hand-rolled on PerformanceObserver (no `web-vitals` package: the shared library's only runtime
// dependencies are Angular, rxjs and tslib). They follow the definitions of the web-vitals library:
//   FCP   the `first-contentful-paint` paint entry.
//   LCP   the last `largest-contentful-paint` entry before the first input (a key press or a click) or the page being hidden.
//   CLS   the worst "session window" of layout shifts without recent input: a window starts at a shift, takes the next
//         shifts while each is under 1 s after the one before and the window is under 5 s long, and its value is the sum.
//   INP   the slow interactions: `event` entries from 40 ms, grouped by interaction id (an interaction's own entries share
//         one, and count once, as their longest). SIMPLIFIED p98: the 10 longest interactions are kept, and the one
//         at index min(kept - 1, floor(interactions / 50)) counted from the longest is the value, so a page with fewer
//         than 50 interactions reports its worst one, with 50 to 99 its second worst, and so on.
//   TTFB  the navigation entry's `responseStart`.
// A metric whose entry type the browser does not support is simply not reported, and so is one with no entry (no
// paint, no interaction). CLS is 0 when layout shifts are observable and none happened.
export interface VitalReading {
  readonly metric: Metric;
  readonly value: number;
}

export interface Vitals {
  // The readings so far, once: the first call stops the observers and returns them, every later call returns nothing
  // (a metric is reported once per page load).
  collect(): VitalReading[];
}

interface Entry {
  readonly name?: string;
  readonly startTime: number;
  readonly duration?: number;
  readonly interactionId?: number;
  readonly hadRecentInput?: boolean;
  readonly value?: number;
}

const INP_THRESHOLD_MS = 40;
const INP_KEPT = 10;
const INP_PER_STEP = 50;
const SHIFT_GAP_MS = 1000;
const SHIFT_WINDOW_MS = 5000;
const INTERACTION_IDS_KEPT = 10_000;

export function startVitals(): Vitals {
  let fcp: number | undefined;
  let lcp: number | undefined;
  let lcpClosed = false;
  let cls = 0;
  let shiftsObserved = false;
  let windowValue = 0;
  let windowFirst = 0;
  let windowLast = 0;
  let windowOpen = false;
  const longest: { id: number; duration: number }[] = [];
  const seen = new Set<number>();
  let done = false;

  const observers: { type: string; observer: PerformanceObserver }[] = [];
  // The first input ends the LCP, but an entry the browser queued before it (its callback has not run yet) still
  // counts: take what is queued first, then close.
  const closeLcp = () => {
    if (lcpClosed) {
      return;
    }
    try {
      const lcpObserver = observers.find((item) => item.type === 'largest-contentful-paint');
      for (const entry of (lcpObserver?.observer.takeRecords() ?? []) as unknown as Entry[]) {
        onLcp(entry);
      }
    } catch {
      // Telemetry never throws into the page.
    }
    lcpClosed = true;
  };

  const onPaint = (entry: Entry) => {
    if (entry.name === 'first-contentful-paint') {
      fcp = entry.startTime;
    }
  };
  const onLcp = (entry: Entry) => {
    if (!lcpClosed) {
      lcp = entry.startTime;
    }
  };
  const onShift = (entry: Entry) => {
    if (entry.hadRecentInput || typeof entry.value !== 'number') {
      return;
    }
    if (windowOpen && entry.startTime - windowLast < SHIFT_GAP_MS && entry.startTime - windowFirst < SHIFT_WINDOW_MS) {
      windowValue += entry.value;
    } else {
      windowValue = entry.value;
      windowFirst = entry.startTime;
      windowOpen = true;
    }
    windowLast = entry.startTime;
    cls = Math.max(cls, windowValue);
  };
  const onEvent = (entry: Entry) => {
    const id = entry.interactionId ?? 0;
    const duration = entry.duration ?? 0;
    if (id <= 0 || duration < INP_THRESHOLD_MS) {
      return;
    }
    if (!seen.has(id) && seen.size < INTERACTION_IDS_KEPT) {
      seen.add(id);
    }
    const known = longest.find((item) => item.id === id);
    if (known) {
      known.duration = Math.max(known.duration, duration);
    } else {
      longest.push({ id, duration });
    }
    longest.sort((a, b) => b.duration - a.duration);
    longest.length = Math.min(longest.length, INP_KEPT);
  };

  const handlers: Record<string, (entry: Entry) => void> = {
    paint: onPaint,
    'largest-contentful-paint': onLcp,
    'layout-shift': onShift,
    event: onEvent,
  };

  const observe = (type: string, extra: object = {}) => {
    try {
      const supportedTypes = PerformanceObserver.supportedEntryTypes;
      if (!supportedTypes?.includes(type)) {
        return;
      }
      const handle = handlers[type];
      if (!handle) {
        return;
      }
      const observer = new PerformanceObserver((list) => {
        try {
          for (const entry of list.getEntries() as unknown as Entry[]) {
            handle(entry);
          }
        } catch {
          // Telemetry never throws into the page.
        }
      });
      observer.observe({ type, buffered: true, ...extra } as PerformanceObserverInit);
      observers.push({ type, observer });
      if (type === 'layout-shift') {
        shiftsObserved = true;
      }
    } catch {
      // An unsupported or refused observer: that metric is not reported.
    }
  };

  if (typeof PerformanceObserver !== 'undefined') {
    observe('paint');
    observe('largest-contentful-paint');
    observe('layout-shift');
    observe('event', { durationThreshold: INP_THRESHOLD_MS });
  }

  // The first input ends the LCP: what paints after it may be the user's own doing.
  const inputs = ['keydown', 'click'];
  const stopListening = () => inputs.forEach((type) => window.removeEventListener(type, closeLcp, true));
  try {
    inputs.forEach((type) => window.addEventListener(type, closeLcp, { capture: true, once: true }));
  } catch {
    // No window: nothing to listen to.
  }

  const ttfb = (): number | undefined => {
    try {
      const [navigation] = performance.getEntriesByType('navigation') as unknown as { responseStart: number }[];
      return navigation && navigation.responseStart > 0 ? navigation.responseStart : undefined;
    } catch {
      return undefined;
    }
  };

  return {
    collect() {
      if (done) {
        return [];
      }
      done = true;
      stopListening();
      for (const { type, observer } of observers) {
        try {
          const handle = handlers[type];
          if (handle) {
            for (const entry of observer.takeRecords() as unknown as Entry[]) {
              handle(entry);
            }
          }
          observer.disconnect();
        } catch {
          // Telemetry never throws into the page.
        }
      }
      const readings: VitalReading[] = [];
      const add = (metric: Metric, value: number | undefined) => {
        if (value !== undefined) {
          readings.push({ metric, value });
        }
      };
      add('FCP', fcp);
      add('LCP', lcp);
      add('CLS', shiftsObserved ? cls : undefined);
      if (longest.length > 0) {
        const index = Math.min(longest.length - 1, Math.floor(seen.size / INP_PER_STEP));
        add('INP', longest[index]?.duration);
      }
      add('TTFB', ttfb());
      return readings;
    },
  };
}
