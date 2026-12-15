// The events of the telemetry beacon and the rules that make them acceptable to POST /api/{site}/beacon (Core's
// BeaconValidator, documented in docs/reference/telemetry.md). A bad event makes the API refuse its whole batch, so the browser builds
// only events the API accepts: every builder here returns null instead of an event the API would refuse, and cuts
// text the way the API does.

export const METRICS = ['LCP', 'INP', 'CLS', 'FCP', 'TTFB'] as const;
export type Metric = (typeof METRICS)[number];

export type BeaconEvent =
  | { readonly type: 'view'; readonly path: string; readonly referrer?: string }
  | { readonly type: 'vital'; readonly path: string; readonly metric: Metric; readonly value: number }
  | { readonly type: 'error'; readonly path: string; readonly name: string; readonly message: string; readonly stack: string };

// The API's limits (BeaconLimits in Core).
export const MAX_EVENTS = 20;
export const MAX_BODY_BYTES = 16 * 1024;
const MAX_PATH = 512;
const MAX_NAME = 100;
const MAX_MESSAGE = 500;
const MAX_STACK = 4000;
const MAX_MILLISECONDS = 600_000;
const MAX_SHIFT = 100;

// C0, DEL and C1: what .NET's char.IsControl says.
const CONTROL = /[\u0000-\u001f\u007f-\u009f]/;
// A control character the API removes from error text: all of them but newline and tab.
const CONTROL_IN_TEXT = /[\u0000-\u0008\u000b-\u001f\u007f-\u009f]/;

const isHighSurrogate = (code: number) => code >= 0xd800 && code <= 0xdbff;
const isLowSurrogate = (code: number) => code >= 0xdc00 && code <= 0xdfff;

function wellFormed(text: string): boolean {
  for (let i = 0; i < text.length; i++) {
    const code = text.charCodeAt(i);
    if (isHighSurrogate(code) && isLowSurrogate(text.charCodeAt(i + 1))) {
      i++;
    } else if (isHighSurrogate(code) || isLowSurrogate(code)) {
      return false;
    }
  }
  return true;
}

// What the API accepts as a page's path: one leading slash (not two), no query or fragment, no control character, no
// lone surrogate, at most 512 characters.
export function isValidPath(path: string): boolean {
  return (
    path.length > 0 &&
    path.length <= MAX_PATH &&
    path[0] === '/' &&
    path[1] !== '/' &&
    !/[?#]/.test(path) &&
    !CONTROL.test(path) &&
    wellFormed(path)
  );
}

// A page's path from a location or a router URL: without the query and the fragment (both can hold tokens), with one
// leading slash and no trailing one (the edge serves "/about/" as "/about", and a view is counted once, not twice),
// or null when the API would refuse it.
export function toPath(raw: string | null | undefined): string | null {
  if (raw === null || raw === undefined) {
    return null;
  }
  const cut = raw.search(/[?#]/);
  let path = cut < 0 ? raw : raw.slice(0, cut);
  path = `/${path.replace(/^\/+/, '').replace(/\/+$/, '')}`;
  return isValidPath(path) ? path : null;
}

// At most `max` characters, as the API cuts error text: control characters other than newline and tab are removed, a
// lone surrogate becomes U+FFFD and a surrogate pair is never split by the cut. The query and fragment of any http(s)
// URL in the text are dropped too (an error message may quote the address of a request; the API stores no query string).
export function cleanText(text: string, max: number): string {
  const source = text.replace(/(https?:\/\/[^\s?#"'()<>]*)[?#][^\s"'()<>]*/gi, '$1');
  let out = '';
  for (let i = 0; i < source.length && out.length < max; i++) {
    const char = source[i] ?? '';
    const code = source.charCodeAt(i);
    if (isHighSurrogate(code)) {
      if (isLowSurrogate(source.charCodeAt(i + 1))) {
        if (out.length + 2 > max) {
          break;
        }
        out += char + (source[++i] ?? '');
      } else {
        out += '�';
      }
    } else if (isLowSurrogate(code)) {
      out += '�';
    } else if (!CONTROL_IN_TEXT.test(char)) {
      out += char;
    }
  }
  return out;
}

// The origin of an http or https referrer, or nothing. The API keeps only the host, so the path and the query of the
// address the visitor came from are never sent.
export function referrerOrigin(referrer: string): string | undefined {
  try {
    const url = new URL(referrer);
    return url.protocol === 'http:' || url.protocol === 'https:' ? url.origin : undefined;
  } catch {
    return undefined;
  }
}

export function viewEvent(path: string, referrer?: string): BeaconEvent | null {
  if (!isValidPath(path)) {
    return null;
  }
  return referrer ? { type: 'view', path, referrer } : { type: 'view', path };
}

// The value is 0 or more and at most 600000 (100 for CLS), as sent; the API rounds once to 3 decimals, and so does this.
export function vitalEvent(path: string, metric: Metric, value: number): BeaconEvent | null {
  const max = metric === 'CLS' ? MAX_SHIFT : MAX_MILLISECONDS;
  if (!isValidPath(path) || !Number.isFinite(value) || value < 0 || value > max) {
    return null;
  }
  return { type: 'vital', path, metric, value: Math.round(value * 1000) / 1000 };
}

function describe(error: unknown): { name: string; message: string; stack: string } {
  let name = 'Error';
  let message = '';
  let stack = '';
  try {
    if (error instanceof Error) {
      name = error.name;
      message = error.message;
      stack = typeof error.stack === 'string' ? error.stack : '';
    } else if (typeof error === 'string') {
      message = error;
    } else if (typeof error === 'object' && error !== null && typeof (error as { message?: unknown }).message === 'string') {
      message = (error as { message: string }).message;
    } else {
      message = String(error);
    }
  } catch {
    // A hostile value (a throwing getter or toString): report that something was thrown, nothing more.
    message = 'Unreadable error';
  }
  return { name, message, stack };
}

// An uncaught error. The API needs a name that is not blank, so a missing or blank one is "Error".
export function errorEvent(path: string, error: unknown): BeaconEvent | null {
  if (!isValidPath(path)) {
    return null;
  }
  const described = describe(error);
  const name = cleanText(typeof described.name === 'string' ? described.name : '', MAX_NAME);
  return {
    type: 'error',
    path,
    name: name.trim() === '' ? 'Error' : name,
    message: cleanText(typeof described.message === 'string' ? described.message : '', MAX_MESSAGE),
    stack: cleanText(typeof described.stack === 'string' ? described.stack : '', MAX_STACK),
  };
}
