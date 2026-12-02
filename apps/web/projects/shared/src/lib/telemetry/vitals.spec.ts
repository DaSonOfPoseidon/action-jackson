import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { startVitals } from './vitals';

// A PerformanceObserver that records what the code observes and lets a spec deliver entries.
interface Entry {
  entryType?: string;
  name?: string;
  startTime: number;
  duration?: number;
  interactionId?: number;
  hadRecentInput?: boolean;
  value?: number;
}

let observers: FakeObserver[] = [];
let supported: string[] = [];

class FakeObserver {
  static get supportedEntryTypes(): string[] {
    return supported;
  }
  readonly options: Record<string, unknown> = {};
  disconnected = false;
  pending: Entry[] = [];
  constructor(private readonly callback: (list: { getEntries(): Entry[] }) => void) {
    observers.push(this);
  }
  observe(options: Record<string, unknown>): void {
    Object.assign(this.options, options);
  }
  disconnect(): void {
    this.disconnected = true;
  }
  takeRecords(): Entry[] {
    const taken = this.pending;
    this.pending = [];
    return taken;
  }
  deliver(entries: Entry[]): void {
    this.callback({ getEntries: () => entries });
  }
}

const observerOf = (type: string) => {
  const found = observers.find((observer) => observer.options['type'] === type);
  if (!found) {
    throw new Error(`nothing observes ${type}`);
  }
  return found;
};

const read = (collected: { metric: string; value: number }[]) => Object.fromEntries(collected.map((r) => [r.metric, r.value]));

