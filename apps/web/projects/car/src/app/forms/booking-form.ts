import { DOCUMENT } from '@angular/common';
import { ChangeDetectionStrategy, Component, ElementRef, Injector, afterNextRender, computed, effect, inject, signal, untracked, viewChild } from '@angular/core';
import { FormField, form, maxLength, validate } from '@angular/forms/signals';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import {
  type ApiProblem,
  type OpenDay,
  ApiClient,
  FormStatus,
  IdempotencyKeys,
  type FormStatusState,
  OFFLINE_COPY,
  availabilityWindow,
  chicagoDate,
  formatAsOf,
  formatDay,
  formatTime,
  instantWhen,
  isOffline,
  mapFieldErrors,
  parseOpenDays,
  retryText,
} from '@aj/shared';
import { BOOKING, BOOKING_QUEUED } from '../data/booking-copy';
import { FIELDS, MESSAGES } from '../data/form-copy';
import { BOOKING_KINDS, CAR_CONSULT, CAR_INSTALL, CAR_LIMITS } from '../data/options';
import { CONTACT_EMAIL, DOCUMENT_NUMBER, type FieldInfo, FormErrors, durationWords, isNumber } from './form-support';

// What the page keeps while a visitor fills the form. Optional text is kept as typed and trimmed when it is sent.
interface BookingModel {
  quoteNumber: string;
  email: string;
  kind: string;
  phone: string;
  notes: string;
}

const EMPTY: BookingModel = { quoteNumber: '', email: '', kind: '', phone: '', notes: '' };

// Only the shape: something, an @, something, a dot, something. The API decides what is a valid address.
const EMAIL = /^[^\s@]+@[^\s@]+\.[^\s@]+$/;

// The install's length is asked for this long after the last change of the quote number or the email.
const LENGTH_DEBOUNCE_MS = 500;

// What the length call came to for one pair of quote number and email: the length, or why there is none. `key` is the pair.
type LengthResult =
  | { readonly key: string; readonly outcome: 'ok'; readonly minutes: number }
  // The API said no such quote (404), or refused the quote number or the email (400): `messages` are for those fields, by path. They
  // belong to this pair, so they show for as long as the page asks about this pair and go with it, not with the field's last edit.
  | { readonly key: string; readonly outcome: 'rejected'; readonly messages: Readonly<Record<string, readonly string[]>> }
  | { readonly key: string; readonly outcome: 'offline' }
  | { readonly key: string; readonly outcome: 'limited'; readonly retryAfter?: number }
  | { readonly key: string; readonly outcome: 'failed' };

// The open days of one window of one kind (and, for an install, one length), or why there are none. `key` is that request.
type SlotsResult =
  // `snapshot` is set when the edge wrote the answer from its snapshot (the PC is down): the snapshot's instant, or null when the
  // edge's header was not in its form. It lives in the answer it came with, so it never sits next to another request's days.
  | { readonly key: string; readonly state: 'ok'; readonly days: readonly OpenDay[]; readonly snapshot: { readonly asOf: Date | null } | null }
  | { readonly key: string; readonly state: 'offline' }
  | { readonly key: string; readonly state: 'limited'; readonly retryAfter?: number }
  | { readonly key: string; readonly state: 'failed' };

// What the confirmation shows of the 201: only what the answer really held. `queued` is set when the edge kept the request while the PC is down
// (a 202 with X-Queued: true): the view then says it is received and the time is not confirmed, with no reference.
interface Booked {
  readonly reference: string;
  readonly kindLabel: string;
  readonly starts: string;
  readonly ends: string;
  readonly queued: boolean;
}

// The length answer is untrusted input: a whole number of minutes in the contract's range, or no answer at all.
function parseLength(body: unknown): number | null {
  const minutes = (body as { durationMinutes?: unknown } | null)?.durationMinutes;
  const { min, max } = CAR_LIMITS.booking.durationMinutes;
  return isNumber(minutes) && Number.isInteger(minutes) && minutes >= min && minutes <= max ? minutes : null;
}

