import { ChangeDetectionStrategy, Component, DestroyRef, computed, effect, inject, signal, untracked } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { type FormStatusError } from '@aj/shared';
import { map } from 'rxjs';
import { statusOf } from '../consultations/consultation-api';
import { type BuilderItem } from '../quotes/quote-models';
import { type AdminStatusState, AdminStatus } from '../ui/admin-status';
import { DetailPanel } from '../ui/detail-panel';
import { VehiclePriceApi } from './vehicle-price-api';
import {
  type PartDraft,
  type PriceDraft,
  type PriceField,
  draftFromDetail,
  draftKey,
  emptyDraft,
  partsFromDetail,
  partsKey,
  priceBody,
} from './vehicle-price-draft';
import { type PriceCarry, VehiclePriceCarry } from './vehicle-price-carry';
import { VehiclePriceListMemory } from './vehicle-price-filters';
import {
  ADJUST_LIMITS,
  MAKE_MAX,
  MODEL_MAX,
  SERVICE_OPTIONS,
  YEAR_MIN,
  type VehiclePriceDetail,
  formatMoney,
  isVehiclePriceId,
  serviceLabel,
  yearsText,
} from './vehicle-price-models';
import { VehiclePriceParts } from './vehicle-price-parts';

type Load = 'loading' | 'ready' | 'missing' | 'failed';

// The form's fields, in the order the summary lists them, with the id of the control and the words for it. The parts list as a whole
// has its own place (a box around the parts editor).
type ErrorField = PriceField | 'parts';

const FIELD_IDS: Readonly<Record<ErrorField, string>> = {
  make: 'price-make',
  model: 'price-model',
  yearFrom: 'price-year-from',
  yearTo: 'price-year-to',
  service: 'price-service',
  laborHours: 'price-hours',
  installMinutesAdjust: 'price-adjust',
  parts: 'price-parts',
};

const ERROR_IDS: Readonly<Record<ErrorField, string>> = {
  make: 'make-error',
  model: 'model-error',
  yearFrom: 'year-from-error',
  yearTo: 'year-to-error',
  service: 'service-error',
  laborHours: 'hours-error',
  installMinutesAdjust: 'adjust-error',
  parts: 'parts-error',
};

const FIELD_LABELS: Readonly<Record<ErrorField, string>> = {
  make: 'Make',
  model: 'Model',
  yearFrom: 'Year from',
  yearTo: 'Year to',
  service: 'Service',
  laborHours: 'Labor hours',
  installMinutesAdjust: 'Install time adjustment',
  parts: 'Parts',
};

const FIELD_ORDER = Object.keys(FIELD_IDS) as readonly ErrorField[];

// What an entry does, as the API does it. Said on the page because an admin who adds an entry should know what it changes for a
// customer: the price comes only with a match of the vehicle, the service and the "we supply" answer, and nothing else changes.
export const EFFECTS_COPY =
  'A car quote gets this price at once when its vehicle matches (the same make and model, with a model year in these years), the customer says we supply the parts, and every service they chose has an active price. Any other car quote stays a request that you price in the quote builder. A quote that is already saved keeps its prices. No email is sent.';

