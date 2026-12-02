import { type HttpTestingController } from '@angular/common/http/testing';

// The detail pages of the quote, the invoice and the appointment each carry the Files panel, which asks the API for the
// owner's files when the page is ready. The specs of those pages are about the page, so they answer that one call (with
// no files) before they check that no other call is open.
export function answerFiles(http: HttpTestingController): void {
  for (const request of http.match((r) => r.method === 'GET' && /\/attachments$/.test(r.url))) {
    request.flush({ items: [] });
  }
}
