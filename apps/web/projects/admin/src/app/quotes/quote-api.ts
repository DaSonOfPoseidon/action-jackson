import { Injectable, inject } from '@angular/core';
import { type ApiProblem, ApiClient, isOffline } from '@aj/shared';
import { firstValueFrom } from 'rxjs';
import { type ConsultationFailure, type Outcome, failureOf } from '../consultations/consultation-api';
import { type Site, isSite } from '../consultations/consultation-models';
import {
  type BuilderInfo,
  type Calculation,
  type QuoteDetail,
  type QuoteFilters,
  type QuotePage,
  type QuoteStatus,
  isQuoteRoute,
  parseBuilder,
  parseCalculation,
  parseQuoteDetail,
  parseQuotePage,
} from './quote-models';

// The calls of the quote pages answer like the consultation calls (Outcome): ok, or why not (offline, not found, a 409 with the
// API's sentence, field errors from a 400, rate limited, failed).

const UNREADABLE_CHANGE = 'The change could not be read. Reload the quote and try again.';
const UNREADABLE_ANSWER = 'The admin got an answer it could not read.';

// The JSON paths of a 400 that the pages have a place for: the status select, the discount, the lines as a whole, one line, and
// the fields of a line (the existing-panel mark and purchased equipment's fields included). A path of any other shape is not shown as it came: it becomes the one generic message.
const KNOWN_PATH = /^(status|discountPercent|lines|lines\[\d{1,3}\](\.(catalogItemId|quantity|labor|existingPanel|equipment|labor\.description|labor\.hours|equipment\.description|equipment\.quantity|equipment\.unitCost))?)$/;

// A line of a save or a calculation: a catalog item and a quantity (`existingPanel` only on a panel the customer already has,
// which is priced at no charge), labor (a description and hours), or purchased equipment (a description, a whole quantity and what
// we pay for one; the API puts its fee inside the price).
export type LineRequest =
  | { readonly catalogItemId: string; readonly quantity: number; readonly existingPanel?: true }
  | { readonly labor: { readonly description: string; readonly hours: number } }
  | { readonly equipment: { readonly description: string; readonly quantity: number; readonly unitCost: number } };

// What a calculation sends: the discount and the lines, in order.
export interface PriceRequest {
  readonly discountPercent: number;
  readonly lines: readonly LineRequest[];
}

// What a save of lines sends: the status and version the admin saw (always), and the whole set.
export interface LinesChange extends PriceRequest {
  readonly expectedStatus: QuoteStatus;
  // The detail's updatedAt, sent back exactly as it came: the quote's version. The API refuses (409) a save made on an older one.
  readonly expectedUpdatedAt: string;
}

// What a move sends.
export interface StatusChange {
  readonly expectedStatus: QuoteStatus;
  readonly expectedUpdatedAt: string;
  readonly status: QuoteStatus;
}

// The admin's calls for quotes. Every call is a user action in the browser (the admin is client-rendered).
@Injectable({ providedIn: 'root' })
export class QuoteApi {
  private readonly api = inject(ApiClient);

  // One page of the list, newest first. `before` is the cursor the last page returned.
  async list(filters: QuoteFilters, before: string | null, limit?: number): Promise<Outcome<QuotePage>> {
    const params: Record<string, string> = {};
    if (filters.site) {
      params['site'] = filters.site;
    }
    if (filters.status) {
      params['status'] = filters.status;
    }
    if (filters.q.trim()) {
      params['q'] = filters.q.trim();
    }
    if (before) {
      params['before'] = before;
    }
    if (limit) {
      params['limit'] = String(limit);
    }
    return this.call(() => this.api.get<unknown>('quotes', params), parseQuotePage);
  }

  async get(site: string, quoteNumber: string): Promise<Outcome<QuoteDetail>> {
    if (!isQuoteRoute(site, quoteNumber)) {
      return { kind: 'not-found' };
    }
    return this.call(() => this.api.get<unknown>(`${site}/quotes/${quoteNumber}`), parseQuoteDetail);
  }

  // The catalog items that may be lines and the site's labor rate.
  async builder(site: string): Promise<Outcome<BuilderInfo>> {
    if (!isSite(site)) {
      return { kind: 'not-found' };
    }
    return this.call(() => this.api.get<unknown>(`${site}/quotes/builder`), parseBuilder);
  }

  // The API's prices for a set of lines. Writes nothing.
  async calculate(site: Site, quoteNumber: string, request: PriceRequest): Promise<Outcome<Calculation>> {
    if (!isQuoteRoute(site, quoteNumber)) {
      return { kind: 'not-found' };
    }
    return this.call(() => this.api.post<unknown>(`${site}/quotes/${quoteNumber}/calculate`, request), parseCalculation);
  }

  async saveLines(site: Site, quoteNumber: string, change: LinesChange): Promise<Outcome<QuoteDetail>> {
    if (!isQuoteRoute(site, quoteNumber)) {
      return { kind: 'not-found' };
    }
    return this.call(() => this.api.put<unknown>(`${site}/quotes/${quoteNumber}/lines`, change), parseQuoteDetail);
  }

  async move(site: Site, quoteNumber: string, change: StatusChange): Promise<Outcome<QuoteDetail>> {
    if (!isQuoteRoute(site, quoteNumber)) {
      return { kind: 'not-found' };
    }
    return this.call(() => this.api.patch<unknown>(`${site}/quotes/${quoteNumber}`, change), parseQuoteDetail);
  }

  private async call<T>(request: () => ReturnType<ApiClient['get']>, parse: (body: unknown) => T | null): Promise<Outcome<T>> {
    let body: unknown;
    try {
      body = await firstValueFrom(request());
    } catch (error) {
      return quoteFailureOf(error as ApiProblem);
    }
    const value = parse(body);
    return value === null ? { kind: 'failed', detail: UNREADABLE_ANSWER } : { kind: 'ok', value };
  }
}

// Like the consultation failures, except that a 400's messages are kept by their exact path (`lines[1].quantity`): a quote has
// as many fields as it has lines.
export function quoteFailureOf(problem: ApiProblem): ConsultationFailure {
  if (problem.status !== 400 || isOffline(problem)) {
    return failureOf(problem, []);
  }
  const byField: Record<string, string[]> = {};
  let hasOther = false;
  for (const [path, messages] of Object.entries(problem.errors ?? {})) {
    if (!KNOWN_PATH.test(path)) {
      hasOther = true;
      continue;
    }
    byField[path] = [...new Set(messages)];
  }
  return { kind: 'invalid', byField, other: hasOther || Object.keys(byField).length === 0 ? [UNREADABLE_CHANGE] : [] };
}
