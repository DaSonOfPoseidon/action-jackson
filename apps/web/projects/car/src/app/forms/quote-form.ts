import { DOCUMENT } from '@angular/common';
import { ChangeDetectionStrategy, Component, ElementRef, Injector, afterNextRender, computed, effect, inject, signal, untracked, viewChild } from '@angular/core';
import { FormField, form, maxLength, validate } from '@angular/forms/signals';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { type ApiProblem, ApiClient, FormStatus, type FormStatusState, formatAsOf } from '@aj/shared';
import { FIELDS, MESSAGES, QUOTE } from '../data/form-copy';
import { CAR_EQUIPMENT, CAR_LIMITS, CAR_QUOTE_KIND, CAR_SERVICES, WE_SUPPLY } from '../data/options';
import { CONTACT_EMAIL, CURRENCY, DOCUMENT_NUMBER, type FieldInfo, FormErrors, PRICE_DEBOUNCE_MS, isNumber, newestVehicleYear, parseYear } from './form-support';

// What the page keeps while a visitor fills the form. Optional text is kept as typed and trimmed when it is sent.
interface QuoteModel {
  name: string;
  email: string;
  phone: string;
  year: string;
  make: string;
  vehicleModel: string;
  trim: string;
  services: string[];
  equipment: string;
  description: string;
}

const EMPTY: QuoteModel = { name: '', email: '', phone: '', year: '', make: '', vehicleModel: '', trim: '', services: [], equipment: '', description: '' };

// The calculate answer, as the page shows it. Every number comes from the API: nothing here is added up or rounded.
interface PriceLine {
  readonly description: string;
  readonly quantity: number;
  readonly unitPrice: number;
  readonly lineTotal: number;
}

interface Price {
  readonly lines: readonly PriceLine[];
  readonly subtotal: number;
  readonly total: number;
  readonly deposit: number;
}

// What the API said of a body: a price, or that this one is a request. Null (in PriceResult) is no usable answer at all.
type Answer = { readonly kind: 'priced'; readonly price: Price } | { readonly kind: 'request' };

// Set when the edge wrote the answer from its snapshot (the PC is down): the snapshot's instant, or null when the edge's header was
// not in its form (still from the snapshot, with no time to show).
interface AnswerSnapshot {
  readonly asOf: Date | null;
}

// What the last request for a body came to: the body's key, and its answer (or null when it could not be priced or read). The
// snapshot is kept with the answer it came with, so a note never sits next to the answer of another request.
interface PriceResult {
  readonly key: string | null;
  readonly answer: Answer | null;
  readonly snapshot: AnswerSnapshot | null;
}

// The answer is untrusted input: a shape that is not exactly the contract's is no answer at all, never a price of 0. A quote that
// is not priced has `priced: false`; it carries no amount, and none is read from it.
function parseAnswer(body: unknown): Answer | null {
  const record = body as Record<string, unknown> | null;
  if (typeof record !== 'object' || record === null) {
    return null;
  }
  if (record['priced'] === false) {
    return { kind: 'request' };
  }
  if (record['priced'] !== true || !Array.isArray(record['lines'])) {
    return null;
  }
  const lines: PriceLine[] = [];
  for (const line of record['lines'] as unknown[]) {
    const item = line as Record<string, unknown> | null;
    if (typeof item !== 'object' || item === null || typeof item['description'] !== 'string' || !isNumber(item['quantity']) || !isNumber(item['unitPrice']) || !isNumber(item['lineTotal'])) {
      return null;
    }
    lines.push({ description: item['description'], quantity: item['quantity'], unitPrice: item['unitPrice'], lineTotal: item['lineTotal'] });
  }
  const { subtotal, total, deposit } = record;
  if (lines.length === 0 || !isNumber(subtotal) || !isNumber(total) || !isNumber(deposit)) {
    return null;
  }
  return { kind: 'priced', price: { lines, subtotal, total, deposit } };
}

// What the confirmation shows of the 201: the number, and what the API said of the price (only what it did send).
interface Created {
  readonly number: string;
  // The email the quote was made with, for the booking page to prefill (kept in the router's state, never in a URL).
  readonly email: string;
  // True for a quote that was priced, false for one that is a request, null when the answer said neither.
  readonly priced: boolean | null;
  readonly total: number | null;
  readonly deposit: number | null;
}