// One entry of the car site's vehicle price list (/vehicle-prices/:id), or a new one (/vehicle-prices/new): the make, the model, the
// model years, one service, the labor hours and the catalog parts, saved whole. The page keeps no rules of its own about whether an
// entry gives an instant price: the API says so on each entry (`priceable` and its `reason`) and the page shows exactly that. Every
// amount is the API's, only formatted: nothing is added or multiplied here. Every change sends the version (updatedAt) the admin
// saw, and a 409 offers to reload, never overwriting silently. What the admin has typed is kept through a failed save. Deleting asks
// first, in the page.
@Component({
  selector: 'aj-vehicle-price-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [AdminStatus, DetailPanel, RouterLink, VehiclePriceParts],
  styleUrl: './vehicle-price-page.css',
  template: `
    <p class="back"><a routerLink="/vehicle-prices" [queryParams]="memory.params()">Back to the vehicle prices</a></p>

    @switch (load()) {
      @case ('loading') {
        <aj-admin-status [state]="loadStatus()" />
      }
      @case ('missing') {
        <div class="panel">
          <h1 class="page-title">Vehicle price not found</h1>
          <p class="muted">There is no vehicle price like this. It may have been deleted, or the address mistyped.</p>
        </div>
      }
      @case ('failed') {
        <aj-admin-status [state]="loadStatus()" [retryable]="true" (retry)="reload()" />
      }
      @case ('ready') {
        <div class="page-head">
          <div>
            @if (detail(); as d) {
              <h1 class="page-title">{{ d.make }} {{ d.model }}</h1>
              <p class="identity">
                <span class="num">{{ years(d) }}</span>
                <span>{{ d.serviceLabel }}</span>
                <span class="badge" [class]="d.isActive ? 'badge-done' : 'badge-closed'">
                  @if (d.isActive) {
                    <span aria-hidden="true">&#10003;</span>
                  }
                  {{ d.isActive ? 'On' : 'Off' }}
                </span>
              </p>
            } @else {
              <h1 class="page-title">New vehicle price</h1>
              <p class="page-sub">A make and model, the years, one service, and the parts and labor hours that price it.</p>
            }
          </div>
        </div>

        @if (detail(); as d) {
          <aj-detail-panel heading="Instant price" titleId="pricing-title">
            <div class="pricing">
              @if (d.priceable) {
                <p class="verdict"><span aria-hidden="true">&#10003; </span>Gives an instant price</p>
              } @else {
                <p class="verdict">Does not price{{ d.reason ? ': ' + d.reason : '' }}</p>
              }
              @if (d.laborRate !== null) {
                <p class="rate">The car labor rate is {{ money(d.laborRate) }} an hour.</p>
              } @else {
                <p class="rate">The car labor rate is not set. <a [routerLink]="['/settings']" [queryParams]="{ site: 'car' }">Set the car labor rate</a></p>
              }
              <p class="hint">This is how the saved entry stands now; it does not read changes you have typed and not saved.</p>
            </div>
          </aj-detail-panel>
        }

        <aj-detail-panel [heading]="detail() ? 'Details' : 'Make this price'" titleId="details-title">
          <form novalidate (submit)="save($event)">
            <div class="pair">
              <div class="field">
                <label for="price-make">Make</label>
                <input
                  id="price-make"
                  class="input"
                  type="text"
                  autocomplete="off"
                  [attr.maxlength]="makeMax"
                  [value]="draft().make"
                  [attr.aria-invalid]="fieldInvalid('make')"
                  [attr.aria-describedby]="describedBy('make')"
                  (input)="edit('make', $any($event.target).value)"
                />
                @if (fieldError('make'); as text) {
                  <p id="make-error" class="field-error"><span class="sr-only">Error: </span>{{ text }}</p>
                }
              </div>
              <div class="field">
                <label for="price-model">Model</label>
                <input
                  id="price-model"
                  class="input"
                  type="text"
                  autocomplete="off"
                  [attr.maxlength]="modelMax"
                  [value]="draft().model"
                  [attr.aria-invalid]="fieldInvalid('model')"
                  [attr.aria-describedby]="describedBy('model', 'model-hint')"
                  (input)="edit('model', $any($event.target).value)"
                />
                <p id="model-hint" class="hint">Matched on its letters and digits only, so "F-150" and "F150" are one model.</p>
                @if (fieldError('model'); as text) {
                  <p id="model-error" class="field-error"><span class="sr-only">Error: </span>{{ text }}</p>
                }
              </div>
            </div>

            <div class="pair">
              <div class="field">
                <label for="price-year-from">Year from</label>
                <input
                  id="price-year-from"
                  class="input num"
                  type="number"
                  inputmode="numeric"
                  step="1"
                  autocomplete="off"
                  [attr.min]="yearMin"
                  [value]="draft().yearFrom"
                  [attr.aria-invalid]="fieldInvalid('yearFrom')"
                  [attr.aria-describedby]="describedBy('yearFrom', 'years-hint')"
                  (input)="edit('yearFrom', $any($event.target).value)"
                />
                @if (fieldError('yearFrom'); as text) {
                  <p id="year-from-error" class="field-error"><span class="sr-only">Error: </span>{{ text }}</p>
                }
              </div>
              <div class="field">
                <label for="price-year-to">Year to</label>
                <input
                  id="price-year-to"
                  class="input num"
                  type="number"
                  inputmode="numeric"
                  step="1"
                  autocomplete="off"
                  [attr.min]="yearMin"
                  [value]="draft().yearTo"
                  [attr.aria-invalid]="fieldInvalid('yearTo')"
                  [attr.aria-describedby]="describedBy('yearTo', 'years-hint')"
                  (input)="edit('yearTo', $any($event.target).value)"
                />
                @if (fieldError('yearTo'); as text) {
                  <p id="year-to-error" class="field-error"><span class="sr-only">Error: </span>{{ text }}</p>
                }
              </div>
            </div>
            <p id="years-hint" class="hint">Model years, both included. For one year, use it twice. Two entries for one make, model and service can't share a year.</p>

            <div class="pair">
              <div class="field">
                <label for="price-service">Service</label>
                <select
                  id="price-service"
                  class="select"
                  [attr.aria-invalid]="fieldInvalid('service')"
                  [attr.aria-describedby]="describedBy('service')"
                  (change)="edit('service', $any($event.target).value)"
                >
                  @if (!detail()) {
                    <option value="" [selected]="draft().service === ''">Choose a service</option>
                  }
                  @for (option of serviceChoices(); track option.value) {
                    <option [value]="option.value" [selected]="draft().service === option.value">{{ option.label }}</option>
                  }
                </select>
                @if (fieldError('service'); as text) {
                  <p id="service-error" class="field-error"><span class="sr-only">Error: </span>{{ text }}</p>
                }
              </div>
              <div class="field">
                <label for="price-hours">Labor hours</label>
                <input
                  id="price-hours"
                  class="input num"
                  type="text"
                  inputmode="decimal"
                  autocomplete="off"
                  [value]="draft().laborHours"
                  [attr.aria-invalid]="fieldInvalid('laborHours')"
                  [attr.aria-describedby]="describedBy('laborHours', 'hours-hint')"
                  (input)="edit('laborHours', $any($event.target).value)"
                />
                <p id="hours-hint" class="hint">Charged at the car labor rate. Leave empty for none, when the parts alone make the price.</p>
                @if (fieldError('laborHours'); as text) {
                  <p id="hours-error" class="field-error"><span class="sr-only">Error: </span>{{ text }}</p>
                }
              </div>
            </div>

            <div class="field">
              <label for="price-adjust">Install time adjustment (minutes)</label>
              <input
                id="price-adjust"
                class="input num"
                type="text"
                inputmode="numeric"
                autocomplete="off"
                [value]="draft().installMinutesAdjust"
                [attr.aria-invalid]="fieldInvalid('installMinutesAdjust')"
                [attr.aria-describedby]="describedBy('installMinutesAdjust', 'adjust-hint')"
                (input)="edit('installMinutesAdjust', $any($event.target).value)"
              />
              <p id="adjust-hint" class="hint">{{ adjustHint }} The base time of each service is on <a routerLink="/settings" [queryParams]="{ site: 'car' }">the car settings</a>.</p>
              @if (fieldError('installMinutesAdjust'); as text) {
                <p id="adjust-error" class="field-error"><span class="sr-only">Error: </span>{{ text }}</p>
              }
            </div>

            <div class="parts-block" id="price-parts" tabindex="-1">
              <h3 class="parts-title">Parts</h3>
              <p class="hint">The car catalog items that go on the quote, with how many. The parts are listed by code after a save.</p>
              <aj-vehicle-price-parts
                [parts]="parts()"
                [choices]="choices()"
                [prices]="prices()"
                [unavailable]="unavailable()"
                [errors]="fieldErrors()"
                [listError]="fieldError('parts')"
                (add)="addPart($event)"
                (quantity)="setQuantity($event.catalogItemId, $event.quantity)"
                (remove)="removePart($event)"
              />
            </div>

            <p class="hint effects">{{ effects }}</p>

            <button type="submit" class="btn btn-primary" [disabled]="saving() || !changed()" [attr.aria-busy]="saving()">
              {{ detail() ? (saving() ? 'Saving…' : 'Save changes') : saving() ? 'Making…' : 'Make this price' }}
            </button>
          </form>
          <aj-admin-status class="status" [state]="saveStatus()" reloadLabel="Reload this price" (reload)="reload()" />
        </aj-detail-panel>

        @if (detail(); as d) {
          <aj-detail-panel heading="On or off" titleId="active-title">
            <div class="check-line">
              <input id="price-active" type="checkbox" [checked]="d.isActive" [disabled]="togglingActive()" aria-describedby="active-hint" (change)="toggleActive($event)" />
              <label for="price-active">Active</label>
            </div>
            <p id="active-hint" class="hint">An entry that is off gives no instant price: a car quote for its vehicle stays a request. Turning it off or on takes effect at once.</p>
            <aj-admin-status class="status" [state]="activeStatus()" reloadLabel="Reload this price" (reload)="reload()" />
          </aj-detail-panel>

          <aj-detail-panel heading="Delete" titleId="delete-title">
            @if (!confirming()) {
              <p class="hint">Deleting is for good, and its parts go with it. Quotes that were priced from it keep their lines and prices.</p>
              <button type="button" class="btn btn-quiet delete-open" (click)="confirming.set(true)">Delete this price</button>
            } @else {
              <div class="notice confirm-delete" role="group" aria-labelledby="confirm-title">
                <p id="confirm-title">Delete {{ d.make }} {{ d.model }} ({{ years(d) }}, {{ d.serviceLabel }})? This can't be undone.</p>
                <div class="confirm-actions">
                  <button type="button" class="btn btn-primary" [disabled]="deleting()" [attr.aria-busy]="deleting()" (click)="remove()">
                    {{ deleting() ? 'Deleting…' : 'Yes, delete it' }}
                  </button>
                  <button type="button" class="btn btn-quiet" [disabled]="deleting()" (click)="confirming.set(false)">Keep it</button>
                </div>
              </div>
            }
            <aj-admin-status class="status" [state]="deleteStatus()" reloadLabel="Reload this price" (reload)="reload()" />
          </aj-detail-panel>
        }
      }
    }
  `,
})
export class VehiclePricePage {
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly api = inject(VehiclePriceApi);
  private readonly destroyRef = inject(DestroyRef);
  private readonly carry = inject(VehiclePriceCarry);
  protected readonly memory = inject(VehiclePriceListMemory);

