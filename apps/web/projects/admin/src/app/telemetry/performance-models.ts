// The performance as the admin API sends it: the web vitals (a 75th percentile per page and metric) the browsers reported and the
// API's own latency (the median and the 95th percentile per route). Every number comes from an answer and is only formatted and
// compared with a threshold here: the page computes no percentile, sum or rate. The answers are parsed rather than cast, so one of
// another shape is "unreadable", never a page that renders undefined.

export interface VitalPerformance {
  readonly site: string;
  readonly path: string;
  readonly metric: string;
  readonly p75: number;
  readonly samples: number;
}

export interface ApiPerformance {
  readonly method: string;
  readonly route: string;
  readonly p50: number;
  readonly p95: number;
  readonly count: number;
  readonly errors5xx: number;
}

export interface Performance {
  readonly vitals: readonly VitalPerformance[];
  // The page and metric combinations the API left out for having too few samples.
  readonly sparse: number;
  readonly vitalsTruncated: boolean;
  readonly api: readonly ApiPerformance[];
  readonly apiTruncated: boolean;
}

// The fewest samples a listed page and metric has: the API's rule, said in the page's words.
export const MIN_SAMPLES = 5;

// The most rows of each table: the API's cut.
export const MAX_ROWS = 200;

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function count(value: unknown): value is number {
  return typeof value === 'number' && Number.isSafeInteger(value) && value >= 0;
}

function measure(value: unknown): value is number {
  return typeof value === 'number' && Number.isFinite(value) && value >= 0;
}

function list<T>(value: unknown, parse: (entry: unknown) => T | null): T[] | null {
  if (!Array.isArray(value)) {
    return null;
  }
  const parsed: T[] = [];
  for (const entry of value) {
    const item = parse(entry);
    if (item === null) {
      return null;
    }
    parsed.push(item);
  }
  return parsed;
}

function vital(entry: unknown): VitalPerformance | null {
  if (!isRecord(entry)) {
    return null;
  }
  const { site, path, metric, p75, samples } = entry;
  return typeof site === 'string' && typeof path === 'string' && typeof metric === 'string' && measure(p75) && count(samples)
    ? { site, path, metric, p75, samples }
    : null;
}

function route(entry: unknown): ApiPerformance | null {
  if (!isRecord(entry)) {
    return null;
  }
  const { method, route: name, p50, p95, count: requests, errors5xx } = entry;
  return typeof method === 'string' && typeof name === 'string' && measure(p50) && measure(p95) && count(requests) && count(errors5xx)
    ? { method, route: name, p50, p95, count: requests, errors5xx }
    : null;
}

export function parsePerformance(body: unknown): Performance | null {
  if (!isRecord(body) || !count(body['sparse']) || typeof body['vitalsTruncated'] !== 'boolean' || typeof body['apiTruncated'] !== 'boolean') {
    return null;
  }
  const vitals = list(body['vitals'], vital);
  const api = list(body['api'], route);
  if (!vitals || !api) {
    return null;
  }
  return { vitals, sparse: body['sparse'], vitalsTruncated: body['vitalsTruncated'], api, apiTruncated: body['apiTruncated'] };
}

// ---- the ratings ----

export type Rating = 'good' | 'needs-work' | 'poor';

export const RATING_LABELS: Readonly<Record<Rating, string>> = { good: 'Good', 'needs-work': 'Needs work', poor: 'Poor' };

interface MetricInfo {
  readonly name: string;
  // A value up to `good` is good, one over `poor` is poor, and one between is "needs work" (web.dev's Core Web Vitals and
  // the thresholds it gives for FCP and TTFB, all read at the 75th percentile).
  readonly good: number;
  readonly poor: number;
  readonly unit: 'ms' | '';
}

export const VITAL_METRICS = ['LCP', 'INP', 'CLS', 'FCP', 'TTFB'] as const;

export const METRICS: Readonly<Record<string, MetricInfo>> = {
  LCP: { name: 'Largest Contentful Paint', good: 2500, poor: 4000, unit: 'ms' },
  INP: { name: 'Interaction to Next Paint', good: 200, poor: 500, unit: 'ms' },
  CLS: { name: 'Cumulative Layout Shift', good: 0.1, poor: 0.25, unit: '' },
  FCP: { name: 'First Contentful Paint', good: 1800, poor: 3000, unit: 'ms' },
  TTFB: { name: 'Time to First Byte', good: 800, poor: 1800, unit: 'ms' },
};

export function metricName(metric: string): string {
  return METRICS[metric]?.name ?? metric;
}

// The rating of a 75th percentile, or null for a metric the page has no thresholds for. A comparison with a threshold, not arithmetic.
export function ratingOf(metric: string, p75: number): Rating | null {
  const info = METRICS[metric];
  if (!info) {
    return null;
  }
  if (p75 <= info.good) {
    return 'good';
  }
  return p75 <= info.poor ? 'needs-work' : 'poor';
}

// ---- formatting ----

const MILLISECONDS = new Intl.NumberFormat('en-US', { maximumFractionDigits: 2 });
const WHOLE_MILLISECONDS = new Intl.NumberFormat('en-US', { maximumFractionDigits: 0 });
const SCORE = new Intl.NumberFormat('en-US', { maximumFractionDigits: 3 });

// "4,750 ms", or a layout shift's unitless "0.04". The number is the API's; this only writes it.
export function formatVital(metric: string, value: number): string {
  return METRICS[metric]?.unit === '' ? SCORE.format(value) : `${WHOLE_MILLISECONDS.format(value)} ms`;
}

// "48 ms" or "12.34 ms".
export function formatMs(value: number): string {
  return `${MILLISECONDS.format(value)} ms`;
}

// The thresholds of a metric in words, e.g. "Good: up to 2,500 ms. Needs work: up to 4,000 ms. Poor: over 4,000 ms.".
export function thresholdText(metric: string): string {
  const info = METRICS[metric];
  if (!info) {
    return '';
  }
  return `Good: up to ${formatVital(metric, info.good)}. Needs work: up to ${formatVital(metric, info.poor)}. Poor: over ${formatVital(metric, info.poor)}.`;
}