// The quote request form (POST /api/car/quotes, with a live price from POST /api/car/quotes/calculate). Its option lists and
// limits come from contracts/car-options.json, and its words from data/form-copy.ts.
//
// The browser never computes a price: every amount on the page is a number of an API answer, formatted and nothing more
// (invariant 4). While there is no answer for the inputs on the page (waiting, offline, any error), the panel says so: it never
// shows $0 and never an older answer as current. A car quote is a request we price, unless the vehicle is on the price list and we
// supply the parts; the API decides, and the panel only says what the API answered.
//
// Like the consultation form, the page is prerendered, calls no API while it renders, and keeps its submit button disabled until
// the app runs. Client checks state only what the contract says; the formats are the API's, shown from its 400.
@Component({
  selector: 'aj-quote-form',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [FormField, FormStatus, RouterLink],
  template: `
    @if (!sent()) {
      <form class="cform" method="post" novalidate (submit)="submit($event)" aria-labelledby="qf-title">
        <h2 id="qf-title" class="sr-only">{{ t.title }}</h2>

        <!-- The trap for bots: off screen (not display: none), out of the tab order and the accessibility tree. It is always sent. -->
        <div class="cf-trap" aria-hidden="true">
          <label for="qf-honeypot">{{ fields.honeypot }}</label>
          <input #honeypot id="qf-honeypot" type="text" name="honeypot" tabindex="-1" autocomplete="off" />
        </div>

        <p class="cf-note">
          {{ fields.requiredStart }} <span aria-hidden="true">*</span><span class="sr-only">{{ fields.asterisk }}</span>
          {{ fields.requiredEnd }}
        </p>

        <fieldset class="cf-set">
          <legend>
            <span class="cf-step" aria-hidden="true">1</span><span>{{ fields.vehicleLegend }}</span>
          </legend>
          <div class="cf-grid">
            <div class="cf-field">
              <label for="qf-year">{{ fields.year }} <span aria-hidden="true">*</span></label>
              <input
                id="qf-year"
                type="text"
                inputmode="numeric"
                autocomplete="off"
                aria-required="true"
                [formField]="f.year"
                [attr.aria-invalid]="errors.invalid('vehicle.year')"
                [attr.aria-describedby]="errors.describedBy('vehicle.year', 'qf-year-error', 'qf-year-hint')"
                (input)="errors.clear('vehicle.year')"
              />
              <p id="qf-year-hint" class="cf-hint">{{ fields.yearHint }}</p>
              @if (errors.text('vehicle.year'); as text) {
                <p id="qf-year-error" class="cf-error"><span class="sr-only">Error: </span>{{ text }}</p>
              }
            </div>
            <div class="cf-field">
              <label for="qf-make">{{ fields.make }} <span aria-hidden="true">*</span></label>
              <input
                id="qf-make"
                type="text"
                autocomplete="off"
                aria-required="true"
                [formField]="f.make"
                [attr.aria-invalid]="errors.invalid('vehicle.make')"
                [attr.aria-describedby]="errors.describedBy('vehicle.make', 'qf-make-error')"
                (input)="errors.clear('vehicle.make')"
              />
              @if (errors.text('vehicle.make'); as text) {
                <p id="qf-make-error" class="cf-error"><span class="sr-only">Error: </span>{{ text }}</p>
              }
            </div>
            <div class="cf-field">
              <label for="qf-model">{{ fields.model }} <span aria-hidden="true">*</span></label>
              <input
                id="qf-model"
                type="text"
                autocomplete="off"
                aria-required="true"
                [formField]="f.vehicleModel"
                [attr.aria-invalid]="errors.invalid('vehicle.model')"
                [attr.aria-describedby]="errors.describedBy('vehicle.model', 'qf-model-error')"
                (input)="errors.clear('vehicle.model')"
              />
              @if (errors.text('vehicle.model'); as text) {
                <p id="qf-model-error" class="cf-error"><span class="sr-only">Error: </span>{{ text }}</p>
              }
            </div>
            <div class="cf-field">
              <label for="qf-trim">{{ fields.trim }} <span class="cf-optional">{{ fields.optional }}</span></label>
              <input
                id="qf-trim"
                type="text"
                autocomplete="off"
                [formField]="f.trim"
                [attr.aria-invalid]="errors.invalid('vehicle.trim')"
                [attr.aria-describedby]="errors.describedBy('vehicle.trim', 'qf-trim-error')"
                (input)="errors.clear('vehicle.trim')"
              />
              @if (errors.text('vehicle.trim'); as text) {
                <p id="qf-trim-error" class="cf-error"><span class="sr-only">Error: </span>{{ text }}</p>
              }
            </div>
          </div>
        </fieldset>

        <fieldset class="cf-set" [attr.aria-describedby]="errors.describedBy('services', 'qf-services-error', 'qf-services-hint')">
          <legend>
            <span class="cf-step" aria-hidden="true">2</span><span>{{ t.servicesLegend }} <span aria-hidden="true">*</span></span>
          </legend>
          <p id="qf-services-hint" class="cf-hint">{{ t.servicesHint }}</p>
          <div class="cf-choices">
            @for (option of services; track option.value; let i = $index) {
              <label class="cf-choice">
                <input
                  type="checkbox"
                  [id]="'qf-service-' + i"
                  [value]="option.value"
                  [checked]="model().services.includes(option.value)"
                  (change)="toggle(option.value, $event); errors.clear('services')"
                />
                <span>{{ option.label }}</span>
              </label>
            }
          </div>
          @if (errors.text('services'); as text) {
            <p id="qf-services-error" class="cf-error"><span class="sr-only">Error: </span>{{ text }}</p>
          }
        </fieldset>

        <fieldset class="cf-set" [attr.aria-describedby]="errors.describedBy('equipment', 'qf-equipment-error')">
          <legend>
            <span class="cf-step" aria-hidden="true">3</span><span>{{ t.equipmentLegend }} <span aria-hidden="true">*</span></span>
          </legend>
          <div class="cf-choices">
            @for (option of equipment; track option.value; let i = $index) {
              <label class="cf-choice">
                <input type="radio" [id]="'qf-equipment-' + i" [value]="option.value" [formField]="f.equipment" (change)="errors.clear('equipment')" />
                <span>{{ option.label }}</span>
              </label>
            }
          </div>
          @if (errors.text('equipment'); as text) {
            <p id="qf-equipment-error" class="cf-error"><span class="sr-only">Error: </span>{{ text }}</p>
          }
        </fieldset>

        <section class="qf-price" aria-labelledby="qf-price-title">
          <h3 id="qf-price-title">{{ t.priceHeading }}</h3>
          @switch (panel().kind) {
            @case ('none') {
              <p class="qf-price-note">{{ t.priceNone }}</p>
            }
            @case ('updating') {
              <p class="qf-price-note">{{ t.priceUpdating }}</p>
            }
            @case ('error') {
              <p class="qf-price-note">{{ t.priceUnavailable }}</p>
              <button type="button" class="btn ghost qf-price-retry" (click)="retryPrice()">{{ t.priceRetry }}</button>
            }
            @case ('request') {
              <p class="qf-price-note">{{ t.priceRequest }}</p>
              @if (ownParts()) {
                <p class="qf-price-note">{{ t.priceOwnParts }}</p>
              }
              @if (snapshotNote(); as note) {
                <p class="qf-price-note qf-price-asof">{{ note }}</p>
              }
            }
            @case ('priced') {
              @let price = okPrice()!;
              <ul class="qf-price-lines" role="list">
                @for (line of price.lines; track $index) {
                  <li>
                    <span class="qf-line-name">{{ line.description }}</span>
                    <span class="qf-line-math">{{ line.quantity }} × {{ money(line.unitPrice) }}</span>
                    <span class="qf-line-total">{{ money(line.lineTotal) }}</span>
                  </li>
                }
              </ul>
              <dl class="qf-sum">
                @if (price.subtotal !== price.total) {
                  <div class="qf-sum-row" data-row="subtotal"><dt>{{ t.subtotal }}</dt><dd>{{ money(price.subtotal) }}</dd></div>
                }
                <div class="qf-sum-row qf-sum-main" data-row="total"><dt>{{ t.total }}</dt><dd>{{ money(price.total) }}</dd></div>
                @if (price.deposit > 0) {
                  <div class="qf-sum-row" data-row="deposit"><dt>{{ t.deposit }}</dt><dd>{{ money(price.deposit) }}</dd></div>
                }
              </dl>
              @if (snapshotNote(); as note) {
                <p class="qf-price-note qf-price-asof">{{ note }}</p>
              }
            }
          }
          <!-- The one thing a screen reader hears about the price: the settled answer, once per answer, never while it updates. -->
          <p class="sr-only qf-price-announce" role="status" aria-live="polite">{{ announcement() }}</p>
        </section>

        <fieldset class="cf-set">
          <legend>
            <span class="cf-step" aria-hidden="true">4</span><span>{{ t.descriptionLegend }} <span class="cf-optional">{{ fields.optional }}</span></span>
          </legend>
          <div class="cf-field">
            <label for="qf-description">{{ t.descriptionLabel }}</label>
            <textarea
              id="qf-description"
              rows="5"
              [formField]="f.description"
              [attr.aria-invalid]="errors.invalid('description')"
              [attr.aria-describedby]="errors.describedBy('description', 'qf-description-error')"
              (input)="errors.clear('description')"
            ></textarea>
            @if (errors.text('description'); as text) {
              <p id="qf-description-error" class="cf-error"><span class="sr-only">Error: </span>{{ text }}</p>
            }
          </div>
        </fieldset>

        <fieldset class="cf-set">
          <legend>
            <span class="cf-step" aria-hidden="true">5</span><span>{{ fields.contactLegend }}</span>
          </legend>
          <div class="cf-grid">
            <div class="cf-field">
              <label for="qf-name">{{ fields.name }} <span aria-hidden="true">*</span></label>
              <input
                id="qf-name"
                type="text"
                autocomplete="name"
                aria-required="true"
                [formField]="f.name"
                [attr.aria-invalid]="errors.invalid('customer.name')"
                [attr.aria-describedby]="errors.describedBy('customer.name', 'qf-name-error')"
                (input)="errors.clear('customer.name')"
              />
              @if (errors.text('customer.name'); as text) {
                <p id="qf-name-error" class="cf-error"><span class="sr-only">Error: </span>{{ text }}</p>
              }
            </div>
            <div class="cf-field">
              <label for="qf-email">{{ fields.email }} <span aria-hidden="true">*</span></label>
              <input
                id="qf-email"
                type="email"
                autocomplete="email"
                spellcheck="false"
                aria-required="true"
                [formField]="f.email"
                [attr.aria-invalid]="errors.invalid('customer.email')"
                [attr.aria-describedby]="errors.describedBy('customer.email', 'qf-email-error')"
                (input)="errors.clear('customer.email')"
              />
              @if (errors.text('customer.email'); as text) {
                <p id="qf-email-error" class="cf-error"><span class="sr-only">Error: </span>{{ text }}</p>
              }
            </div>
          </div>
          <div class="cf-field">
            <label for="qf-phone">{{ fields.phone }} <span class="cf-optional">{{ fields.optional }}</span></label>
            <input
              id="qf-phone"
              type="tel"
              autocomplete="tel"
              [formField]="f.phone"
              [attr.aria-invalid]="errors.invalid('customer.phone')"
              [attr.aria-describedby]="errors.describedBy('customer.phone', 'qf-phone-error')"
              (input)="errors.clear('customer.phone')"
            />
            @if (errors.text('customer.phone'); as text) {
              <p id="qf-phone-error" class="cf-error"><span class="sr-only">Error: </span>{{ text }}</p>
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
      @if (created(); as quote) {
        <div class="cf-sent">
          <h2 #sentHeading tabindex="-1">{{ t.sentTitle }}</h2>
          @if (quote.number) {
            <p>{{ t.sentNumber }} <strong class="cf-ref qf-number">{{ quote.number }}</strong>.</p>
            <p>{{ t.sentKeep }}</p>
          } @else {
            <p>{{ t.sentWithoutNumber }}</p>
          }
          @if (quote.priced === false) {
            <p>{{ t.sentRequest }}</p>
          }
          @if (quote.total !== null) {
            <p class="qf-amount">{{ t.total }} <strong>{{ money(quote.total) }}</strong></p>
          }
          @if (quote.deposit !== null && quote.deposit > 0) {
            <p class="qf-amount">{{ t.deposit }} <strong>{{ money(quote.deposit) }}</strong></p>
          }
          @if (quote.number) {
            <a class="btn" routerLink="/book" [queryParams]="{ quote: quote.number }" [state]="{ email: quote.email }">{{ t.book }}</a>
          }
          <a class="btn ghost" routerLink="/">{{ t.home }}</a>
        </div>
      }
    </aj-form-status>
  `,
})
export class QuoteForm {
  private readonly api = inject(ApiClient);
  private readonly injector = inject(Injector);
  private readonly document = inject(DOCUMENT);