  protected readonly makeMax = MAKE_MAX;
  protected readonly modelMax = MODEL_MAX;
  protected readonly yearMin = YEAR_MIN;
  protected readonly effects = EFFECTS_COPY;
  protected readonly adjustHint = `Minutes added to (+) or taken from (−) the install time of this service when a car install is booked for one of these vehicles, from ${ADJUST_LIMITS.min} to ${ADJUST_LIMITS.max} in steps of ${ADJUST_LIMITS.step}. Leave empty for none. It is not a price: an entry still needs a part or labor hours.`;

  // The address: the id, or none for /vehicle-prices/new. It is untrusted: a value that cannot name an entry is "not found" without
  // a call.
  private readonly params = toSignal(this.route.paramMap.pipe(map((params) => ({ id: params.get('id') }))), {
    initialValue: { id: this.route.snapshot.paramMap.get('id') },
  });

  protected readonly load = signal<Load>('loading');
  protected readonly loadStatus = signal<AdminStatusState>({ kind: 'working', text: 'Loading the vehicle price…' });
  // Null for a new entry.
  protected readonly detail = signal<VehiclePriceDetail | null>(null);
  // The car catalog items a part can be picked from. Null while they have not been (or could not be) loaded.
  protected readonly choices = signal<readonly BuilderItem[] | null>(null);

