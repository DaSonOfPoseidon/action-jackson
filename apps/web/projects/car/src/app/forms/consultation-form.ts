import { DOCUMENT } from '@angular/common';
import { ChangeDetectionStrategy, Component, ElementRef, Injector, afterNextRender, inject, signal, viewChild } from '@angular/core';
import { FormField, form, maxLength, validate } from '@angular/forms/signals';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { type ApiProblem, ApiClient, FormStatus, type FormStatusState, IdempotencyKeys } from '@aj/shared';
import { CONSULTATION, FIELDS, MESSAGES, QUEUED } from '../data/form-copy';
import { CAR_LIMITS, CONSULTATION_SERVICES } from '../data/options';
import { CONTACT_EMAIL, DOCUMENT_NUMBER, type FieldInfo, FormErrors, newestVehicleYear, parseYear } from './form-support';

// What the page keeps while a visitor fills the form. Optional text is kept as typed and trimmed when it is sent.
interface ConsultationModel {
  name: string;
  email: string;
  phone: string;
  year: string;
  make: string;
  vehicleModel: string;
  trim: string;
  services: string[];
  message: string;
}

const EMPTY: ConsultationModel = { name: '', email: '', phone: '', year: '', make: '', vehicleModel: '', trim: '', services: [], message: '' };