// The car booking form (POST /api/car/appointments): a quote's number and email, a consultation or an install, and a day and time
// chosen from the open ones (GET /api/car/availability). Its kinds and limits come from contracts/car-options.json.
//
// A consultation is one hour. An install takes as long as its quote says, and the page never works that out: it asks
// POST /api/car/appointments/length with the quote number and the email, 500 ms after the last change, one call for each settled
// pair, and shows the answer. No length, no days: the day picker of an install appears only with a current length, asks for open
// times of exactly that length, and the booking never carries a length of its own (the API reads it again).
//
// What decides the open times (the kind, the quote number and email of an install, the window) clears the chosen day and time, and
// so does a reload that fails: the open times are keyed by the request they answer, so a day that is not on the page is never sent.
// Days and times are Chicago time, the business's: the window of open days starts at today's date in Chicago, never the UTC date.
//
// The page is prerendered and calls no API while it renders. Each submit carries an Idempotency-Key that stays the same while the
// request is the same, so a retry after an offline answer that did reach the API books once; any change makes a new key.
@Component({
  selector: 'aj-booking-form',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [FormField, FormStatus, RouterLink],
  template: `
    @if (!sent()) {
      <form class="cform" method="post" novalidate (submit)="submit($event)" aria-labelledby="bf-title">
        <h2 id="bf-title" class="sr-only">{{ t.title }}</h2>

        <!-- The trap for bots: off screen (not display: none), out of the tab order and the accessibility tree. It is always sent. -->
        <div class="cf-trap" aria-hidden="true">
          <label for="bf-honeypot">{{ fields.honeypot }}</label>
          <input #honeypot id="bf-honeypot" type="text" name="honeypot" tabindex="-1" autocomplete="off" />
        </div>

        <p class="cf-note">
          {{ fields.requiredStart }} <span aria-hidden="true">*</span><span class="sr-only">{{ fields.asterisk }}</span>
          {{ fields.requiredEnd }}
        </p>

        <fieldset class="cf-set">
          <legend>
            <span class="cf-step" aria-hidden="true">1</span><span>{{ t.quoteLegend }}</span>
          </legend>
          <div class="cf-grid">
            <div class="cf-field">
              <label for="bf-quote-number">{{ t.quoteNumber }} <span aria-hidden="true">*</span></label>
              <input
                id="bf-quote-number"
                type="text"
                inputmode="numeric"
                autocomplete="off"
                aria-required="true"
                [formField]="f.quoteNumber"
                [attr.aria-invalid]="errors.invalid('quoteNumber')"
                [attr.aria-describedby]="errors.describedBy('quoteNumber', 'bf-quote-number-error')"
                (input)="changed('quoteNumber', 'kind')"
              />
              @if (errors.text('quoteNumber'); as text) {
                <p id="bf-quote-number-error" class="cf-error"><span class="sr-only">Error: </span>{{ text }}</p>
              }
            </div>
            <div class="cf-field">
              <label for="bf-email">{{ t.quoteEmail }} <span aria-hidden="true">*</span></label>
              <input
                id="bf-email"
                type="email"
                autocomplete="email"
                spellcheck="false"
                aria-required="true"
                [formField]="f.email"
                [attr.aria-invalid]="errors.invalid('email')"
                [attr.aria-describedby]="errors.describedBy('email', 'bf-email-error')"
                (input)="changed('email', 'quoteNumber', 'kind')"
              />
              @if (errors.text('email'); as text) {
                <p id="bf-email-error" class="cf-error"><span class="sr-only">Error: </span>{{ text }}</p>
              }
            </div>
          </div>
        </fieldset>

        <fieldset class="cf-set" [attr.aria-describedby]="errors.describedBy('kind', 'bf-kind-error')">
          <legend>
            <span class="cf-step" aria-hidden="true">2</span><span>{{ t.kindLegend }} <span aria-hidden="true">*</span></span>
          </legend>
          <div class="cf-choices">
            @for (option of kinds; track option.value; let i = $index) {
              <label class="cf-choice">
                <input type="radio" [id]="'bf-kind-' + i" [value]="option.value" [formField]="f.kind" (change)="changed('kind', 'quoteNumber')" />
                <span>
                  <span class="bf-kind-name">{{ option.label }}</span>
                  <span class="bf-kind-desc">{{ kindText[option.value] }}</span>
                </span>
              </label>
            }
          </div>
          @if (errors.text('kind'); as text) {
            <p id="bf-kind-error" class="cf-error"><span class="sr-only">Error: </span>{{ text }}</p>
          }
          @if (model().kind === consult) {
            <p class="bf-length">{{ t.consultLength }}</p>
          } @else if (model().kind === install) {
            <div class="bf-length" role="status" aria-live="polite">
              @switch (lengthPanel()) {
                @case ('ask') {
                  <p>{{ t.lengthAsk }}</p>
                }
                @case ('loading') {
                  <p>{{ t.lengthWaiting }}</p>
                }
                @case ('ok') {
                  <p>{{ t.length(lengthWords()) }}</p>
                }
                @case ('rejected') {
                  <p>{{ t.lengthRejected }}</p>
                }
                @case ('offline') {
                  <p>{{ offline }}</p>
                }
                @case ('limited') {
                  <p>{{ t.lengthLimited }}{{ lengthWait() }}</p>
                }
                @case ('failed') {
                  <p>{{ t.lengthUnavailable }}</p>
                }
              }
            </div>
            @if (lengthCanRetry()) {
              <button type="button" id="bf-length-retry" class="btn ghost bf-retry" (click)="retryLength()">{{ t.retry }}</button>
            }
          }
        </fieldset>

        <fieldset id="bf-slot" class="cf-set bf-slot" tabindex="-1" [attr.aria-describedby]="slotError() ? 'bf-slot-error' : null">
          <legend>
            <span class="cf-step" aria-hidden="true">3</span><span>{{ t.slotLegend }} <span aria-hidden="true">*</span></span>
          </legend>
          @if (!model().kind) {
            <p class="cf-hint">{{ t.slotChooseKind }}</p>
          } @else if (slotView() === null) {
            <p class="cf-hint">{{ t.slotNeedLength }}</p>
          } @else {
            <div class="bf-nav">
              <button type="button" id="bf-earlier" class="btn ghost" [disabled]="!hasEarlier()" (click)="move(-1)">{{ t.earlier }}</button>
              <p class="bf-window">{{ windowText() }}</p>
              <button type="button" id="bf-later" class="btn ghost" [disabled]="!hasLater()" (click)="move(1)">{{ t.later }}</button>
            </div>
            <div class="bf-slots-live" role="status" aria-live="polite">
              @switch (slotView()!.state) {
                @case ('loading') {
                  <p class="bf-slots-note">{{ t.loadingTimes }}</p>
                }
                @case ('offline') {
                  <p class="bf-slots-note">{{ offline }}</p>
                }
                @case ('limited') {
                  <p class="bf-slots-note">{{ t.tooMany }}{{ slotWait() }}</p>
                }
                @case ('failed') {
                  <p class="bf-slots-note">{{ t.timesUnavailable }}</p>
                }
                @case ('ok') {
                  @if (openDays().length === 0) {
                    <p class="bf-slots-note">{{ t.noTimes }}{{ hasLater() ? t.tryLater : '' }}</p>
                  }
                  @if (slotsNote(); as note) {
                    <p class="bf-slots-note">{{ note }}</p>
                  }
                }
              }
            </div>
            @if (slotsFailed()) {
              <button type="button" id="bf-slots-retry" class="btn ghost bf-retry" (click)="refreshSlots()">{{ t.retry }}</button>
            }
            @if (openDays().length > 0) {
              <ul class="bf-days" role="list">
                @for (day of openDays(); track day.date) {
                  <li>
                    <button type="button" class="bf-day" [id]="'bf-day-' + day.date" [attr.aria-pressed]="chosenDate() === day.date" (click)="chooseDay(day.date)">
                      {{ formatDay(day.date) }}
                    </button>
                  </li>
                }
              </ul>
              @if (chosenTimes().length > 0) {
                <fieldset class="bf-times">
                  <legend>{{ t.timesLegend(formatDay(chosenDate())) }}</legend>
                  <div class="bf-time-list">
                    @for (time of chosenTimes(); track time; let i = $index) {
                      <label class="cf-choice">
                        <input type="radio" name="bf-time" [id]="'bf-time-' + i" [attr.value]="time" [checked]="chosenTime() === time" (change)="chooseTime(time)" />
                        <span>{{ formatTime(time) }}</span>
                      </label>
                    }
                  </div>
                </fieldset>
              }
            }
          }
          @if (slotError(); as text) {
            <p id="bf-slot-error" class="cf-error bf-slot-error"><span class="sr-only">Error: </span>{{ text }}</p>
          }
        </fieldset>

        <fieldset class="cf-set">
          <legend>
            <span class="cf-step" aria-hidden="true">4</span><span>{{ t.moreLegend }} <span class="cf-optional">{{ fields.optional }}</span></span>
          </legend>
          <div class="cf-field">
            <label for="bf-phone">{{ t.phone }}</label>
            <input
              id="bf-phone"
              type="tel"
              autocomplete="tel"
              [formField]="f.phone"
              [attr.aria-invalid]="errors.invalid('phone')"
              [attr.aria-describedby]="errors.describedBy('phone', 'bf-phone-error')"
              (input)="errors.clear('phone')"
            />
            @if (errors.text('phone'); as text) {
              <p id="bf-phone-error" class="cf-error"><span class="sr-only">Error: </span>{{ text }}</p>
            }
          </div>
          <div class="cf-field bf-notes">
            <label for="bf-notes">{{ t.notes }}</label>
            <textarea
              id="bf-notes"
              rows="3"
              [formField]="f.notes"
              [attr.aria-invalid]="errors.invalid('notes')"
              [attr.aria-describedby]="errors.describedBy('notes', 'bf-notes-error')"
              (input)="errors.clear('notes')"
            ></textarea>
            @if (errors.text('notes'); as text) {
              <p id="bf-notes-error" class="cf-error"><span class="sr-only">Error: </span>{{ text }}</p>
            }
          </div>
        </fieldset>

        @if (!ready()) {
          <p class="cf-wait">
            {{ fields.needsScript }}
            <a [href]="contact.href">{{ contact.label }}</a>.
          </p>
        }
        <button #submitButton type="submit" class="btn cf-submit" [disabled]="!ready() || sending()">
          {{ sending() ? t.sending : t.submit }}
        </button>
      </form>
    }

    <aj-form-status class="cf-status" [state]="status()" [contact]="contactLine">
      @if (booked(); as appointment) {
        <div class="cf-sent">
          @if (appointment.queued) {
            <!-- The edge kept the request while the PC is down (a 202 with X-Queued): the time is not booked or confirmed, and there is no reference. -->
            <h2 #sentHeading tabindex="-1">{{ q.title }}</h2>
            <p class="cf-queued">{{ q.received(queuedWhat(appointment)) }}</p>
            <p class="cf-queued">{{ q.notConfirmed(!!appointment.starts) }}</p>
          } @else {
            <h2 #sentHeading tabindex="-1">{{ t.sentTitle }}</h2>
            @if (appointment.reference) {
              <p>{{ t.sentReference }} <strong class="cf-ref">{{ appointment.reference }}</strong>.</p>
              <p>{{ t.sentKeep }}</p>
            } @else {
              <p>{{ t.sentWithoutReference }}</p>
            }
            @if (appointment.kindLabel) {
              <p class="bf-kind-booked">{{ appointment.kindLabel }}</p>
            }
            @if (appointment.starts) {
              <dl class="bf-when">
                <div><dt>{{ t.starts }}</dt><dd>{{ appointment.starts }}</dd></div>
                @if (appointment.ends) {
                  <div><dt>{{ t.ends }}</dt><dd>{{ appointment.ends }}</dd></div>
                }
              </dl>
            }
          }
          <a class="btn ghost" routerLink="/">{{ t.home }}</a>
        </div>
      }
    </aj-form-status>
  `,
})
export class BookingForm {
  private readonly api = inject(ApiClient);
  private readonly injector = inject(Injector);
  private readonly document = inject(DOCUMENT);
  private readonly route = inject(ActivatedRoute);

