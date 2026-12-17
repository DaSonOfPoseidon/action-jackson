// The links on a refused request's page. The email and phone come from a body that may have FAILED validation, which is why it was
// refused, so a link is made only for a plain value; anything else stays text. `mailto:` gets one address only (a `?bcc=` or a second
// recipient in it must never reach the mail app), `tel:` a number of 7 to 15 digits.

// Characters that would make a mailto: URL carry more than one plain address: header and field separators, encodings, and markup.
const NOT_IN_AN_ADDRESS = /[\s\u0000-\u001f\u007f-\u009f?&%,;:<>"]/;
const ONE_ADDRESS = /^[^@]+@[^@]+$/;

export function mailtoHref(email: string | null): string | null {
  if (email === null || NOT_IN_AN_ADDRESS.test(email) || !ONE_ADDRESS.test(email)) {
    return null;
  }
  // A character the check allows may still mean something in a URL (`#` starts a fragment, which would cut the recipient short), so
  // the address is percent-encoded; the `@` and `+` stay readable.
  return `mailto:${encodeURIComponent(email).replace(/%40/g, '@').replace(/%2B/gi, '+')}`;
}

// A number a phone can dial: digits and a leading plus only.
export function dialable(phone: string): string {
  return phone.replace(/[^0-9+]/g, '');
}

// A number written with digits, spaces and the usual marks (plus, parentheses, dots, hyphens) and nothing else.
const WRITTEN_AS_A_NUMBER = /^[0-9+\s().-]+$/;
const DIALABLE = /^\+?[0-9]{7,15}$/;

export function telHref(phone: string | null): string | null {
  if (phone === null || !WRITTEN_AS_A_NUMBER.test(phone)) {
    return null;
  }
  const number = dialable(phone);
  return DIALABLE.test(number) ? `tel:${number}` : null;
}
