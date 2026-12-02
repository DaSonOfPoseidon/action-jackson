import { Injectable, inject } from '@angular/core';
import { type ApiProblem, ApiClient, isOffline, mapFieldErrors } from '@aj/shared';
import { firstValueFrom } from 'rxjs';
import { type ConsultationFailure, type Outcome, failureOf } from '../consultations/consultation-api';
import { type Site } from '../consultations/consultation-models';
import { isQuoteRoute } from '../quotes/quote-models';
import {
  type InvoiceDetail,
  type InvoiceFilters,
  type InvoicePage,
  type InvoiceStatus,
  type PaymentMethod,
  isInvoiceRoute,
  parseInvoiceDetail,
  parseInvoicePage,
} from './invoice-models';

// The calls of the invoice pages answer like the consultation calls (Outcome): ok, or why not (offline, not found, a 409 with the
// API's sentence, field errors from a 400, rate limited, failed).

const UNREADABLE_ANSWER = 'The admin got an answer it could not read.';
const UNREADABLE_CHANGE = 'The change could not be read. Reload the invoice and try again.';

// The JSON paths of a 400 that the pages have a place for: the manage panel's fields and the payment form's. Anything else is not
// shown as it came: it becomes the one generic message.
export const CHANGE_FIELDS = ['status', 'dueOn', 'notes'] as const;
export const PAYMENT_FIELDS = ['amount', 'paidOn', 'method', 'reference', 'note'] as const;

const PAYMENT_ID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

// What a save of the manage panel sends: the status and version the admin saw (always), and what they changed.
export interface InvoiceChange {
  readonly expectedStatus: InvoiceStatus;
  // The detail's updatedAt, sent back exactly as it came: the invoice's version. The API refuses (409) a save made on an older one.
  readonly expectedUpdatedAt: string;
  readonly status?: InvoiceStatus;
  readonly dueOn?: string;
  readonly notes?: string;
}

// What recording a payment sends. The amount is the number the admin typed, never computed from the balance.
export interface PaymentRequest {
  readonly expectedUpdatedAt: string;
  readonly amount: number;
  readonly paidOn: string;
  readonly method: PaymentMethod;
  readonly reference?: string;
  readonly note?: string;
}

// The admin's calls for invoices. Every call is a user action in the browser (the admin is client-rendered).
@Injectable({ providedIn: 'root' })
export class InvoiceApi {
  private readonly api = inject(ApiClient);

  // One page of the list, newest first. `before` is the cursor the last page returned.
  async list(filters: InvoiceFilters, before: string | null, limit?: number): Promise<Outcome<InvoicePage>> {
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
    return this.call(() => this.api.get<unknown>('invoices', params), parseInvoicePage);
  }

  async get(site: string, invoiceNumber: string): Promise<Outcome<InvoiceDetail>> {
    if (!isInvoiceRoute(site, invoiceNumber)) {
      return { kind: 'not-found' };
    }
    return this.call(() => this.api.get<unknown>(`${site}/invoices/${invoiceNumber}`), parseInvoiceDetail);
  }

  // Makes the invoice of a quote, from the quote's status and version as the admin saw them. The API copies the quote's lines and
  // amounts: nothing is sent but the version.
  async createFromQuote(site: Site, quoteNumber: string, expectedStatus: string, expectedUpdatedAt: string): Promise<Outcome<InvoiceDetail>> {
    if (!isQuoteRoute(site, quoteNumber)) {
      return { kind: 'not-found' };
    }
    return this.call(
      () => this.api.post<unknown>(`${site}/quotes/${quoteNumber}/invoice`, { expectedStatus, expectedUpdatedAt }),
      parseInvoiceDetail,
      [],
    );
  }

  async save(site: Site, invoiceNumber: string, change: InvoiceChange): Promise<Outcome<InvoiceDetail>> {
    if (!isInvoiceRoute(site, invoiceNumber)) {
      return { kind: 'not-found' };
    }
    return this.call(() => this.api.patch<unknown>(`${site}/invoices/${invoiceNumber}`, change), parseInvoiceDetail, CHANGE_FIELDS);
  }

  async addPayment(site: Site, invoiceNumber: string, payment: PaymentRequest): Promise<Outcome<InvoiceDetail>> {
    if (!isInvoiceRoute(site, invoiceNumber)) {
      return { kind: 'not-found' };
    }
    return this.call(() => this.api.post<unknown>(`${site}/invoices/${invoiceNumber}/payments`, payment), parseInvoiceDetail, PAYMENT_FIELDS);
  }

  async removePayment(site: Site, invoiceNumber: string, paymentId: string, expectedUpdatedAt: string): Promise<Outcome<InvoiceDetail>> {
    if (!isInvoiceRoute(site, invoiceNumber) || !PAYMENT_ID.test(paymentId)) {
      return { kind: 'not-found' };
    }
    return this.call(
      () => this.api.delete<unknown>(`${site}/invoices/${invoiceNumber}/payments/${paymentId}`, { expectedUpdatedAt }),
      parseInvoiceDetail,
      [],
    );
  }

  private async call<T>(
    request: () => ReturnType<ApiClient['get']>,
    parse: (body: unknown) => T | null,
    fields: readonly string[] = [],
  ): Promise<Outcome<T>> {
    let body: unknown;
    try {
      body = await firstValueFrom(request());
    } catch (error) {
      return invoiceFailureOf(error as ApiProblem, fields);
    }
    const value = parse(body);
    return value === null ? { kind: 'failed', detail: UNREADABLE_ANSWER } : { kind: 'ok', value };
  }
}

// Like the consultation failures, with this page's fields and words: a 400's messages go to the fields the page has a place for, and
// anything else is the one generic message. A 409's sentence is always the API's own.
export function invoiceFailureOf(problem: ApiProblem, fields: readonly string[]): ConsultationFailure {
  if (problem.status !== 400 || isOffline(problem)) {
    return failureOf(problem, fields);
  }
  const sorted = mapFieldErrors(problem.errors, fields, UNREADABLE_CHANGE);
  const nothing = Object.keys(sorted.byField).length === 0 && sorted.other.length === 0;
  return { kind: 'invalid', byField: sorted.byField, other: nothing ? [UNREADABLE_CHANGE] : sorted.other };
}