  protected readonly t = BOOKING;
  protected readonly q = BOOKING_QUEUED;
  protected readonly fields = FIELDS;
  protected readonly kinds = BOOKING_KINDS;
  protected readonly kindText = BOOKING.kindText;
  protected readonly consult = CAR_CONSULT;
  protected readonly install = CAR_INSTALL;
  protected readonly offline = OFFLINE_COPY;
  protected readonly contact = CONTACT_EMAIL;
  protected readonly contactLine = MESSAGES.contact(CONTACT_EMAIL.label);
  protected readonly formatDay = formatDay;
  protected readonly formatTime = formatTime;

  protected readonly model = signal<BookingModel>({ ...EMPTY, ...this.prefill() });
  protected readonly f = form(this.model, (path) => {
    validate(path.quoteNumber, ({ value }) => (DOCUMENT_NUMBER.test(value().trim()) ? undefined : { kind: 'quoteNumber', message: BOOKING.quoteNumberMessage }));
    validate(path.email, ({ value }) => {
      const email = value().trim();
      if (!email) {
        return { kind: 'required', message: MESSAGES.email };
      }
      return EMAIL.test(email) ? undefined : { kind: 'email', message: MESSAGES.emailShape };
    });
    validate(path.kind, ({ value }) => (value() ? undefined : { kind: 'required', message: BOOKING.kindMessage }));
    maxLength(path.notes, CAR_LIMITS.booking.notesLength, { message: MESSAGES.length(CAR_LIMITS.booking.notesLength) });
  });