// The consultation request form (POST /api/car/consultations). Its option lists and limits come from contracts/car-options.json,
// and its words from data/form-copy.ts.
//
// The page is prerendered, so it never calls the API while it renders (invariant 6). Its submit button is disabled in the
// prerendered HTML and turns on only after the app has started in the browser: before that a click or Enter would submit the form
// natively, and a GET would put the visitor's email in the URL. The form is method="post" as a second guard, and a note says what
// is going on until it is ready.
//
// Client checks are only a convenience: they state what the contract says (what is required, how many choices, the lengths, the
// years). The name and phone formats are the API's: its 400 is shown on the field.
@Component({
  selector: 'aj-consultation-form',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [FormField, FormStatus, RouterLink],
  template: `
    @if (!sent()) {
      <form class="cform" method="post" novalidate (submit)="submit($event)" aria-labelledby="cf-title">
        <h2 id="cf-title" class="sr-only">{{ t.title }}</h2>

        <!-- The trap for bots: off screen (not display: none), out of the tab order and the accessibility tree. It is always sent. -->
        <div class="cf-trap" aria-hidden="true">
          <label for="cf-honeypot">{{ fields.honeypot }}</label>
          <input #honeypot id="cf-honeypot" type="text" name="honeypot" tabindex="-1" autocomplete="off" />
        </div>

        <p class="cf-note">
          {{ fields.requiredStart }} <span aria-hidden="true">*</span><span class="sr-only">{{ fields.asterisk }}</span>
          {{ fields.requiredEnd }}
        </p>

        <fieldset class="cf-set">
          <legend>
            <span class="cf-step" aria-hidden="true">1</span><span>{{ fields.contactLegend }}</span>
          </legend>
          <div class="cf-grid">
            <div class="cf-field">
              <label for="cf-name">{{ fields.name }} <span aria-hidden="true">*</span></label>
              <input
                id="cf-name"
                type="text"
                autocomplete="name"
                aria-required="true"
                [formField]="f.name"
                [attr.aria-invalid]="errors.invalid('customer.name')"
                [attr.aria-describedby]="errors.describedBy('customer.name', 'cf-name-error')"
                (input)="errors.clear('customer.name')"
              />
              @if (errors.text('customer.name'); as text) {
                <p id="cf-name-error" class="cf-error"><span class="sr-only">Error: </span>{{ text }}</p>
              }
            </div>
            <div class="cf-field">
              <label for="cf-email">{{ fields.email }} <span aria-hidden="true">*</span></label>
              <input
                id="cf-email"
                type="email"
                autocomplete="email"
                spellcheck="false"
                aria-required="true"
                [formField]="f.email"
                [attr.aria-invalid]="errors.invalid('customer.email')"
                [attr.aria-describedby]="errors.describedBy('customer.email', 'cf-email-error')"
                (input)="errors.clear('customer.email')"
              />
              @if (errors.text('customer.email'); as text) {
                <p id="cf-email-error" class="cf-error"><span class="sr-only">Error: </span>{{ text }}</p>
              }
            </div>
          </div>
          <div class="cf-field">
            <label for="cf-phone">{{ fields.phone }} <span class="cf-optional">{{ fields.optional }}</span></label>
            <input
              id="cf-phone"
              type="tel"
              autocomplete="tel"
              [formField]="f.phone"
              [attr.aria-invalid]="errors.invalid('customer.phone')"
              [attr.aria-describedby]="errors.describedBy('customer.phone', 'cf-phone-error')"
              (input)="errors.clear('customer.phone')"
            />
            @if (errors.text('customer.phone'); as text) {
              <p id="cf-phone-error" class="cf-error"><span class="sr-only">Error: </span>{{ text }}</p>
            }
          </div>
        </fieldset>

        <fieldset class="cf-set">
          <legend>
            <span class="cf-step" aria-hidden="true">2</span><span>{{ fields.vehicleLegend }}</span>
          </legend>
          <div class="cf-grid">
            <div class="cf-field">
              <label for="cf-year">{{ fields.year }} <span aria-hidden="true">*</span></label>
              <input
                id="cf-year"
                type="text"
                inputmode="numeric"
                autocomplete="off"
                aria-required="true"
                [formField]="f.year"
                [attr.aria-invalid]="errors.invalid('vehicle.year')"
                [attr.aria-describedby]="errors.describedBy('vehicle.year', 'cf-year-error', 'cf-year-hint')"
                (input)="errors.clear('vehicle.year')"
              />
              <p id="cf-year-hint" class="cf-hint">{{ fields.yearHint }}</p>
              @if (errors.text('vehicle.year'); as text) {
                <p id="cf-year-error" class="cf-error"><span class="sr-only">Error: </span>{{ text }}</p>
              }
            </div>
            <div class="cf-field">
              <label for="cf-make">{{ fields.make }} <span aria-hidden="true">*</span></label>
              <input
                id="cf-make"
                type="text"
                autocomplete="off"
                aria-required="true"
                [formField]="f.make"
                [attr.aria-invalid]="errors.invalid('vehicle.make')"
                [attr.aria-describedby]="errors.describedBy('vehicle.make', 'cf-make-error')"
                (input)="errors.clear('vehicle.make')"
              />
              @if (errors.text('vehicle.make'); as text) {
                <p id="cf-make-error" class="cf-error"><span class="sr-only">Error: </span>{{ text }}</p>
              }
            </div>
            <div class="cf-field">
              <label for="cf-model">{{ fields.model }} <span aria-hidden="true">*</span></label>
              <input
                id="cf-model"
                type="text"
                autocomplete="off"
                aria-required="true"
                [formField]="f.vehicleModel"
                [attr.aria-invalid]="errors.invalid('vehicle.model')"
                [attr.aria-describedby]="errors.describedBy('vehicle.model', 'cf-model-error')"
                (input)="errors.clear('vehicle.model')"
              />
              @if (errors.text('vehicle.model'); as text) {
                <p id="cf-model-error" class="cf-error"><span class="sr-only">Error: </span>{{ text }}</p>
              }
            </div>
            <div class="cf-field">
              <label for="cf-trim">{{ fields.trim }} <span class="cf-optional">{{ fields.optional }}</span></label>
              <input
                id="cf-trim"
                type="text"
                autocomplete="off"
                [formField]="f.trim"
                [attr.aria-invalid]="errors.invalid('vehicle.trim')"
                [attr.aria-describedby]="errors.describedBy('vehicle.trim', 'cf-trim-error')"
                (input)="errors.clear('vehicle.trim')"
              />
              @if (errors.text('vehicle.trim'); as text) {
                <p id="cf-trim-error" class="cf-error"><span class="sr-only">Error: </span>{{ text }}</p>
              }
            </div>
          </div>
        </fieldset>

        <fieldset class="cf-set" [attr.aria-describedby]="errors.describedBy('interestedServices', 'cf-services-error', 'cf-services-hint')">
          <legend>
            <span class="cf-step" aria-hidden="true">3</span><span>{{ t.servicesLegend }} <span aria-hidden="true">*</span></span>
          </legend>
          <p id="cf-services-hint" class="cf-hint">{{ t.servicesHint }}</p>
          <div class="cf-choices">
            @for (option of services; track option.value; let i = $index) {
              <label class="cf-choice">
                <input
                  type="checkbox"
                  [id]="'cf-service-' + i"
                  [value]="option.value"
                  [checked]="model().services.includes(option.value)"
                  (change)="toggle(option.value, $event); errors.clear('interestedServices')"
                />
                <span>{{ option.label }}</span>
              </label>
            }
          </div>
          @if (errors.text('interestedServices'); as text) {
            <p id="cf-services-error" class="cf-error"><span class="sr-only">Error: </span>{{ text }}</p>
          }
        </fieldset>

        <fieldset class="cf-set">
          <legend>
            <span class="cf-step" aria-hidden="true">4</span><span>{{ t.messageLegend }} <span class="cf-optional">{{ fields.optional }}</span></span>
          </legend>
          <div class="cf-field">
            <label for="cf-message">{{ t.messageLabel }}</label>
            <textarea
              id="cf-message"
              rows="5"
              [formField]="f.message"
              [attr.aria-invalid]="errors.invalid('message')"
              [attr.aria-describedby]="errors.describedBy('message', 'cf-message-error')"
              (input)="errors.clear('message')"
            ></textarea>
            @if (errors.text('message'); as text) {
              <p id="cf-message-error" class="cf-error"><span class="sr-only">Error: </span>{{ text }}</p>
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
      <div class="cf-sent">
        <h2 #sentHeading tabindex="-1">{{ t.sentTitle }}</h2>
        @if (queued()) {
          <!-- The edge kept the request while the PC is down (a 202 with X-Queued): nothing is confirmed, and there is no number. -->
          <p class="cf-queued">{{ q.consultation }}</p>
        } @else {
          @if (requestNumber(); as number) {
            <p>{{ t.sentNumber }} <strong class="cf-ref">{{ number }}</strong>. {{ t.sentKeep }}</p>
          } @else {
            <p>{{ t.sentWithoutNumber }}</p>
          }
          <p>{{ t.sentNext }}</p>
          <p>{{ t.quoteLine }} <a class="cf-link" routerLink="/quote">{{ t.quoteLink }}</a>.</p>
        }
        <a class="btn ghost" routerLink="/">{{ t.home }}</a>
      </div>
    </aj-form-status>
  `,
})
export class ConsultationForm {
  private readonly api = inject(ApiClient);
  private readonly injector = inject(Injector);
  private readonly document = inject(DOCUMENT);

