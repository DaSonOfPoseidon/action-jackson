// Answers of the refused-requests API, for the specs of this folder and the pages. The wire shapes are plain JSON (what the API
// sends); `item` and `detail` are the same after the models have read them.
import { type RefusalDetail, type RefusalItem } from './refusal-models';

export const ID = '3f2b8c1e-5d4a-4b7e-9c10-1a2b3c4d5e6f';
export const OTHER_ID = '9a8b7c6d-1e2f-4a3b-8c4d-5e6f7a8b9c0d';

export function item(overrides: Partial<RefusalItem> = {}): RefusalItem {
  return {
    site: 'lan',
    id: ID,
    kind: 'booking',
    receivedAt: '2026-11-20T21:30:00+00:00',
    refusedAt: '2026-11-20T23:10:00+00:00',
    status: 409,
    title: 'That time is no longer open.',
    detail: 'Pick another day.',
    name: 'Jane Smith',
    email: 'jane@example.test',
    phone: '(555) 123-4567',
    ...overrides,
  };
}

export function detail(overrides: Partial<RefusalDetail> = {}): RefusalDetail {
  return {
    ...item(),
    errors: [{ path: 'date', messages: ['That day is closed.'] }],
    body: {
      quoteNumber: '12345678',
      email: 'jane@example.test',
      kind: 'survey',
      date: '2026-11-24',
      time: '09:00',
      durationMinutes: 120,
      phone: '(555) 123-4567',
      notes: 'Side door',
      honeypot: '',
    },
    idempotencyKey: 'key-1',
    ...overrides,
  };
}

// The JSON of a detail as the API sends it (errors as an object).
export function detailJson(overrides: Record<string, unknown> = {}): Record<string, unknown> {
  return { ...item(), errors: { date: ['That day is closed.'] }, body: detail().body, idempotencyKey: 'key-1', ...overrides };
}

export const problem = (status: number, extra: object = {}) => ({ type: 'about:blank', title: 'Problem', status, ...extra });