  // The page makes no API call and sends nothing until the app is running in the browser.
  protected readonly ready = signal(false);
  protected readonly sending = signal(false);
  protected readonly status = signal<FormStatusState>({ kind: 'idle' });
  protected readonly sent = signal(false);
  protected readonly booked = signal<Booked | null>(null);

  // The day it is in Chicago (the window of open days starts there) and which window of 31 days is on the page.
  private readonly today = signal(chicagoDate(new Date()));
  protected readonly windowIndex = signal(0);
  protected readonly chosenDate = signal('');
  protected readonly chosenTime = signal('');

  // The last answer of the length call, and of the open-times call. Each is for the request in its `key` and counts only while the
  // page still asks for that request: an answer for an earlier quote, email, kind or window is never shown as current.
  private readonly lengthResult = signal<LengthResult | null>(null);
  private readonly slots = signal<SlotsResult | null>(null);
  // Bumped for every change of what a call depends on: an answer of an older call finds a different number and is dropped.
  private lengthRequest = 0;
  private slotRequest = 0;

  // The Idempotency-Key of the request last sent: the same while the request is the same, a new one for any change.
  private readonly keys = new IdempotencyKeys();

  private readonly honeypot = viewChild<ElementRef<HTMLInputElement>>('honeypot');
  private readonly sentHeading = viewChild<ElementRef<HTMLElement>>('sentHeading');
  private readonly submitButton = viewChild<ElementRef<HTMLButtonElement>>('submitButton');