  protected readonly t = QUOTE;
  protected readonly fields = FIELDS;
  protected readonly services = CAR_SERVICES;
  protected readonly equipment = CAR_EQUIPMENT;
  protected readonly contact = CONTACT_EMAIL;
  protected readonly contactLine = MESSAGES.contact(CONTACT_EMAIL.label);

  protected readonly model = signal<QuoteModel>({ ...EMPTY });
  protected readonly f = form(this.model, (path) => {
    validate(path.name, ({ value }) => (value().trim() ? undefined : { kind: 'required', message: MESSAGES.name }));
    validate(path.email, ({ value }) => {
      const email = value().trim();
      if (!email) {
        return { kind: 'required', message: MESSAGES.email };
      }
      // Only the shape: something, an @, something, a dot, something. The API decides what is a valid address.
      return /^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(email) ? undefined : { kind: 'email', message: MESSAGES.emailShape };
    });
    validate(path.year, ({ value }) => {
      const newest = newestVehicleYear();
      const year = parseYear(value());
      return year !== null && year >= CAR_LIMITS.vehicleYearMin && year <= newest
        ? undefined
        : { kind: 'range', message: MESSAGES.year(CAR_LIMITS.vehicleYearMin, newest) };
    });
    validate(path.make, ({ value }) => (value().trim() ? undefined : { kind: 'required', message: MESSAGES.make }));
    maxLength(path.make, CAR_LIMITS.make.max, { message: MESSAGES.length(CAR_LIMITS.make.max) });
    validate(path.vehicleModel, ({ value }) => (value().trim() ? undefined : { kind: 'required', message: MESSAGES.model }));
    maxLength(path.vehicleModel, CAR_LIMITS.model.max, { message: MESSAGES.length(CAR_LIMITS.model.max) });
    maxLength(path.trim, CAR_LIMITS.trim.max, { message: MESSAGES.length(CAR_LIMITS.trim.max) });
    validate(path.services, ({ value }) => (value().length > 0 ? undefined : { kind: 'required', message: MESSAGES.service }));
    validate(path.equipment, ({ value }) => (value() ? undefined : { kind: 'required', message: MESSAGES.equipment }));
    maxLength(path.description, CAR_LIMITS.textLength, { message: MESSAGES.length(CAR_LIMITS.textLength) });
  });