  // The form: what the fields and the parts hold now, and the keys of both as last loaded (to tell whether anything changed).
  protected readonly draft = signal<PriceDraft>(emptyDraft());
  protected readonly parts = signal<readonly PartDraft[]>([]);
  private readonly loadedDraftKey = signal(draftKey(emptyDraft()));
  private readonly loadedPartsKey = signal(partsKey([]));
  protected readonly changed = computed(() => draftKey(this.draft()) !== this.loadedDraftKey() || partsKey(this.parts()) !== this.loadedPartsKey());
  protected readonly saving = signal(false);
  protected readonly saveStatus = signal<AdminStatusState>({ kind: 'idle' });
  // The API's messages by field (and `part:<id>` for a part), from its last 400. They go when the admin changes the form.
  protected readonly fieldErrors = signal<Readonly<Record<string, readonly string[]>>>({});

  protected readonly togglingActive = signal(false);
  protected readonly activeStatus = signal<AdminStatusState>({ kind: 'idle' });
  protected readonly confirming = signal(false);
  protected readonly deleting = signal(false);
  protected readonly deleteStatus = signal<AdminStatusState>({ kind: 'idle' });

  // The services of the contract, plus the one the entry has when the contract no longer lists it (it is never dropped).
  protected readonly serviceChoices = computed(() => {
    const current = this.draft().service;
    return current === '' || SERVICE_OPTIONS.some((option) => option.value === current) ? SERVICE_OPTIONS : [...SERVICE_OPTIONS, { value: current, label: serviceLabel(current) }];
  });