  // What the length of an install depends on: a valid quote number and email, for an install. Null otherwise.
  private readonly lengthKey = computed(() => {
    const model = this.model();
    const quoteNumber = model.quoteNumber.trim();
    const email = model.email.trim();
    return model.kind === CAR_INSTALL && DOCUMENT_NUMBER.test(quoteNumber) && EMAIL.test(email) ? JSON.stringify({ quoteNumber, email }) : null;
  });
  private readonly length = computed(() => {
    const result = this.lengthResult();
    return result !== null && result.key === this.lengthKey() ? result : null;
  });
  // The length of the install on the page, in minutes: only the API's answer for the quote and email on the page now.
  private readonly minutes = computed(() => {
    const length = this.length();
    return length?.outcome === 'ok' ? length.minutes : null;
  });
  protected readonly lengthWords = computed(() => (this.minutes() === null ? '' : durationWords(this.minutes()!)));
  protected readonly lengthPanel = computed<'ask' | 'loading' | LengthResult['outcome']>(() => {
    if (this.lengthKey() === null) {
      return 'ask';
    }
    return this.length()?.outcome ?? 'loading';
  });
  protected readonly lengthCanRetry = computed(() => ['offline', 'limited', 'failed'].includes(this.lengthPanel()));
  protected readonly lengthWait = computed(() => {
    const length = this.length();
    const wait = length?.outcome === 'limited' ? retryText(length.retryAfter) : '';
    return wait ? ` You can ${wait}.` : '';
  });

  // What the open-times request depends on, as text: a consultation by its kind, an install by its kind and its length. Null before
  // a kind is chosen, and for an install until its length is known: no length, no days.
  private readonly slotKey = computed(() => {
    const kind = this.model().kind;
    const index = this.windowIndex();
    if (kind === CAR_CONSULT) {
      return JSON.stringify({ kind, index });
    }
    const minutes = this.minutes();
    return kind === CAR_INSTALL && minutes !== null ? JSON.stringify({ kind, minutes, index }) : null;
  });
  // What the picker shows: nothing (no request yet), loading (no answer for this request yet) or the answer for this request.
  protected readonly slotView = computed<{ readonly state: 'loading' } | SlotsResult | null>(() => {
    const key = this.slotKey();
    if (key === null) {
      return null;
    }
    const slots = this.slots();
    return slots !== null && slots.key === key ? slots : { state: 'loading' };
  });
  protected readonly openDays = computed(() => {
    const view = this.slotView();
    return view?.state === 'ok' ? view.days : [];
  });
  // The sentence for open times the edge wrote from its snapshot: when they are from, in the business's time.
  protected readonly slotsNote = computed(() => {
    const view = this.slotView();
    if (view?.state !== 'ok' || view.snapshot === null) {
      return '';
    }
    return BOOKING.snapshotNote(view.snapshot.asOf ? formatAsOf(view.snapshot.asOf) : null);
  });
  protected readonly chosenTimes = computed(() => this.openDays().find((day) => day.date === this.chosenDate())?.starts ?? []);
  // The day and time on the screen: a chosen time counts only while its day is listed with it. Nothing else is ever sent.
  private readonly chosen = computed(() => (this.chosenTimes().includes(this.chosenTime()) ? { date: this.chosenDate(), time: this.chosenTime() } : null));
  protected readonly slotsFailed = computed(() => ['offline', 'limited', 'failed'].includes(this.slotView()?.state ?? ''));
  protected readonly hasEarlier = computed(() => this.windowIndex() > 0);
  protected readonly hasLater = computed(() => availabilityWindow(this.today(), this.windowIndex() + 1, CAR_LIMITS.booking.daysAhead) !== null);
  protected readonly windowText = computed(() => {
    const window = availabilityWindow(this.today(), this.windowIndex(), CAR_LIMITS.booking.daysAhead);
    return window ? `${formatDay(window.from)} to ${formatDay(window.to)}` : '';
  });
  protected readonly slotWait = computed(() => {
    const view = this.slotView();
    const wait = view?.state === 'limited' ? retryText(view.retryAfter) : '';
    return wait ? ` You can ${wait}.` : '';
  });

