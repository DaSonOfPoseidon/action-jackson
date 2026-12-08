// The consultation requests as the admin API sends them. The page keeps no rules of its own about which status may follow
// which: every detail carries `allowedStatuses`, computed by the API's workflow, and the page offers exactly those.
// The names below are the API's enum names (the same spelling the database stores); the labels are only how the page says them.

import { type CarConsultationRequest, parseCarConsultation } from '../ui/car-request';

export const CONSULTATION_STATUSES = ['New', 'Contacted', 'ConsultationScheduled', 'Quoted', 'Booked', 'Completed', 'Closed'] as const;
export type ConsultationStatus = (typeof CONSULTATION_STATUSES)[number];

export const STATUS_LABELS: Readonly<Record<ConsultationStatus, string>> = {
  New: 'New',
  Contacted: 'Contacted',
  ConsultationScheduled: 'Consultation scheduled',
  Quoted: 'Quoted',
  Booked: 'Booked',
  Completed: 'Completed',
  Closed: 'Closed',
};

// The line a request follows from New to Completed, for the progress marks. Closed is off the line. This is how the page
// draws the sequence; whether a move is allowed is the API's to say.
export const STATUS_LINE: readonly ConsultationStatus[] = ['New', 'Contacted', 'ConsultationScheduled', 'Quoted', 'Booked', 'Completed'];

export const SITES = ['lan', 'car'] as const;
export type Site = (typeof SITES)[number];

export const SITE_LABELS: Readonly<Record<Site, string>> = { lan: 'Networking', car: 'Car audio' };

export const NOTES_MAX = 4000;

export function isStatus(value: unknown): value is ConsultationStatus {
  return typeof value === 'string' && (CONSULTATION_STATUSES as readonly string[]).includes(value);
}

export function isSite(value: unknown): value is Site {
  return typeof value === 'string' && (SITES as readonly string[]).includes(value);
}

// The label of a status the API sent: an unknown one is shown as it came, never dropped.
export function statusLabel(status: string): string {
  return isStatus(status) ? STATUS_LABELS[status] : status;
}

export function siteLabel(site: string): string {
  return isSite(site) ? SITE_LABELS[site] : site;
}

export interface ConsultationListItem {
  readonly site: Site;
  readonly requestNumber: string;
  readonly name: string;
  readonly email: string;
  readonly phone: string | null;
  readonly status: ConsultationStatus;
  readonly createdAt: string;
}

export interface ConsultationPage {
  readonly items: readonly ConsultationListItem[];
  // The cursor of the next page, or null on the last one.
  readonly next: string | null;
}

export interface ConsultationDetails {
  readonly squareFootage: string | null;
  readonly isp: string | null;
  readonly currentIssues: readonly string[];
  readonly interestedServices: readonly string[];
  readonly interestedPackage: string | null;
  // A car customer's request (the lan parts above are then none); null for a lan request.
  readonly car: CarConsultationRequest | null;
}

export interface ConsultationDetail {
  readonly site: Site;
  readonly requestNumber: string;
  readonly name: string;
  readonly email: string;
  readonly phone: string | null;
  readonly status: ConsultationStatus;
  readonly message: string | null;
  readonly adminNotes: string | null;
  readonly createdAt: string;
  readonly updatedAt: string;
  readonly details: ConsultationDetails;
  readonly allowedStatuses: readonly ConsultationStatus[];
}

// The filters of the list, as the URL carries them (the query parameters site, status and q).
export interface ConsultationFilters {
  readonly site: Site | null;
  readonly status: ConsultationStatus | null;
  readonly q: string;
}

export const NO_FILTERS: ConsultationFilters = { site: null, status: null, q: '' };

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function text(value: unknown): string | null {
  return typeof value === 'string' ? value : null;
}

function textList(value: unknown): string[] | null {
  return Array.isArray(value) && value.every((entry) => typeof entry === 'string') ? (value as string[]) : null;
}

function parseItem(value: unknown): ConsultationListItem | null {
  if (!isRecord(value)) {
    return null;
  }
  const { site, requestNumber, name, email, status, createdAt } = value;
  if (!isSite(site) || !isStatus(status) || typeof requestNumber !== 'string' || typeof name !== 'string' || typeof email !== 'string' || typeof createdAt !== 'string') {
    return null;
  }
  return { site, requestNumber, name, email, phone: text(value['phone']), status, createdAt };
}

// The answers are the API's own, but they are parsed rather than cast: an answer of another shape is "unreadable", never a
// page that renders undefined.
export function parsePage(body: unknown): ConsultationPage | null {
  if (!isRecord(body) || !Array.isArray(body['items'])) {
    return null;
  }
  const items: ConsultationListItem[] = [];
  for (const raw of body['items']) {
    const item = parseItem(raw);
    if (!item) {
      return null;
    }
    items.push(item);
  }
  const next = body['next'];
  if (next !== null && typeof next !== 'string') {
    return null;
  }
  return { items, next };
}

export function parseDetail(body: unknown): ConsultationDetail | null {
  if (!isRecord(body)) {
    return null;
  }
  const { site, requestNumber, name, email, status, createdAt, updatedAt, details, allowedStatuses } = body;
  if (
    !isSite(site) ||
    !isStatus(status) ||
    typeof requestNumber !== 'string' ||
    typeof name !== 'string' ||
    typeof email !== 'string' ||
    typeof createdAt !== 'string' ||
    typeof updatedAt !== 'string' ||
    !isRecord(details) ||
    !Array.isArray(allowedStatuses) ||
    !allowedStatuses.every(isStatus)
  ) {
    return null;
  }
  const issues = textList(details['currentIssues']);
  const services = textList(details['interestedServices']);
  if (!issues || !services) {
    return null;
  }
  return {
    site,
    requestNumber,
    name,
    email,
    phone: text(body['phone']),
    status,
    message: text(body['message']),
    adminNotes: text(body['adminNotes']),
    createdAt,
    updatedAt,
    details: {
      squareFootage: text(details['squareFootage']),
      isp: text(details['isp']),
      currentIssues: issues,
      interestedServices: services,
      interestedPackage: text(details['interestedPackage']),
      car: parseCarConsultation(details['car']),
    },
    allowedStatuses: allowedStatuses as ConsultationStatus[],
  };
}

// Dates are the business's: Chicago time, wherever the admin is looking from (the same as the booking page).
const BUSINESS_ZONE = 'America/Chicago';
const WHEN = new Intl.DateTimeFormat('en-US', { timeZone: BUSINESS_ZONE, day: 'numeric', month: 'short', year: 'numeric', hour: 'numeric', minute: '2-digit' });
const DAY = new Intl.DateTimeFormat('en-US', { timeZone: BUSINESS_ZONE, day: 'numeric', month: 'short', year: 'numeric' });

// "Nov 20, 2026, 9:30 AM". An unreadable date is shown as it came.
export function formatWhen(iso: string): string {
  const at = new Date(iso);
  return Number.isNaN(at.getTime()) ? iso : WHEN.format(at);
}

// "Nov 20, 2026".
export function formatDay(iso: string): string {
  const at = new Date(iso);
  return Number.isNaN(at.getTime()) ? iso : DAY.format(at);
}