  protected readonly t = CONSULTATION;
  protected readonly q = QUEUED;
  protected readonly fields = FIELDS;
  protected readonly services = CONSULTATION_SERVICES;
  protected readonly contact = CONTACT_EMAIL;
  protected readonly contactLine = MESSAGES.contact(CONTACT_EMAIL.label);

  protected readonly model = signal<ConsultationModel>({ ...EMPTY });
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
    maxLength(path.message, CAR_LIMITS.textLength, { message: MESSAGES.length(CAR_LIMITS.textLength) });
  });

  // The page makes no API call and sends nothing until the app is running in the browser.
  protected readonly ready = signal(false);
  protected readonly sending = signal(false);
  protected readonly status = signal<FormStatusState>({ kind: 'idle' });
  // Set by a 201: the form is hidden and the confirmation shown. The number is empty when the answer carried none.
  protected readonly sent = signal(false);
  protected readonly requestNumber = signal('');
  // Set with `sent` when the edge queued the request: the confirmation then says it is received and nothing more.
  protected readonly queued = signal(false);

  // The Idempotency-Key of the request last sent: the same while the request is the same, a new one for any change.
  private readonly keys = new IdempotencyKeys();

  private readonly honeypot = viewChild<ElementRef<HTMLInputElement>>('honeypot');
  private readonly sentHeading = viewChild<ElementRef<HTMLElement>>('sentHeading');
  private readonly submitButton = viewChild<ElementRef<HTMLButtonElement>>('submitButton');

  // Every place an error can land, in the order of the page.
  private readonly places: readonly FieldInfo[] = [
    { path: 'customer.name', id: 'cf-name', label: FIELDS.name, state: () => this.f.name() },
    { path: 'customer.email', id: 'cf-email', label: FIELDS.email, state: () => this.f.email() },
    { path: 'customer.phone', id: 'cf-phone', label: FIELDS.phone, state: () => this.f.phone() },
    { path: 'vehicle.year', id: 'cf-year', label: FIELDS.year, state: () => this.f.year() },
    { path: 'vehicle.make', id: 'cf-make', label: FIELDS.make, state: () => this.f.make() },
    { path: 'vehicle.model', id: 'cf-model', label: FIELDS.model, state: () => this.f.vehicleModel() },
    { path: 'vehicle.trim', id: 'cf-trim', label: FIELDS.trim, state: () => this.f.trim() },
    { path: 'interestedServices', id: 'cf-service-0', label: 'Services', state: () => this.f.services() },
    { path: 'message', id: 'cf-message', label: 'Message', state: () => this.f.message() },
  ];
  protected readonly errors = new FormErrors(this.places, () => this.sending());

  constructor() {
    afterNextRender(() => this.ready.set(true));
  }

  // A checkbox of the list: the model keeps the chosen values; the payload puts them in the contract's order.
  protected toggle(value: string, event: Event): void {
    const checked = (event.target as HTMLInputElement).checked;
    this.model.update((model) => ({
      ...model,
      services: checked ? [...model.services.filter((v) => v !== value), value] : model.services.filter((v) => v !== value),
    }));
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
      const body = this.payload();
      const read = await firstValueFrom(
        this.api.postRead<{ requestNumber?: unknown } | null>('consultations', body, { headers: { 'Idempotency-Key': this.keys.keyFor(body) } }),
      );
      const created = read.body;
      const number = typeof created?.requestNumber === 'string' && DOCUMENT_NUMBER.test(created.requestNumber) ? created.requestNumber : '';
      this.requestNumber.set(number);
      this.queued.set(read.queued);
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

  // What the API accepts: optional fields left empty are left out, text is trimmed (the API trims too), the year is a number, the
  // services go in the contract's order, and the trap field is always there.
  private payload(): object {
    const model = this.model();
    const text = (value: string): string | undefined => value.trim() || undefined;
    return {
      customer: { name: model.name.trim(), email: model.email.trim(), phone: text(model.phone) },
      vehicle: { year: parseYear(model.year), make: model.make.trim(), model: model.vehicleModel.trim(), trim: text(model.trim) },
      interestedServices: this.services.filter((option) => model.services.includes(option.value)).map((option) => option.value),
      message: text(model.message),
      honeypot: this.honeypot()?.nativeElement.value ?? '',
    };
  }
}