  // Every place an error can land, in the order of the page. The day and the time are rules of the picker (a choice is dropped when
  // the open times no longer list it); the phone has none of the client's: only what the API says about it.
  private readonly places: readonly FieldInfo[] = [
    { path: 'quoteNumber', id: 'bf-quote-number', label: BOOKING.quoteNumber, state: () => this.f.quoteNumber() },
    { path: 'email', id: 'bf-email', label: FIELDS.email, state: () => this.f.email() },
    { path: 'kind', id: 'bf-kind-0', label: BOOKING.kindLabel, state: () => this.f.kind() },
    { path: 'date', id: 'bf-slot', label: BOOKING.dayLabel, state: () => this.rule(BOOKING.dayMessage, () => !this.chosenDate()) },
    { path: 'time', id: 'bf-slot', label: BOOKING.timeLabel, state: () => this.rule(BOOKING.timeMessage, () => !!this.chosenDate() && !this.chosenTime()) },
    { path: 'phone', id: 'bf-phone', label: FIELDS.phone, state: () => ({ errors: () => [], touched: () => false }) },
    { path: 'notes', id: 'bf-notes', label: BOOKING.notes, state: () => this.f.notes() },
  ];
  // The length call's refusal is read from the answer for the pair on the page now (`length`), so it shows exactly while the panel says
  // it was rejected: an edit that leaves the trimmed pair the same keeps it, and a changed pair or another kind takes it off.
  protected readonly errors = new FormErrors(
    this.places,
    () => this.sending(),
    () => {
      const length = this.length();
      return length?.outcome === 'rejected' ? length.messages : {};
    },
  );

  // The day and time messages together, for the picker.
  protected readonly slotError = computed(() => [this.errors.text('date'), this.errors.text('time')].filter(Boolean).join(' '));

  constructor() {
    afterNextRender(() => {
      this.today.set(chicagoDate(new Date()));
      this.ready.set(true);
    });

    // Asks for the install's length once the quote number and the email have stayed the same for a moment. Nothing is asked before the
    // app runs, while the pair is not complete, or for a pair whose length is already here.
    effect((onCleanup) => {
      const key = this.lengthKey();
      // Every run is a change of the inputs (or the app starting): a request still out was for other inputs, so its answer is dropped.
      const id = ++this.lengthRequest;
      if (!this.ready() || key === null) {
        return;
      }
      if (untracked(this.lengthResult)?.outcome === 'ok' && untracked(this.lengthResult)?.key === key) {
        return;
      }
      const timer = setTimeout(() => void this.fetchLength(key, id), LENGTH_DEBOUNCE_MS);
      onCleanup(() => clearTimeout(timer));
    });

    // Asks for the open times when what they depend on changes, and drops the chosen day and time with it: they were chosen from
    // the open times of another request.
    effect(() => {
      const key = this.slotKey();
      const ready = this.ready();
      untracked(() => {
        this.clearChoice();
        if (ready && key !== null) {
          void this.loadSlots(key, false);
        }
      });
    });
  }

  // The quote number from ?quote= (only when it is eight digits), and the email the quote page left in the navigation state.
  // Neither is ever written into a URL by this page.
  private prefill(): Partial<BookingModel> {
    const prefill: Partial<BookingModel> = {};
    const quote = this.route.snapshot.queryParamMap.get('quote');
    if (quote !== null && DOCUMENT_NUMBER.test(quote)) {
      prefill.quoteNumber = quote;
    }
    try {
      const email = (this.document.defaultView?.history.state as { email?: unknown } | null)?.email;
      if (typeof email === 'string') {
        prefill.email = email;
      }
    } catch {
      // No history (the page is being prerendered): nothing to prefill.
    }
    return prefill;
  }

  // A message the picker has no field for: it shows once a submit was tried, or once the field is left.
  private rule(message: string, failing: () => boolean): ReturnType<FieldInfo['state']> {
    return { errors: () => (failing() ? [{ message }] : []), touched: () => false };
  }

  // An edit of what picks the quote or the kind makes the API's words about those fields, and about the day and time, out of date,
  // and the chosen day and time with them.
  protected changed(...paths: string[]): void {
    for (const path of [...paths, 'date', 'time']) {
      this.errors.clear(path);
    }
    this.clearChoice();
  }

  private clearChoice(): void {
    this.chosenDate.set('');
    this.chosenTime.set('');
  }