describe('startVitals', () => {
  beforeEach(() => {
    observers = [];
    supported = ['paint', 'largest-contentful-paint', 'layout-shift', 'event'];
    vi.stubGlobal('PerformanceObserver', FakeObserver);
    vi.spyOn(performance, 'getEntriesByType').mockImplementation((type: string) =>
      type === 'navigation' ? ([{ responseStart: 180.5 }] as unknown as PerformanceEntryList) : [],
    );
  });

  afterEach(() => {
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
  });

  it('observes each entry type once, buffered, and the events from 40 ms', () => {
    startVitals();
    expect(observers.map((observer) => observer.options['type']).sort()).toEqual(['event', 'largest-contentful-paint', 'layout-shift', 'paint']);
    expect(observers.every((observer) => observer.options['buffered'] === true)).toBe(true);
    expect(observerOf('event').options['durationThreshold']).toBe(40);
  });

  it('reports FCP from the paint entry named first-contentful-paint', () => {
    const vitals = startVitals();
    observerOf('paint').deliver([
      { name: 'first-paint', startTime: 90 },
      { name: 'first-contentful-paint', startTime: 120.25 },
    ]);
    expect(read(vitals.collect())['FCP']).toBe(120.25);
  });

  it('reports the last LCP entry', () => {
    const vitals = startVitals();
    observerOf('largest-contentful-paint').deliver([{ startTime: 300 }]);
    observerOf('largest-contentful-paint').deliver([{ startTime: 900 }]);
    expect(read(vitals.collect())['LCP']).toBe(900);
  });

  it('stops taking LCP entries at the first input', () => {
    const vitals = startVitals();
    observerOf('largest-contentful-paint').deliver([{ startTime: 300 }]);
    window.dispatchEvent(new Event('keydown'));
    observerOf('largest-contentful-paint').deliver([{ startTime: 5000 }]);
    expect(read(vitals.collect())['LCP']).toBe(300);
  });

  it('stops taking LCP entries at a click', () => {
    const vitals = startVitals();
    observerOf('largest-contentful-paint').deliver([{ startTime: 300 }]);
    window.dispatchEvent(new Event('click'));
    observerOf('largest-contentful-paint').deliver([{ startTime: 5000 }]);
    expect(read(vitals.collect())['LCP']).toBe(300);
  });

  it('keeps an LCP entry still queued in the observer when the first key press comes', () => {
    const vitals = startVitals();
    observerOf('largest-contentful-paint').deliver([{ startTime: 300 }]);
    observerOf('largest-contentful-paint').pending = [{ startTime: 400 }];
    window.dispatchEvent(new Event('keydown'));
    // Painted after the input: not the LCP.
    observerOf('largest-contentful-paint').pending = [{ startTime: 5000 }];
    expect(read(vitals.collect())['LCP']).toBe(400);
  });

  it('keeps an LCP entry still queued in the observer when the first click comes, with no earlier entry', () => {
    const vitals = startVitals();
    observerOf('largest-contentful-paint').pending = [{ startTime: 400 }];
    window.dispatchEvent(new Event('click'));
    observerOf('largest-contentful-paint').deliver([{ startTime: 5000 }]);
    expect(read(vitals.collect())['LCP']).toBe(400);
  });

  it('takes the entries still queued in the observer when it collects', () => {
    const vitals = startVitals();
    observerOf('largest-contentful-paint').pending = [{ startTime: 777 }];
    expect(read(vitals.collect())['LCP']).toBe(777);
  });

  it('reports TTFB from the navigation entry', () => {
    expect(read(startVitals().collect())['TTFB']).toBe(180.5);
  });

  it('sends no TTFB for a navigation entry with no response start', () => {
    vi.spyOn(performance, 'getEntriesByType').mockImplementation(
      (type: string) => (type === 'navigation' ? ([{ responseStart: 0 }] as unknown as PerformanceEntryList) : []),
    );
    expect(read(startVitals().collect())).not.toHaveProperty('TTFB');
  });

  describe('CLS', () => {
    it('is 0 when layout shifts are supported and none happened', () => {
      expect(read(startVitals().collect())['CLS']).toBe(0);
    });

    it('ignores a shift that came with recent input', () => {
      const vitals = startVitals();
      observerOf('layout-shift').deliver([
        { startTime: 100, value: 0.2, hadRecentInput: true },
        { startTime: 200, value: 0.05, hadRecentInput: false },
      ]);
      expect(read(vitals.collect())['CLS']).toBe(0.05);
    });

    it('adds shifts less than 1 s apart in one window of at most 5 s, and reports the worst window', () => {
      const vitals = startVitals();
      observerOf('layout-shift').deliver([
        { startTime: 1000, value: 0.1 },
        { startTime: 1500, value: 0.1 },
        // 2 s later: a new window (0.15 is below the first window's 0.2)
        { startTime: 3500, value: 0.15 },
      ]);
      expect(read(vitals.collect())['CLS']).toBeCloseTo(0.2, 10);
    });

    it('starts a new window after 5 s even when each shift is under 1 s after the last', () => {
      const vitals = startVitals();
      const shifts: Entry[] = [];
      for (let t = 0; t <= 5500; t += 500) {
        shifts.push({ startTime: 1000 + t, value: 0.01 });
      }
      observerOf('layout-shift').deliver(shifts);
      // 11 shifts: the first window holds the shifts at 0..4500 (10 of them), the 11th at 5500 starts a new one.
      expect(read(vitals.collect())['CLS']).toBeCloseTo(0.1, 10);
    });
  });

  describe('INP', () => {
    it('is the longest interaction when there are fewer than 50', () => {
      const vitals = startVitals();
      observerOf('event').deliver([
        { startTime: 10, duration: 56, interactionId: 1 },
        { startTime: 20, duration: 240, interactionId: 2 },
        { startTime: 30, duration: 96, interactionId: 3 },
      ]);
      expect(read(vitals.collect())['INP']).toBe(240);
    });

    it('takes the longest entry of one interaction (keydown, keyup and so on share an id)', () => {
      const vitals = startVitals();
      observerOf('event').deliver([
        { startTime: 10, duration: 48, interactionId: 7 },
        { startTime: 12, duration: 120, interactionId: 7 },
      ]);
      expect(read(vitals.collect())['INP']).toBe(120);
    });

    it('ignores events with no interaction id (hover, scroll) and anything under 40 ms', () => {
      const vitals = startVitals();
      observerOf('event').deliver([
        { startTime: 10, duration: 900, interactionId: 0 },
        { startTime: 20, duration: 24, interactionId: 5 },
      ]);
      expect(read(vitals.collect())).not.toHaveProperty('INP');
    });

    it('skips the worst interaction per 50, a simplified p98', () => {
      const vitals = startVitals();
      const events: Entry[] = [];
      for (let id = 1; id <= 100; id++) {
        events.push({ startTime: id, duration: 40 + id, interactionId: id });
      }
      observerOf('event').deliver(events);
      // 100 interactions: the index is floor(100 / 50) = 2 from the longest (140), so the third longest, 138.
      expect(read(vitals.collect())['INP']).toBe(140 - 2);
    });
  });

  it('sends nothing for a metric whose entry type the browser does not support', () => {
    supported = ['paint'];
    const vitals = startVitals();
    observerOf('paint').deliver([{ name: 'first-contentful-paint', startTime: 50 }]);
    const metrics = read(vitals.collect());
    expect(Object.keys(metrics).sort()).toEqual(['FCP', 'TTFB']);
    expect(observers).toHaveLength(1);
  });

  it('sends nothing at all, and does not throw, without PerformanceObserver', () => {
    vi.stubGlobal('PerformanceObserver', undefined);
    vi.spyOn(performance, 'getEntriesByType').mockImplementation(() => []);
    expect(() => startVitals().collect()).not.toThrow();
    expect(startVitals().collect()).toEqual([]);
  });

  it('swallows an observer that throws', () => {
    vi.stubGlobal(
      'PerformanceObserver',
      class {
        static supportedEntryTypes = ['paint'];
        constructor() {
          throw new Error('nope');
        }
      },
    );
    expect(() => startVitals().collect()).not.toThrow();
  });

  it('collects once: a second call returns nothing', () => {
    const vitals = startVitals();
    expect(vitals.collect().length).toBeGreaterThan(0);
    expect(vitals.collect()).toEqual([]);
    expect(observers.every((observer) => observer.disconnected)).toBe(true);
  });
});
