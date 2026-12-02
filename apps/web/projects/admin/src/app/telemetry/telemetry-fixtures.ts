// Answers of the telemetry API, for the specs of this folder.
import { type ErrorDetail, type ErrorItem, type Visits } from './telemetry-models';

export function visits(overrides: Partial<Visits> = {}): Visits {
  return {
    total: 6,
    direct: 2,
    days: [
      { date: '2026-11-29', views: 1 },
      { date: '2026-11-30', views: 5 },
    ],
    pages: [
      { site: 'lan', path: '/', views: 3 },
      { site: 'car', path: '/services', views: 1 },
    ],
    referrers: [{ host: 'search.example', views: 3 }],
    countries: [
      { country: 'US', views: 3 },
      { country: 'unknown', views: 2 },
    ],
    devices: [
      { deviceClass: 'desktop', views: 4 },
      { deviceClass: 'mobile', views: 2 },
    ],
    ...overrides,
  };
}

export function emptyVisits(): Visits {
  return {
    total: 0,
    direct: 0,
    days: [{ date: '2026-11-30', views: 0 }],
    pages: [],
    referrers: [],
    countries: [],
    devices: [],
  };
}

export function errorItem(overrides: Partial<ErrorItem> = {}): ErrorItem {
  return {
    source: 'Browser',
    id: 12,
    site: 'lan',
    type: 'TypeError',
    message: 'Cannot read properties of undefined',
    count: 1234,
    firstSeen: '2026-11-20T21:30:00+00:00',
    lastSeen: '2026-11-30T15:00:00+00:00',
    pathOrUrl: '/quote',
    ...overrides,
  };
}

export function errorDetail(overrides: Partial<ErrorDetail> = {}): ErrorDetail {
  return {
    ...errorItem(),
    fingerprint: 'ab12cd34',
    stack: 'TypeError: x\n    at f (https://example.test/a.js:1:1)',
    userAgent: 'Mozilla/5.0 test',
    ...overrides,
  };
}

export const problem = (status: number, extra: object = {}) => ({ type: 'about:blank', title: 'Problem', status, ...extra });