  // Asks for the install's length for the pair in `key`. The answer counts only if it is still the newest request.
  private async fetchLength(key: string, id: number): Promise<void> {
    let result: LengthResult;
    try {
      const minutes = parseLength(await firstValueFrom(this.api.post<unknown>('appointments/length', JSON.parse(key))));
      result = minutes === null ? { key, outcome: 'failed' } : { key, outcome: 'ok', minutes };
    } catch (error) {
      if (id !== this.lengthRequest) {
        return;
      }
      result = this.lengthFailure(key, error as ApiProblem);
    }
    if (id === this.lengthRequest) {
      this.lengthResult.set(result);
    }
  }

  // Why there is no length. A quote that does not match (404) or a number or email the API refuses (400) is said on its field: the
  // messages go in the result, and the fields read them from there.
  private lengthFailure(key: string, problem: ApiProblem): LengthResult {
    if (problem.status === 404 && problem.detail) {
      return { key, outcome: 'rejected', messages: { quoteNumber: [problem.detail] } };
    }
    if (problem.status === 400 && problem.errors) {
      const sorted = mapFieldErrors(problem.errors, ['quoteNumber', 'email'], MESSAGES.otherError);
      const messages = Object.fromEntries(Object.entries(sorted.byField).map(([path, list]) => [path, [list.join(' ')]]));
      return Object.keys(messages).length > 0 ? { key, outcome: 'rejected', messages } : { key, outcome: 'failed' };
    }
    if (problem.status === 429) {
      return { key, outcome: 'limited', retryAfter: problem.retryAfter };
    }
    return isOffline(problem) ? { key, outcome: 'offline' } : { key, outcome: 'failed' };
  }

  // The "Try again" button of the length: asks now, for the pair on the page.
  protected retryLength(): void {
    const key = untracked(this.lengthKey);
    if (key !== null) {
      void this.fetchLength(key, ++this.lengthRequest);
    }
  }

  // Asks for the open days of the window and kind in `key`. The answer counts only if it is still the newest request. A reload that
  // keeps the choice (after a refusal of the time) drops it when the answer no longer lists it; one that fails drops it at once.
  private async loadSlots(key: string, keepChoice: boolean): Promise<void> {
    const { kind, minutes, index } = JSON.parse(key) as { kind: string; minutes?: number; index: number };
    const id = ++this.slotRequest;
    this.today.set(chicagoDate(new Date()));
    const window = availabilityWindow(this.today(), index, CAR_LIMITS.booking.daysAhead);
    if (!window) {
      // The day moved on while the page was open and this window is now past the limit: start again from today.
      this.windowIndex.set(0);
      return;
    }
    this.slots.set(null);
    // An install asks for the length its quote has; a consultation asks for no length (the API refuses one).
    const params: Record<string, string> = { from: window.from, to: window.to, kind };
    if (minutes !== undefined) {
      params['durationMinutes'] = String(minutes);
    }
    try {
      const read = await firstValueFrom(this.api.getRead<unknown>('availability', params));
      const days = parseOpenDays(read.body);
      if (id !== this.slotRequest) {
        return;
      }
      this.slots.set({ key, state: 'ok', days, snapshot: read.fromSnapshot ? { asOf: read.asOf } : null });
      if (keepChoice) {
        this.dropChoiceNotListed(days);
      }
    } catch (error) {
      if (id !== this.slotRequest) {
        return;
      }
      const problem = error as ApiProblem;
      this.slots.set(
        problem.status === 429 ? { key, state: 'limited', retryAfter: problem.retryAfter } : isOffline(problem) ? { key, state: 'offline' } : { key, state: 'failed' },
      );
      this.clearChoice();
    }
  }

  // The chosen time goes when its day no longer lists it, and the chosen day when it is no longer open.
  private dropChoiceNotListed(days: readonly OpenDay[]): void {
    const day = days.find((open) => open.date === this.chosenDate());
    if (!day) {
      this.clearChoice();
    } else if (!day.starts.includes(this.chosenTime())) {
      this.chosenTime.set('');
    }
  }

  protected refreshSlots(): void {
    const key = untracked(this.slotKey);
    if (key !== null) {
      void this.loadSlots(key, true);
    }
  }

  protected move(step: number): void {
    this.windowIndex.update((index) => index + step);
  }

  protected chooseDay(date: string): void {
    if (this.chosenDate() !== date) {
      this.chosenDate.set(date);
      this.chosenTime.set('');
    }
    this.errors.clear('date');
    this.errors.clear('time');
  }

  protected chooseTime(time: string): void {
    this.chosenTime.set(time);
    this.errors.clear('date');
    this.errors.clear('time');
  }