  // The catalog price now of each part: the saved entry's for a part it has, the builder's for one just picked.
  protected readonly prices = computed(() => {
    const prices: Record<string, number> = {};
    for (const item of this.choices() ?? []) {
      prices[item.id] = item.price;
    }
    for (const part of this.detail()?.parts ?? []) {
      prices[part.catalogItemId] = part.unitPrice;
    }
    return prices;
  });

  // The parts that can no longer be one: the API says a stored part is not lineable, or the builder (which lists only what may be
  // a part) does not have it. With no builder list, only the API's word counts.
  protected readonly unavailable = computed<ReadonlySet<string>>(() => {
    const listed = this.choices();
    const stored = new Map((this.detail()?.parts ?? []).map((part) => [part.catalogItemId, part]));
    const bad = new Set<string>();
    for (const part of this.parts()) {
      const known = stored.get(part.catalogItemId);
      if ((known && !known.isLineable) || (listed !== null && !listed.some((item) => item.id === part.catalogItemId))) {
        bad.add(part.catalogItemId);
      }
    }
    return bad;
  });

  // Each load takes a number; an answer for an older load, or for an entry the admin has since left, is ignored. Leaving the page
  // takes one too, so a save, a delete or a switch still out when the admin goes never moves them on to a page they did not ask for.
  private run = 0;

  constructor() {
    this.destroyRef.onDestroy(() => this.run++);
    effect(() => {
      this.params();
      untracked(() => void this.fetch());
    });
    // Editing the form clears the messages of the last failed save.
    effect(() => {
      this.draft();
      this.parts();
      untracked(() => {
        if (Object.keys(this.fieldErrors()).length > 0) {
          this.fieldErrors.set({});
        }
      });
    });
  }

  protected money(amount: number): string {
    return formatMoney(amount);
  }

  protected years(detail: VehiclePriceDetail): string {
    return yearsText(detail.yearFrom, detail.yearTo);
  }

  protected fieldError(field: ErrorField): string {
    return this.fieldErrors()[field]?.join(' ') ?? '';
  }

  protected fieldInvalid(field: ErrorField): 'true' | null {
    return this.fieldErrors()[field] ? 'true' : null;
  }

  protected describedBy(field: ErrorField, hint = ''): string | null {
    const ids = [hint, this.fieldErrors()[field] ? ERROR_IDS[field] : ''].filter((id) => id !== '');
    return ids.length > 0 ? ids.join(' ') : null;
  }

  protected edit(field: PriceField, value: string): void {
    this.draft.update((draft) => ({ ...draft, [field]: value }));
  }

  protected addPart(part: PartDraft): void {
    if (this.parts().some((existing) => existing.catalogItemId === part.catalogItemId)) {
      return;
    }
    this.parts.update((parts) => [...parts, part]);
  }

  protected setQuantity(catalogItemId: string, quantity: string): void {
    this.parts.update((parts) => parts.map((part) => (part.catalogItemId === catalogItemId ? { ...part, quantity } : part)));
  }

  protected removePart(catalogItemId: string): void {
    this.parts.update((parts) => parts.filter((part) => part.catalogItemId !== catalogItemId));
  }

  protected reload(): void {
    void this.fetch();
  }