  // The page makes no API call and sends nothing until the app is running in the browser.
  protected readonly ready = signal(false);
  protected readonly sending = signal(false);
  protected readonly status = signal<FormStatusState>({ kind: 'idle' });
  protected readonly sent = signal(false);
  protected readonly created = signal<Created | null>(null);

  private readonly honeypot = viewChild<ElementRef<HTMLInputElement>>('honeypot');
  private readonly sentHeading = viewChild<ElementRef<HTMLElement>>('sentHeading');
  private readonly submitButton = viewChild<ElementRef<HTMLButtonElement>>('submitButton');

  // What can be asked for a price: the vehicle (a year in the contract's range, a make and a model of the contract's lengths, a
  // trim of its length), at least one service and an equipment answer. Null otherwise (nothing to price yet, or a field the visitor
  // is still fixing), and null once the quote is sent.
  private readonly priceBody = computed(() => {
    if (this.sent()) {
      return null;
    }
    const model = this.model();
    const year = parseYear(model.year);
    const make = model.make.trim();
    const vehicleModel = model.vehicleModel.trim();
    const trim = model.trim.trim();
    const services = this.chosenServices(model);
    if (
      year === null ||
      year < CAR_LIMITS.vehicleYearMin ||
      year > newestVehicleYear() ||
      make === '' ||
      make.length > CAR_LIMITS.make.max ||
      vehicleModel === '' ||
      vehicleModel.length > CAR_LIMITS.model.max ||
      trim.length > CAR_LIMITS.trim.max ||
      services.length < CAR_LIMITS.services.min ||
      services.length > CAR_LIMITS.services.max ||
      !this.equipment.some((option) => option.value === model.equipment)
    ) {
      return null;
    }
    return { vehicle: { year, make, model: vehicleModel, ...(trim ? { trim } : {}) }, services, equipment: model.equipment };
  });
  // A string, so the effect below runs again only when the body really changed, not on every key elsewhere in the form.
  private readonly priceKey = computed(() => {
    const body = this.priceBody();
    return body === null ? null : JSON.stringify(body);
  });

