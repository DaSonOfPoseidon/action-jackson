// A site's settings as the admin API sends them: the hourly labor rate (null when the stored value is not usable, which the page says)
// and the version of the row, sent back with every save. The page does no arithmetic with the rate: it is formatted, never changed.

import { type Site, isSite } from '../consultations/consultation-models';

export { formatMoney } from '../quotes/quote-models';

export interface Settings {
  readonly site: Site;
  readonly laborRate: number | null;
  readonly updatedAt: string;
}

export function parseSettings(body: unknown): Settings | null {
  if (typeof body !== 'object' || body === null || Array.isArray(body)) {
    return null;
  }
  const { site, laborRate, updatedAt } = body as Record<string, unknown>;
  if (!isSite(site) || typeof updatedAt !== 'string') {
    return null;
  }
  if (laborRate !== null && (typeof laborRate !== 'number' || !Number.isFinite(laborRate))) {
    return null;
  }
  return { site, laborRate, updatedAt };
}