  protected async save(event: Event): Promise<void> {
    event.preventDefault();
    const d = this.detail();
    if (this.saving() || !this.changed()) {
      return;
    }
    const sentDraft = this.draft();
    const sentParts = this.parts();
    const built = priceBody(sentDraft, sentParts, d ? { kind: 'edit', expectedUpdatedAt: d.updatedAt } : { kind: 'new' });
    if (built.kind === 'invalid') {
      const byField: Record<string, string[]> = {};
      for (const [field, message] of Object.entries(built.errors)) {
        byField[field] = [message];
      }
      for (const [id, message] of Object.entries(built.partErrors)) {
        byField[`part:${id}`] = [message];
      }
      this.showInvalid(byField, [], sentParts);
      return;
    }
    const run = this.run;
    const sentIds = sentParts.map((part) => part.catalogItemId);
    this.saving.set(true);
    this.fieldErrors.set({});
    this.saveStatus.set({ kind: 'working', text: d ? 'Saving…' : 'Making the price…' });
    const result = d ? await this.api.save(d.id, built.body, sentIds) : await this.api.create(built.body, sentIds);
    if (run !== this.run) {
      return;
    }
    this.saving.set(false);
    switch (result.kind) {
      case 'ok':
        if (!d) {
          // The page of the new entry is another page: what the admin typed while the POST was out goes with the navigation.
          const draft = this.draft();
          const parts = this.parts();
          const draftEdited = draftKey(draft) !== draftKey(sentDraft);
          const partsEdited = partsKey(parts) !== partsKey(sentParts);
          if (draftEdited || partsEdited) {
            this.carry.put(result.value.id, { draft: draftEdited ? draft : undefined, parts: partsEdited ? parts : undefined });
          }
          if (!(await this.router.navigate(['/vehicle-prices', result.value.id], { replaceUrl: true }))) {
            this.carry.clear();
          }
          return;
        }
        this.show(result.value, { draft: draftKey(sentDraft), parts: partsKey(sentParts) });
        this.saveStatus.set({ kind: 'done', text: 'Saved: the price is updated.' });
        return;
      case 'not-found':
        this.detail.set(null);
        this.load.set('missing');
        return;
      case 'invalid':
        this.showInvalid(result.byField, result.other, sentParts);
        return;
      default:
        this.saveStatus.set(statusOf(result, 'price'));
    }
  }

  protected async toggleActive(event: Event): Promise<void> {
    const d = this.detail();
    const box = event.target as HTMLInputElement;
    if (!d || this.togglingActive()) {
      box.checked = d?.isActive ?? false;
      return;
    }
    const want = box.checked;
    const run = this.run;
    this.togglingActive.set(true);
    this.activeStatus.set({ kind: 'working', text: want ? 'Turning it on…' : 'Turning it off…' });
    const result = await this.api.setActive(d.id, want, d.updatedAt);
    if (run !== this.run) {
      return;
    }
    this.togglingActive.set(false);
    if (result.kind === 'ok') {
      this.show(result.value);
      this.activeStatus.set({ kind: 'done', text: result.value.isActive ? 'Turned on.' : 'Turned off.' });
      return;
    }
    // The box goes back to what the entry is: nothing was changed.
    box.checked = d.isActive;
    if (result.kind === 'not-found') {
      this.detail.set(null);
      this.load.set('missing');
    } else {
      this.activeStatus.set(statusOf(result, 'price'));
    }
  }

  protected async remove(): Promise<void> {
    const d = this.detail();
    if (!d || this.deleting()) {
      return;
    }
    const run = this.run;
    this.deleting.set(true);
    this.deleteStatus.set({ kind: 'working', text: 'Deleting…' });
    const result = await this.api.remove(d.id, d.updatedAt);
    if (run !== this.run) {
      return;
    }
    this.deleting.set(false);
    if (result.kind === 'ok' || result.kind === 'not-found') {
      // An entry that is already gone is what the admin wanted.
      await this.router.navigate(['/vehicle-prices'], { queryParams: this.memory.params() });
      return;
    }
    this.confirming.set(false);
    this.deleteStatus.set(statusOf(result, 'price'));
  }