  // The last answer for a body (or its failure). It is shown only while it is for the body on the page.
  private readonly priceResult = signal<PriceResult>({ key: null, answer: null, snapshot: null });
  // Bumped for every change of the body, a return to an answered one included: an answer of an older request finds a different
  // number and is dropped.
  private requestId = 0;

  protected readonly panel = computed<{ kind: 'none' } | { kind: 'updating' } | { kind: 'error' } | { kind: 'request' } | { kind: 'priced'; price: Price }>(() => {
    const key = this.priceKey();
    if (key === null) {
      return { kind: 'none' };
    }
    const result = this.priceResult();
    if (result.key !== key) {
      return { kind: 'updating' };
    }
    if (result.answer === null) {
      return { kind: 'error' };
    }
    return result.answer.kind === 'priced' ? { kind: 'priced', price: result.answer.price } : { kind: 'request' };
  });

  // The sentence for an answer the edge wrote from its snapshot (priced or a request): when it is from, in the business's time.
  // Nothing for the PC's own answer, and nothing while the panel waits for another answer or has none (it is not for the inputs now).
  protected readonly snapshotNote = computed(() => {
    const kind = this.panel().kind;
    if (kind !== 'priced' && kind !== 'request') {
      return '';
    }
    const snapshot = this.priceResult().snapshot;
    return snapshot === null ? '' : QUOTE.snapshotNote(snapshot.asOf ? formatAsOf(snapshot.asOf) : null);
  });