  protected async submit(event: Event): Promise<void> {
    // Never a native submit: the request is sent below, or nothing is.
    event.preventDefault();
    // One request at a time: this runs again for a second click before the button shows it is disabled.
    if (!this.ready() || this.sending()) {
      return;
    }
    this.errors.tried();
    const problems = this.errors.summary();
    // A day and time that are not on the screen (the open times are loading again, or failed) are never sent: it is as if none was chosen.
    const chosen = this.chosen();
    if (problems.length > 0 || chosen === null) {
      const errors = problems.length > 0 ? problems : [{ fieldId: 'bf-slot', label: BOOKING.dayLabel, message: BOOKING.dayMessage }];
      this.status.set({ kind: 'invalid', errors, other: [] });
      return;
    }

    // The button is disabled while the request is out, and a browser moves focus off a control that becomes disabled. When the
    // keyboard was on the button, it goes back there once the button is on again (a failure leaves the form in place).
    const keyboardOnButton = this.submitButton()?.nativeElement === this.document.activeElement;
    this.sending.set(true);
    this.errors.sent();
    this.status.set({ kind: 'sending' });
    try {
      const body = this.payload(chosen);
      const read = await firstValueFrom(
        this.api.postRead<Record<string, unknown> | null>('appointments', body, { headers: { 'Idempotency-Key': this.keys.keyFor(body) } }),
      );
      this.booked.set(this.bookedFrom(read.body, read.queued));
      this.sent.set(true);
      this.status.set({ kind: 'sent' });
      afterNextRender(() => this.sentHeading()?.nativeElement.focus(), { injector: this.injector });
    } catch (error) {
      this.fail(error as ApiProblem);
    } finally {
      this.sending.set(false);
      if (keyboardOnButton && !this.sent() && this.status().kind !== 'invalid') {
        afterNextRender(() => this.submitButton()?.nativeElement.focus(), { injector: this.injector });
      }
    }
  }

  // The kind and the start of a request the edge queued, as the sentence says them; empty when the answer had neither.
  protected queuedWhat(booked: Booked): string {
    return [booked.kindLabel, booked.starts].filter(Boolean).join(', ');
  }

  private bookedFrom(answer: Record<string, unknown> | null, queued: boolean): Booked {
    // A queued answer has no reference, whatever its body says.
    const reference = !queued && typeof answer?.['reference'] === 'string' && DOCUMENT_NUMBER.test(answer['reference']) ? answer['reference'] : '';
    const answered = this.kinds.find((kind) => kind.value === answer?.['kind']);
    const kindLabel = (answered ?? this.kinds.find((kind) => kind.value === this.model().kind))?.label ?? '';
    const start = instantWhen(answer?.['startsAt']);
    const end = instantWhen(answer?.['endsAt']);
    const text = (instant: { date: string; time: string } | null): string => (instant ? `${instant.date}, ${instant.time} Central Time` : '');
    return { reference, kindLabel, starts: text(start), ends: start ? text(end) : '', queued };
  }

  // What the API accepts: text is trimmed, optional fields left empty are left out, and the trap field is always sent. There is
  // never a length: an install's is its quote's, which the API reads again, and a consultation's is one hour.
  private payload(chosen: { date: string; time: string }): object {
    const model = this.model();
    const text = (value: string): string | undefined => value.trim() || undefined;
    return {
      quoteNumber: model.quoteNumber.trim(),
      email: model.email.trim(),
      kind: model.kind,
      date: chosen.date,
      time: chosen.time,
      phone: text(model.phone),
      notes: text(model.notes),
      honeypot: this.honeypot()?.nativeElement.value ?? '',
    };
  }

  // What went wrong, said once. Field errors go on their fields (a day or time the API refused also refreshes the open times); a
  // refusal with its own sentence (no such quote, already booked, the time taken) shows that sentence, and a taken time refreshes
  // the list; a limit or an outage is a notice; the rest is a generic one. Everything typed stays.
  private fail(problem: ApiProblem): void {
    if ([404, 409, 422].includes(problem.status) && problem.detail) {
      this.status.set({ kind: 'failed', detail: problem.detail });
      if (problem.status === 409) {
        this.refreshOpenTimes();
      }
      return;
    }
    this.status.set(this.errors.statusFor(problem));
    if (this.errors.text('date') || this.errors.text('time')) {
      this.refreshOpenTimes();
    }
  }

  // After the API refused the time: what the page knows of the open times may be out of date, so the list is asked again, and an
  // install's length too, because the API reads it again inside every booking (the times or the vehicle's entries may have changed
  // since the page asked). A length that has changed changes the open times' request, which drops the choice and loads them again.
  private refreshOpenTimes(): void {
    const key = untracked(this.lengthKey);
    if (key !== null) {
      void this.fetchLength(key, ++this.lengthRequest);
    }
    this.refreshSlots();
  }
}