  // The summary of a 400: the fields in the order of the form, then each part (by the code of the part that was sent), then what the
  // page has no place for.
  private showInvalid(byField: Readonly<Record<string, readonly string[]>>, other: readonly string[], sentParts: readonly PartDraft[]): void {
    const errors: FormStatusError[] = [];
    for (const field of FIELD_ORDER) {
      for (const message of byField[field] ?? []) {
        errors.push({ fieldId: FIELD_IDS[field], label: FIELD_LABELS[field], message });
      }
    }
    for (const part of sentParts) {
      for (const message of byField[`part:${part.catalogItemId}`] ?? []) {
        errors.push({ fieldId: `part-qty-${part.catalogItemId}`, label: part.code, message });
      }
    }
    const leftover = Object.entries(byField)
      .filter(([key]) => !(FIELD_ORDER as readonly string[]).includes(key) && !sentParts.some((part) => key === `part:${part.catalogItemId}`))
      .flatMap(([, messages]) => messages);
    this.fieldErrors.set(byField);
    this.saveStatus.set({ kind: 'invalid', errors, other: [...other, ...leftover] });
  }

  private async fetch(): Promise<void> {
    const run = ++this.run;
    const { id } = this.params();
    this.load.set('loading');
    this.loadStatus.set({ kind: 'working', text: 'Loading the vehicle price…' });
    this.saveStatus.set({ kind: 'idle' });
    this.activeStatus.set({ kind: 'idle' });
    this.deleteStatus.set({ kind: 'idle' });
    this.fieldErrors.set({});
    this.saving.set(false);
    this.togglingActive.set(false);
    this.confirming.set(false);
    this.deleting.set(false);
    this.choices.set(null);

    if (id !== null && !isVehiclePriceId(id)) {
      this.detail.set(null);
      this.load.set('missing');
      return;
    }
    if (id === null) {
      // A new entry: nothing to read but the items a part can be picked from.
      this.detail.set(null);
      this.setDraft(emptyDraft(), []);
      await this.fetchChoices(run);
      if (run === this.run) {
        this.load.set('ready');
      }
      return;
    }

    const [result] = await Promise.all([this.api.get(id), this.fetchChoices(run)]);
    if (run !== this.run) {
      return;
    }
    switch (result.kind) {
      case 'ok':
        this.detail.set(result.value);
        this.setDraft(draftFromDetail(result.value), partsFromDetail(result.value));
        this.putCarried(this.carry.take(result.value.id));
        this.load.set('ready');
        return;
      case 'not-found':
        this.detail.set(null);
        this.load.set('missing');
        return;
      default:
        this.detail.set(null);
        this.loadStatus.set(statusOf(result, 'vehicle price'));
        this.load.set('failed');
    }
  }

  // The items a part can be picked from. Without them the page still shows and saves the stored parts, and says a part can't be added.
  private async fetchChoices(run: number): Promise<void> {
    const result = await this.api.builderItems();
    if (run === this.run && result.kind === 'ok') {
      this.choices.set(result.value);
    }
  }

  // The edits carried over from the form this entry was made on go back over what was loaded, and count as changed.
  private putCarried(carried: PriceCarry | null): void {
    if (carried?.draft) {
      this.draft.set(carried.draft);
    }
    if (carried?.parts) {
      this.parts.set(carried.parts);
    }
  }

  private setDraft(draft: PriceDraft, parts: readonly PartDraft[]): void {
    this.draft.set(draft);
    this.parts.set(parts);
    this.loadedDraftKey.set(draftKey(draft));
    this.loadedPartsKey.set(partsKey(parts));
  }

  // Puts an answer on the page and the form back to match it. After a save, `sent` is what that save carried: the fields and the
  // parts are each brought back to the answer only while they still equal what was sent, so an edit made while the save was out is
  // kept (the next save sends it against the version just answered). An answer to a call that carried no fields (turning the entry
  // on or off) keeps whatever the admin has typed and not yet saved.
  private show(detail: VehiclePriceDetail, sent?: { readonly draft: string; readonly parts: string }): void {
    const draftEdited = sent === undefined ? draftKey(this.draft()) !== this.loadedDraftKey() : draftKey(this.draft()) !== sent.draft;
    const partsEdited = sent === undefined ? partsKey(this.parts()) !== this.loadedPartsKey() : partsKey(this.parts()) !== sent.parts;
    this.detail.set(detail);
    const freshDraft = draftFromDetail(detail);
    const freshParts = partsFromDetail(detail);
    this.loadedDraftKey.set(draftKey(freshDraft));
    this.loadedPartsKey.set(partsKey(freshParts));
    if (!draftEdited) {
      this.draft.set(freshDraft);
    }
    if (!partsEdited) {
      this.parts.set(freshParts);
    }
  }
}
