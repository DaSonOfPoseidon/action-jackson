// The host's status as the admin API sends it (GET /api/admin/status): the database, the email outbox's depth and whether SMTP
// is set. Parsed rather than cast, so an answer of another shape is "unreadable".

export interface OutboxStatus {
  readonly pending: number;
  readonly failed: number;
  // When the longest waiting Pending email was queued, or null when none is Pending.
  readonly oldestPendingAt: string | null;
}

export interface HostStatus {
  readonly db: 'ok' | 'down';
  // Null when the database did not answer.
  readonly outbox: OutboxStatus | null;
  readonly smtpConfigured: boolean;
  readonly serverTime: string;
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function count(value: unknown): value is number {
  return typeof value === 'number' && Number.isSafeInteger(value) && value >= 0;
}

function outbox(value: unknown): OutboxStatus | null {
  if (!isRecord(value)) {
    return null;
  }
  const { pending, failed, oldestPendingAt } = value;
  return count(pending) && count(failed) && (oldestPendingAt === null || typeof oldestPendingAt === 'string')
    ? { pending, failed, oldestPendingAt }
    : null;
}

export function parseHostStatus(body: unknown): HostStatus | null {
  if (!isRecord(body)) {
    return null;
  }
  const { db, smtpConfigured, serverTime } = body;
  if ((db !== 'ok' && db !== 'down') || typeof smtpConfigured !== 'boolean' || typeof serverTime !== 'string') {
    return null;
  }
  if (body['outbox'] === null) {
    return { db, outbox: null, smtpConfigured, serverTime };
  }
  const parsed = outbox(body['outbox']);
  return parsed ? { db, outbox: parsed, smtpConfigured, serverTime } : null;
}
