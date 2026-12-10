// A site's settings as the admin API sends them: the hourly labor rate (null when the stored value is not usable, which the page says),
// the car site's install times (every service of the contract, as they are in effect now; absent for lan) and the version of the row,
// sent back with every save. The page does no arithmetic with the rate or the times: they are formatted, never changed. The services
// and the limits of a time come from contracts/car-options.json (the file the API embeds), never from a copy.

import carOptions from '@contracts/car-options.json';
import { type Site, isSite } from '../consultations/consultation-models';

export { formatMoney } from '../quotes/quote-models';

export interface InstallService {
  readonly value: string;
  readonly label: string;
}

export const INSTALL_SERVICES: readonly InstallService[] = carOptions.quote.services;
export const INSTALL_LIMITS = carOptions.limits.booking.installMinutes;
// The shortest and the longest an install is booked for, in minutes: the sum of the times is held to them.
export const BOOKING_LENGTH = carOptions.limits.booking.durationMinutes;

export interface Settings {
  readonly site: Site;
  readonly laborRate: number | null;
  readonly updatedAt: string;
  // Minutes by service value, null for a site with none (lan).
  readonly installMinutes: Readonly<Record<string, number>> | null;
}

export function parseSettings(body: unknown): Settings | null {
  if (typeof body !== 'object' || body === null || Array.isArray(body)) {
    return null;
  }
  const { site, laborRate, updatedAt, installMinutes } = body as Record<string, unknown>;
  if (!isSite(site) || typeof updatedAt !== 'string') {
    return null;
  }
  if (laborRate !== null && (typeof laborRate !== 'number' || !Number.isFinite(laborRate))) {
    return null;
  }
  if (installMinutes === undefined || installMinutes === null) {
    return { site, laborRate, updatedAt, installMinutes: null };
  }
  if (typeof installMinutes !== 'object' || Array.isArray(installMinutes)) {
    return null;
  }
  const times: Record<string, number> = {};
  for (const [service, minutes] of Object.entries(installMinutes)) {
    if (typeof minutes !== 'number' || !Number.isInteger(minutes)) {
      return null;
    }
    times[service] = minutes;
  }
  return { site, laborRate, updatedAt, installMinutes: times };
}
