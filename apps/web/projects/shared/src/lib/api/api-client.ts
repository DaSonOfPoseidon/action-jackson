import { isPlatformServer } from '@angular/common';
import { HttpClient, HttpErrorResponse, HttpEventType, HttpHeaders, HttpParams } from '@angular/common/http';
import { Injectable, PLATFORM_ID, inject, signal } from '@angular/core';
import { type Observable, catchError, filter, map, tap, throwError } from 'rxjs';
import { SITE_KEY } from '../sites/site-key';
import { type ApiProblem, isOffline, toApiProblem } from './api-problem';
import { parseAsOf } from './as-of';

// Each segment is a plain name. No empty segment (so no "//"), no "." or ".." segment, no query, no scheme: a call can
// only ever reach /api/<site>/<path> on this origin.
const PATH = /^(?!\.{1,2}(?:\/|$))[A-Za-z0-9_~-][A-Za-z0-9._~-]*(?:\/(?!\.{1,2}(?:\/|$))[A-Za-z0-9_~-][A-Za-z0-9._~-]*)*$/;

// The edge's header on an answer it wrote itself from its snapshot while the PC is down. The edge never sends it on a proxied answer.
const DATA_AS_OF = 'X-Data-As-Of';

// The edge's header on an answer it wrote itself while the PC is down and it queued the write (a 202 with `X-Queued: true`), and on the
// refusals it makes itself then (`X-Queued: false`). The header is untrusted: only a 202 with exactly the value `true` is a queued answer,
// but any answer that has it came from the edge, not the PC.
const QUEUED = 'X-Queued';

// Extra options of a call. Headers are added to the ones the client sets itself: Content-Type is never replaced.
export interface ApiRequestOptions {
  readonly headers?: Readonly<Record<string, string>>;
}

// An answer with what the call also knows about where it came from. `fromSnapshot` is true when the edge wrote the answer from its
// snapshot (it sent X-Data-As-Of) while the PC is down; `asOf` is that snapshot's instant, or null when the header was not exactly the
// edge's form (still a snapshot answer, with no time to show). `queued` is true when the edge kept a write while the PC is down: the
// status is 202 and X-Queued is exactly "true". A 202 without it, or the header on another status or with another value, is not queued.
// All three are of this answer only: keep them with the data they came with.
export interface ApiRead<T> {
  readonly body: T;
  readonly fromSnapshot: boolean;
  readonly asOf: Date | null;
  readonly queued: boolean;
}

// What an upload reports: how far the bytes have gone (while they are going), then the API's answer.
export type ApiUploadEvent<T> =
  | { readonly kind: 'progress'; readonly loaded: number; readonly total: number | undefined }
  | { readonly kind: 'done'; readonly body: T };

// A thin client for the same-origin API: /api/<site>/<path>. The edge proxies it to the PC, and answers a 503 problem
// when the PC is off. Failures are ApiProblems. `online` is the offline banner's input: a 503, a network failure or an answer the
// edge wrote itself (from its snapshot, X-Data-As-Of, or queued or refused for the queue, X-Queued) makes it false, and the next success from the PC makes it true again. Other failures (a 409, a validation error) leave it as it
// was, because the API did answer.
//
// It never calls the API while a page is prerendered (invariant 6): on the server every call fails at once, with no
// request. Pages call the API only from a user action in the browser.
@Injectable({ providedIn: 'root' })
export class ApiClient {
  private readonly http = inject(HttpClient);
  private readonly site = inject(SITE_KEY);
  private readonly server = isPlatformServer(inject(PLATFORM_ID));
  private readonly onlineState = signal(true);

  readonly online = this.onlineState.asReadonly();

  get<T>(path: string, params?: Record<string, string>): Observable<T> {
    return this.request<T>('GET', path, undefined, params);
  }

  post<T>(path: string, body: unknown, options?: ApiRequestOptions): Observable<T> {
    return this.request<T>('POST', path, body, undefined, options);
  }

  // Like get and post, but with where the answer came from (see ApiRead). The five reads the edge can answer from its snapshot use these.
  getRead<T>(path: string, params?: Record<string, string>): Observable<ApiRead<T>> {
    return this.requestRead<T>('GET', path, undefined, params);
  }

  postRead<T>(path: string, body: unknown, options?: ApiRequestOptions): Observable<ApiRead<T>> {
    return this.requestRead<T>('POST', path, body, undefined, options);
  }

  put<T>(path: string, body: unknown, options?: ApiRequestOptions): Observable<T> {
    return this.request<T>('PUT', path, body, undefined, options);
  }

  patch<T>(path: string, body: unknown, options?: ApiRequestOptions): Observable<T> {
    return this.request<T>('PATCH', path, body, undefined, options);
  }

  // A DELETE may carry a body (a json object), for a call that names the version it removes from.
  delete<T>(path: string, body?: unknown, options?: ApiRequestOptions): Observable<T> {
    return this.request<T>('DELETE', path, body, undefined, options);
  }

