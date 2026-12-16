import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { ApiClient } from '../api/api-client';
import { SOCIALS } from '../sites/socials';

// The short sentence a form prints in its own place when a submit or a read cannot reach the API.
export const OFFLINE_COPY =
  "We can't reach our booking system right now. You can still browse; please try again later.";

const EMAIL = SOCIALS.find((social) => social.key === 'email')!;

// What the page banner says. True whether or not the edge holds a snapshot: while the PC is down the edge keeps a consultation request
// (and a booking the forms say so for) and answers it once the PC is back, and every other request may not go through. It promises no
// phone (the sites publish none), and no email being sent.
// The address is the socials list's email, linked; this is the text before it, and the text as a reader gets it is OFFLINE_BANNER_TEXT.
export const OFFLINE_BANNER_LEAD =
  "We can't reach our booking system right now. You can still browse and send us a consultation request, and we'll answer once it's back. Other requests may not go through, so please try again later, or email us at";
export const OFFLINE_BANNER_TEXT = `${OFFLINE_BANNER_LEAD} ${EMAIL.label}.`;

// Shown while the API is unreachable (a 503 from the edge, or no answer). The live region is always in the page and
// only its text comes and goes, because a screen reader announces a change inside an existing region, not a region
// that appears with its text already in it. Forms put it next to their submit button; the page frame has one too.
@Component({
  selector: 'aj-offline-banner',
  changeDetection: ChangeDetectionStrategy.OnPush,
  styleUrl: './offline-banner.css',
  template: `
    <div class="region" role="status" aria-live="polite">
      @if (!api.online()) {
        <p class="notice">{{ lead }} <a [href]="email.href">{{ email.label }}</a>.</p>
      }
    </div>
  `,
})
export class OfflineBanner {
  protected readonly api = inject(ApiClient);
  protected readonly lead = OFFLINE_BANNER_LEAD;
  protected readonly email = EMAIL;
}