  protected readonly okPrice = computed(() => {
    const panel = this.panel();
    return panel.kind === 'priced' ? panel.price : null;
  });

  // True for a request that is one by the equipment answer alone: any answer but "we supply the parts" is always a request.
  protected readonly ownParts = computed(() => this.model().equipment !== WE_SUPPLY);

  // What a screen reader hears: the settled answer. Nothing while the price is updating.
  protected readonly announcement = computed(() => {
    const panel = this.panel();
    switch (panel.kind) {
      case 'error':
        return QUOTE.priceUnavailable;
      case 'request':
        return this.snapshotNote() ? `${QUOTE.priceRequest} ${this.snapshotNote()}` : QUOTE.priceRequest;
      case 'priced': {
        const { total, deposit } = panel.price;
        return `${QUOTE.total} ${CURRENCY.format(total)}${deposit > 0 ? `, ${QUOTE.deposit.toLowerCase()} ${CURRENCY.format(deposit)}` : ''}.${this.snapshotNote() ? ` ${this.snapshotNote()}` : ''}`;
      }
      default:
        return '';
    }
  });

  // Every place an error can land, in the order of the page.
  private readonly places: readonly FieldInfo[] = [
    { path: 'vehicle.year', id: 'qf-year', label: FIELDS.year, state: () => this.f.year() },
    { path: 'vehicle.make', id: 'qf-make', label: FIELDS.make, state: () => this.f.make() },
    { path: 'vehicle.model', id: 'qf-model', label: FIELDS.model, state: () => this.f.vehicleModel() },
    { path: 'vehicle.trim', id: 'qf-trim', label: FIELDS.trim, state: () => this.f.trim() },
    { path: 'services', id: 'qf-service-0', label: 'Services', state: () => this.f.services() },
    { path: 'equipment', id: 'qf-equipment-0', label: 'Parts', state: () => this.f.equipment() },
    { path: 'description', id: 'qf-description', label: 'Description', state: () => this.f.description() },
    { path: 'customer.name', id: 'qf-name', label: FIELDS.name, state: () => this.f.name() },
    { path: 'customer.email', id: 'qf-email', label: FIELDS.email, state: () => this.f.email() },
    { path: 'customer.phone', id: 'qf-phone', label: FIELDS.phone, state: () => this.f.phone() },
  ];
  protected readonly errors = new FormErrors(this.places, () => this.sending());

  constructor() {
    afterNextRender(() => this.ready.set(true));

    // Asks for the price of what is on the page once it has stayed the same for a moment. Nothing is asked before the app runs,
    // while the body is not complete, or for a body whose answer is already there.
    effect((onCleanup) => {
      const key = this.priceKey();
      // Every run is a change of the inputs (or the app starting): a request that is still out was for other inputs, so its
      // answer is dropped, even when these inputs already have an answer or none is asked for.
      const id = ++this.requestId;
      if (!this.ready() || key === null) {
        return;
      }
      if (untracked(this.priceResult).key === key) {
        return;
      }
      const timer = setTimeout(() => void this.fetchPrice(key, id), PRICE_DEBOUNCE_MS);
      onCleanup(() => clearTimeout(timer));
    });
  }