  // Sends a form (a file and its fields) as multipart. The body is a FormData, so no Content-Type is set here: the browser writes
  // it, with the boundary. Angular's own XSRF handling adds the antiforgery header to this POST like it does to the JSON writes.
  // The observable reports progress while the bytes go, then the answer; a failure is an ApiProblem, as for every call.
  // Upload progress needs the XHR backend (`withXhr()`, which `provideSite('admin')` sets): the fetch backend throws for it,
  // so only the admin app may call this.
  upload<T>(path: string, form: FormData): Observable<ApiUploadEvent<T>> {
    if (!PATH.test(path)) {
      throw new Error(`Invalid API path "${path}": use plain segments, such as "quotes/pricing".`);
    }
    if (this.server) {
      const problem: ApiProblem = { status: 0, title: 'Not available while the page is prerendered' };
      return throwError(() => problem);
    }
    return this.http.post<T>(`/api/${this.site}/${path}`, form, { observe: 'events', reportUploadProgress: true }).pipe(
      map((event): ApiUploadEvent<T> | null => {
        if (event.type === HttpEventType.UploadProgress) {
          return { kind: 'progress', loaded: event.loaded, total: event.total };
        }
        return event.type === HttpEventType.Response ? { kind: 'done', body: event.body as T } : null;
      }),
      filter((event): event is ApiUploadEvent<T> => event !== null),
      tap((event) => {
        if (event.kind === 'done') {
          this.onlineState.set(true);
        }
      }),
      catchError((error: unknown) => {
        const problem = toApiProblem(error);
        if (isOffline(problem)) {
          this.onlineState.set(false);
        }
        return throwError(() => problem);
      }),
    );
  }

  private request<T>(
    method: string,
    path: string,
    body?: unknown,
    params?: Record<string, string>,
    options?: ApiRequestOptions,
  ): Observable<T> {
    return this.requestRead<T>(method, path, body, params, options).pipe(map((read) => read.body));
  }

  private requestRead<T>(
    method: string,
    path: string,
    body?: unknown,
    params?: Record<string, string>,
    options?: ApiRequestOptions,
  ): Observable<ApiRead<T>> {
    if (!PATH.test(path)) {
      throw new Error(`Invalid API path "${path}": use plain segments, such as "quotes/pricing".`);
    }
    if (this.server) {
      const problem: ApiProblem = { status: 0, title: 'Not available while the page is prerendered' };
      return throwError(() => problem);
    }
    return this.http
      .request<T>(method, `/api/${this.site}/${path}`, {
        body,
        params: params ? new HttpParams({ fromObject: params }) : undefined,
        headers: headersOf(body, options),
        observe: 'response',
      })
      .pipe(
        // An answer the edge wrote itself while the PC is down (from its snapshot, with X-Data-As-Of, or a queued write or a refusal of one,
        // with X-Queued) is not the PC's: the banner stays on. Only an answer without those headers is the PC's own.
        tap((response) => this.onlineState.set(!fromEdge(response.headers))),
        map((response): ApiRead<T> => {
          const queued = response.status === 202 && isQueuedTrue(response.headers);
          if (!response.headers.has(DATA_AS_OF)) {
            return { body: response.body as T, fromSnapshot: false, asOf: null, queued };
          }
          // The header is untrusted: exactly one value, in the edge's own form, or no time at all.
          const values = response.headers.getAll(DATA_AS_OF) ?? [];
          return { body: response.body as T, fromSnapshot: true, asOf: values.length === 1 ? parseAsOf(values[0]) : null, queued };
        }),
        catchError((error: unknown) => {
          const problem = toApiProblem(error);
          // The edge's own refusals (a 400, a 429 of a read, a 409 or a 422 of a write) carry a header too: the PC is still the one that did not answer.
          if (isOffline(problem) || (error instanceof HttpErrorResponse && fromEdge(error.headers))) {
            this.onlineState.set(false);
          }
          return throwError(() => problem);
        }),
      );
  }
}

// True for an answer that has a header only the edge sends while the PC is down, whatever its value.
function fromEdge(headers: HttpHeaders): boolean {
  return headers.has(DATA_AS_OF) || headers.has(QUEUED);
}

// X-Queued is exactly one value, and it is "true".
function isQueuedTrue(headers: HttpHeaders): boolean {
  const values = headers.getAll(QUEUED);
  return values?.length === 1 && values[0] === 'true';
}

// A body is always json. The caller's headers come first, minus any Content-Type of theirs, so it cannot be replaced.
function headersOf(body: unknown, options?: ApiRequestOptions): HttpHeaders | undefined {
  let headers = new HttpHeaders();
  for (const [name, value] of Object.entries(options?.headers ?? {})) {
    if (name.toLowerCase() !== 'content-type') {
      headers = headers.set(name, value);
    }
  }
  if (body !== undefined) {
    headers = headers.set('Content-Type', 'application/json');
  }
  return headers.keys().length > 0 ? headers : undefined;
}
