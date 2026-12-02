// The telemetry as the admin API sends it: the visits of the four public sites and the errors the API and the browsers reported.
// Every number on these pages comes from an answer and is only formatted here (Intl.NumberFormat): the page adds, multiplies and
// rounds nothing. The answers are parsed rather than cast, so an answer of another shape is "unreadable", never a page that
// renders undefined.

export const TELEMETRY_SITES = ['main', 'lan', 'car', 'dev'] as const;
export type TelemetrySite = (typeof TELEMETRY_SITES)[number];

export const TELEMETRY_SITE_LABELS: Readonly<Record<TelemetrySite, string>> = {
  main: 'Main site',
  lan: 'Networking',
  car: 'Car audio',
  dev: 'Portfolio',
};

export const ERROR_SOURCES = ['Api', 'Browser'] as const;
export type ErrorSource = (typeof ERROR_SOURCES)[number];

export const ERROR_SOURCE_LABELS: Readonly<Record<ErrorSource, string>> = { Api: 'API', Browser: 'Browser' };

export const DEVICE_LABELS: Readonly<Record<string, string>> = {
  desktop: 'Desktop',
  mobile: 'Mobile',
  tablet: 'Tablet',
  other: 'Other',
  bot: 'Bot',
};

// The most days after the first day the last one may be: the API's, which is the retention (183 days).
export const MAX_RANGE_DAYS = 183;

// The days of the default window: today in Chicago and the 29 days before it.
export const DEFAULT_WINDOW_DAYS = 30;

export const SEARCH_MAX = 100;

export function isTelemetrySite(value: unknown): value is TelemetrySite {
  return typeof value === 'string' && (TELEMETRY_SITES as readonly string[]).includes(value);
}

export function isErrorSource(value: unknown): value is ErrorSource {
  return typeof value === 'string' && (ERROR_SOURCES as readonly string[]).includes(value);
}

// The label of a site the API sent: an unknown one is shown as it came, never dropped.
export function telemetrySiteLabel(site: string): string {
  return isTelemetrySite(site) ? TELEMETRY_SITE_LABELS[site] : site;
}

export function errorSourceLabel(source: string): string {
  return isErrorSource(source) ? ERROR_SOURCE_LABELS[source] : source;
}

export function deviceLabel(deviceClass: string): string {
  return DEVICE_LABELS[deviceClass] ?? deviceClass;
}

// ---- the visits ----

export interface VisitDay {
  readonly date: string;
  readonly views: number;
}

export interface VisitPage {
  readonly site: string;
  readonly path: string;
  readonly views: number;
}

export interface VisitReferrer {
  readonly host: string;
  readonly views: number;
}

export interface VisitCountry {
  readonly country: string;
  readonly views: number;
}

export interface VisitDevice {
  readonly deviceClass: string;
  readonly views: number;
}

export interface Visits {
  readonly total: number;
  readonly direct: number;
  readonly days: readonly VisitDay[];
  readonly pages: readonly VisitPage[];
  readonly referrers: readonly VisitReferrer[];
  readonly countries: readonly VisitCountry[];
  readonly devices: readonly VisitDevice[];
}