  protected money(amount: number): string {
    return CURRENCY.format(amount);
  }

  // A checkbox of the list: the model keeps the chosen values; the body puts them in the contract's order.
  protected toggle(value: string, event: Event): void {
    const checked = (event.target as HTMLInputElement).checked;
    this.model.update((model) => ({
      ...model,
      services: checked ? [...model.services.filter((v) => v !== value), value] : model.services.filter((v) => v !== value),
    }));
  }

  // The price of what is on the page, now (the "Try again" button).
  protected retryPrice(): void {
    const key = untracked(this.priceKey);
    if (key === null) {
      return;
    }
    this.priceResult.set({ key: null, answer: null, snapshot: null });
    void this.fetchPrice(key, ++this.requestId);
  }

  // Asks for the price of one body. The answer counts only if it is still the newest request: inputs that changed again since
  // have started a newer one.
  private async fetchPrice(key: string, id: number): Promise<void> {
    let answer: Answer | null = null;
    let snapshot: AnswerSnapshot | null = null;
    try {
      const read = await firstValueFrom(this.api.postRead<unknown>('quotes/calculate', JSON.parse(key)));
      answer = parseAnswer(read.body);
      snapshot = read.fromSnapshot ? { asOf: read.asOf } : null;
    } catch {
      answer = null;
    }
    if (id === this.requestId) {
      this.priceResult.set({ key, answer, snapshot: answer ? snapshot : null });
    }
  }

  private chosenServices(model: QuoteModel): string[] {
    return this.services.filter((option) => model.services.includes(option.value)).map((option) => option.value);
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
    if (problems.length > 0) {
      this.status.set({ kind: 'invalid', errors: problems, other: [] });
      return;
    }

    // The button is disabled while the request is out, and a browser moves focus off a control that becomes disabled. When the
    // keyboard was on the button, it goes back there once the button is on again (a failure leaves the form in place).
    const keyboardOnButton = this.submitButton()?.nativeElement === this.document.activeElement;
    this.sending.set(true);
    this.errors.sent();
    this.status.set({ kind: 'sending' });
    try {
      // What was sent is what the confirmation passes on: the email field stays editable while the request is out.
      const body = this.payload();
      const answer = await firstValueFrom(this.api.post<Record<string, unknown> | null>('quotes', body));
      this.created.set(this.createdFrom(answer, body.customer.email));
      this.sent.set(true);
      this.status.set({ kind: 'sent' });
      afterNextRender(() => this.sentHeading()?.nativeElement.focus(), { injector: this.injector });
    } catch (error) {
      this.status.set(this.errors.statusFor(error as ApiProblem));
    } finally {
      this.sending.set(false);
      if (keyboardOnButton && !this.sent() && this.status().kind !== 'invalid') {
        afterNextRender(() => this.submitButton()?.nativeElement.focus(), { injector: this.injector });
      }
    }
  }

  // Only what the answer really holds: a number that is not eight digits, or an amount that is not a number, is left out (never
  // replaced by 0). The total is the quote's only when the API says it was priced: a request has no price.
  private createdFrom(answer: Record<string, unknown> | null, email: string): Created {
    const number = typeof answer?.['quoteNumber'] === 'string' && DOCUMENT_NUMBER.test(answer['quoteNumber']) ? answer['quoteNumber'] : '';
    const amount = (value: unknown): number | null => (isNumber(value) ? value : null);
    const priced = typeof answer?.['priced'] === 'boolean' ? answer['priced'] : null;
    return { number, email, priced, total: priced === true ? amount(answer?.['total']) : null, deposit: amount(answer?.['deposit']) };
  }

  // What the API accepts: text is trimmed (the API trims too), optional fields left empty are left out, the year is a number, the
  // services go in the contract's order, and the trap field is always sent.
  private payload() {
    const model = this.model();
    const text = (value: string): string | undefined => value.trim() || undefined;
    return {
      customer: { name: model.name.trim(), email: model.email.trim(), phone: text(model.phone) },
      kind: CAR_QUOTE_KIND,
      vehicle: { year: parseYear(model.year), make: model.make.trim(), model: model.vehicleModel.trim(), trim: text(model.trim) },
      services: this.chosenServices(model),
      equipment: model.equipment,
      description: text(model.description),
      honeypot: this.honeypot()?.nativeElement.value ?? '',
    };
  }
}
