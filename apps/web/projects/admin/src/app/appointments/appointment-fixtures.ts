// Answers of the appointment API, for the specs of this folder and the pages.
import { type AppointmentDetail, type AppointmentItem } from './appointment-models';

// The updatedAt of the fixtures' detail: the version a save is made against.
export const UPDATED = '2026-11-20T21:30:00+00:00';

export const ID = '0192a1b2-c3d4-7e5f-8a9b-0c1d2e3f4a5b';

// Monday 2026-11-30, 09:00 to 11:00 in Chicago (CST, UTC-6).
export const STARTS = '2026-11-30T15:00:00+00:00';
export const ENDS = '2026-11-30T17:00:00+00:00';

export function item(overrides: Partial<AppointmentItem> = {}): AppointmentItem {
  return {
    site: 'lan',
    id: ID,
    kind: 'survey',
    startsAt: STARTS,
    endsAt: ENDS,
    status: 'Scheduled',
    customerName: 'Jane Smith',
    customerEmail: 'jane@example.test',
    quoteNumber: '12345678',
    ...overrides,
  };
}

export function detail(overrides: Partial<AppointmentDetail> = {}): AppointmentDetail {
  return {
    site: 'lan',
    id: ID,
    kind: 'survey',
    kindLabel: 'Site survey',
    startsAt: STARTS,
    endsAt: ENDS,
    durationMinutes: 120,
    status: 'Scheduled',
    notes: null,
    quoteNumber: '12345678',
    customer: { name: 'Jane Smith', email: 'jane@example.test', phone: '(555) 123-4567', addressLines: ['12 Elm Street', 'Austin, TX 78701'] },
    createdAt: '2026-11-20T21:30:00+00:00',
    updatedAt: UPDATED,
    history: [{ at: '2026-11-20T21:30:00+00:00', actor: 'customer', fromStatus: null, toStatus: 'Scheduled', fromStartsAt: null, toStartsAt: STARTS }],
    allowedStatuses: ['Confirmed', 'InProgress', 'Completed', 'Cancelled', 'NoShow', 'NeedsReview'],
    rescheduleStatuses: ['Scheduled', 'Confirmed', 'NeedsReview'],
    ...overrides,
  };
}

export const problem = (status: number, extra: object = {}) => ({ type: 'about:blank', title: 'Problem', status, ...extra });