// The filters of the visits page, as the address carries them (?site=lan&from=2026-11-01&to=2026-11-30).
export interface VisitsFilters {
  readonly site: TelemetrySite | null;
  readonly from: string;
  readonly to: string;
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function count(value: unknown): value is number {
  return typeof value === 'number' && Number.isSafeInteger(value) && value >= 0;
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

function day(entry: unknown): VisitDay | null {
  return isRecord(entry) && typeof entry['date'] === 'string' && count(entry['views']) ? { date: entry['date'], views: entry['views'] } : null;
}

function page(entry: unknown): VisitPage | null {
  return isRecord(entry) && typeof entry['site'] === 'string' && typeof entry['path'] === 'string' && count(entry['views'])
    ? { site: entry['site'], path: entry['path'], views: entry['views'] }
    : null;
}

function referrer(entry: unknown): VisitReferrer | null {
  return isRecord(entry) && typeof entry['host'] === 'string' && count(entry['views']) ? { host: entry['host'], views: entry['views'] } : null;
}

function country(entry: unknown): VisitCountry | null {
  return isRecord(entry) && typeof entry['country'] === 'string' && count(entry['views']) ? { country: entry['country'], views: entry['views'] } : null;
}

function device(entry: unknown): VisitDevice | null {
  return isRecord(entry) && typeof entry['deviceClass'] === 'string' && count(entry['views']) ? { deviceClass: entry['deviceClass'], views: entry['views'] } : null;
}

export function parseVisits(body: unknown): Visits | null {
  if (!isRecord(body) || !count(body['total']) || !count(body['direct'])) {
    return null;
  }
  const days = list(body['days'], day);
  const pages = list(body['pages'], page);
  const referrers = list(body['referrers'], referrer);
  const countries = list(body['countries'], country);
  const devices = list(body['devices'], device);
  if (!days || !pages || !referrers || !countries || !devices) {
    return null;
  }
  return { total: body['total'], direct: body['direct'], days, pages, referrers, countries, devices };
}

// ---- the errors ----

export interface ErrorItem {
  readonly source: ErrorSource;
  readonly id: number;
  readonly site: string | null;
  readonly type: string;
  readonly message: string;
  readonly count: number;
  readonly firstSeen: string;
  readonly lastSeen: string;
  readonly pathOrUrl: string;
}

export interface ErrorPage {
  readonly items: readonly ErrorItem[];
  // The cursor of the next page, or null on the last one.
  readonly next: string | null;
}

export interface ErrorDetail extends ErrorItem {
  readonly fingerprint: string;
  readonly stack: string;
  readonly userAgent: string | null;
}

// The filters of the error list, as the address carries them (?source=Browser&site=lan&q=TypeError).
export interface ErrorFilters {
  readonly source: ErrorSource | null;
  readonly site: TelemetrySite | null;
  readonly q: string;
}

export const NO_ERROR_FILTERS: ErrorFilters = { source: null, site: null, q: '' };

function parseItem(value: unknown): ErrorItem | null {
  if (!isRecord(value)) {
    return null;
  }
  const { source, id, site, type, message, firstSeen, lastSeen, pathOrUrl } = value;
  if (
    !isErrorSource(source) ||
    typeof id !== 'number' ||
    !Number.isSafeInteger(id) ||
    id < 1 ||
    (site !== null && typeof site !== 'string') ||
    typeof type !== 'string' ||
    typeof message !== 'string' ||
    !count(value['count']) ||
    typeof firstSeen !== 'string' ||
    typeof lastSeen !== 'string' ||
    typeof pathOrUrl !== 'string'
  ) {
    return null;
  }
  return { source, id, site, type, message, count: value['count'], firstSeen, lastSeen, pathOrUrl };
}

export function parseErrorPage(body: unknown): ErrorPage | null {
  if (!isRecord(body)) {
    return null;
  }
  const items = list(body['items'], parseItem);
  const next = body['next'];
  if (!items || (next !== null && typeof next !== 'string')) {
    return null;
  }
  return { items, next };
}

export function parseErrorDetail(body: unknown): ErrorDetail | null {
  const item = parseItem(body);
  if (!item || !isRecord(body)) {
    return null;
  }
  const { fingerprint, stack, userAgent } = body;
  if (typeof fingerprint !== 'string' || typeof stack !== 'string' || (userAgent !== null && typeof userAgent !== 'string')) {
    return null;
  }
  return { ...item, fingerprint, stack, userAgent };
}

// The route values of an error's page, which anyone can type: the source is exactly `api` or `browser`, and the id is a positive
// whole number of at most 18 digits with no sign and no leading zero. Anything else is "not found" without a call.
const ERROR_ID = /^[1-9][0-9]{0,17}$/;

export function isErrorRoute(source: string, id: string): source is 'api' | 'browser' {
  return (source === 'api' || source === 'browser') && ERROR_ID.test(id);
}

// "Api" for the route's "api", the enum name the API's answers and filters use.
export function sourceOfRoute(source: 'api' | 'browser'): ErrorSource {
  return source === 'api' ? 'Api' : 'Browser';
}

export function routeOfSource(source: ErrorSource): 'api' | 'browser' {
  return source === 'Api' ? 'api' : 'browser';
}

// ---- formatting ----

const NUMBER = new Intl.NumberFormat('en-US');

// "12,345". The number is the API's; this only writes it.
export function formatCount(value: number): string {
  return NUMBER.format(value);
}

let regionNames: Intl.DisplayNames | null | undefined;

// "United States" for "US"; the API's "unknown" is "Unknown"; a code the runtime has no name for is shown as it came.
export function countryName(code: string): string {
  if (code === 'unknown') {
    return 'Unknown';
  }
  if (regionNames === undefined) {
    try {
      regionNames = new Intl.DisplayNames(['en'], { type: 'region' });
    } catch {
      regionNames = null;
    }
  }
  try {
    const name = regionNames?.of(code);
    return name && name !== code ? `${name} (${code})` : code;
  } catch {
    return code;
  }
}
