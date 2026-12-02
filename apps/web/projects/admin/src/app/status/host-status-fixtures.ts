// Answers of the status endpoint, for the specs of this folder and the home page's.
import { type HostStatus } from './host-status-models';

export function hostStatus(overrides: Partial<HostStatus> = {}): HostStatus {
  return {
    db: 'ok',
    outbox: { pending: 0, failed: 0, oldestPendingAt: null },
    smtpConfigured: true,
    serverTime: '2026-11-30T15:00:00+00:00',
    ...overrides,
  };
}
