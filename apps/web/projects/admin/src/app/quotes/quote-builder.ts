import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  InjectionToken,
  computed,
  effect,
  inject,
  input,
  output,
  signal,
  untracked,
} from '@angular/core';
import { type FormStatusError, retryText } from '@aj/shared';
import { type AdminStatusState, AdminStatus } from '../ui/admin-status';
import { ADMIN_OFFLINE_COPY } from '../ui/admin-frame';
import { statusOf } from '../consultations/consultation-api';
import { type LineRequest, type PriceRequest, QuoteApi } from './quote-api';
import {
  type BuilderInfo,
  type Calculation,
  DESCRIPTION_MAX,
  MAX_LINES,
  type QuoteDetail,
  type QuoteLine,
  formatCount,
  formatMoney,
  formatPercent,
} from './quote-models';

// How long after the last change the builder asks the API for the price. A test shortens it.
export const CALCULATE_DELAY = new InjectionToken<number>('calculate delay in ms', { providedIn: 'root', factory: () => 500 });

// What the admin has typed for one line. The numbers are text until they are sent: nothing here adds, multiplies or rounds.
interface DraftLine {
  // Stable for the life of the row, so a field's id does not move when lines are reordered.
  readonly key: number;
  readonly kind: 'catalog' | 'labor' | 'equipment';
  readonly itemId: string;
  readonly quantity: string;
  readonly description: string;
  readonly hours: string;
  // Purchased equipment: what we pay for one, as typed (the description and the quantity are the fields above).
  readonly cost: string;
  // A media panel the customer already has: it is priced at no charge. Only meaningful for an item the API says can be one.
  readonly existing: boolean;
  // The description a stored catalog line had when its item can no longer be chosen: the admin picks another.
  readonly was: string | null;
}

// A plain number as typed: digits, and decimals after a point.
const NUMBER = /^\d+(\.\d+)?$/;

// A whole number as typed (purchased equipment is counted in whole units).
const WHOLE = /^\d+$/;

// How the builder stands with the API's price for what is typed now. There is never a price on the page for inputs the API
// has not answered: while one is waited for, or could not be had, the panel says so instead of showing an older answer or $0.
type PriceState = 'incomplete' | 'waiting' | 'ready' | 'invalid' | 'offline' | 'rate-limited' | 'failed';

// The builder of a quote (shown when the API says the quote is editable): catalog lines, labor lines and purchased equipment lines, in order, and a
// discount. It re-prices an existing quote and never makes one. Every amount on it is an API answer (the calculate call, then the
// save's detail): the price is asked for 500 ms after the last change, one call per settled change, and an answer for older
// inputs is dropped. A save replaces the whole set of lines; the API refuses it (409) if the quote changed since it was opened.
@Component({
  selector: 'aj-quote-builder',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [AdminStatus],
  styleUrl: './quote-builder.css',
  template: `
    <section class="panel builder" aria-labelledby="builder-title">
      <h2 class="section-title" id="builder-title">Lines and price</h2>

      @switch (infoState()) {
        @case ('loading') {
          <p class="muted">Loading the catalog…</p>
        }
        @case ('failed') {
          <aj-admin-status [state]="infoStatus()" [retryable]="true" (retry)="loadInfo()" />
        }
        @case ('ready') {
          @if (!detail().priced && !dirty()) {
            <p class="notice-soft">This quote has no lines yet, so it has no price. Add the lines below and save to price it.</p>
          }

          @if (lineMessages('lines').length > 0) {
            <p class="field-error"><span class="sr-only">Error: </span>{{ lineMessages('lines').join(' ') }}</p>
          }

          <fieldset class="bare" [disabled]="saving()">
          <legend class="sr-only">Lines and discount</legend>
          @if (draft().length === 0) {
            <p class="muted empty">There are no lines on this quote.</p>
          } @else {
            <ol class="lines">
              @for (row of draft(); track row.key; let i = $index; let first = $first; let last = $last) {
                <li class="line">
                  <div class="line-head">
                    <h3 class="line-title">Line {{ i + 1 }}: {{ kindTitle(row.kind) }}</h3>
                    <div class="line-tools">
                      <button type="button" class="btn btn-quiet small" [disabled]="first || saving()" [attr.aria-label]="'Move line ' + (i + 1) + ' up'" (click)="move(i, -1)">Up</button>
                      <button type="button" class="btn btn-quiet small" [disabled]="last || saving()" [attr.aria-label]="'Move line ' + (i + 1) + ' down'" (click)="move(i, 1)">Down</button>
                      <button type="button" class="btn btn-quiet small" [disabled]="saving()" [attr.aria-label]="'Remove line ' + (i + 1)" (click)="remove(i)">Remove</button>
                    </div>
                  </div>

                  @if (lineMessages('lines[' + i + ']').length > 0) {
                    <p class="field-error"><span class="sr-only">Error: </span>{{ lineMessages('lines[' + i + ']').join(' ') }}</p>
                  }

                  @if (row.kind === 'catalog') {
                    <div class="fields">
                      <div class="field grow">
                        <label [for]="'line-' + row.key + '-item'">Item</label>
                        <select
                          class="select"
                          [id]="'line-' + row.key + '-item'"
                          [attr.aria-invalid]="invalid('lines[' + i + '].catalogItemId')"
                          [attr.aria-describedby]="describedBy('lines[' + i + '].catalogItemId', 'line-' + row.key + '-item-error')"
                          (change)="edit(i, { itemId: $any($event.target).value })"
                        >
                          <option value="" [selected]="row.itemId === ''">Choose an item</option>
                          @for (item of info().items; track item.id) {
                            <option [value]="item.id" [selected]="row.itemId === item.id">{{ item.name }} ({{ money(item.price) }} {{ item.unitLabel }})</option>
                          }
                        </select>
                        @if (row.was) {
                          <p class="hint">This line was "{{ row.was }}", which can't be chosen any more. Choose another item, or remove the line.</p>
                        }
                        @if (lineMessages('lines[' + i + '].catalogItemId'); as messages) {
                          @if (messages.length > 0) {
                            <p class="field-error" [id]="'line-' + row.key + '-item-error'"><span class="sr-only">Error: </span>{{ messages.join(' ') }}</p>
                          }
                        }
                      </div>
                      <div class="field small-field">
                        <label [for]="'line-' + row.key + '-quantity'">Quantity</label>
                        <input
                          class="input num"
                          type="text"
                          inputmode="decimal"
                          autocomplete="off"
                          [id]="'line-' + row.key + '-quantity'"
                          [value]="row.quantity"
                          [attr.aria-invalid]="invalid('lines[' + i + '].quantity') ?? (badNumber(row.quantity) ? 'true' : null)"
                          [attr.aria-describedby]="describedBy('lines[' + i + '].quantity', 'line-' + row.key + '-quantity-error')"
                          (input)="edit(i, { quantity: $any($event.target).value })"
                        />
                        @if (badNumber(row.quantity)) {
                          <p class="field-error"><span class="sr-only">Error: </span>Enter a number, such as 2 or 1.5.</p>
                        }
                        @if (lineMessages('lines[' + i + '].quantity'); as messages) {
                          @if (messages.length > 0) {
                            <p class="field-error" [id]="'line-' + row.key + '-quantity-error'"><span class="sr-only">Error: </span>{{ messages.join(' ') }}</p>
                          }
                        }
                      </div>
                      <p class="amount num" aria-live="polite">{{ amountText(i) }}</p>
                    </div>
                    @if (canBeExisting(row)) {
                      <div class="existing-line">
                        <input
                          type="checkbox"
                          [id]="'line-' + row.key + '-existing'"
                          [checked]="row.existing"
                          [attr.aria-invalid]="invalid('lines[' + i + '].existingPanel')"
                          [attr.aria-describedby]="describedBy('lines[' + i + '].existingPanel', 'line-' + row.key + '-existing-error')"
                          (change)="edit(i, { existing: $any($event.target).checked })"
                        />
                        <label [for]="'line-' + row.key + '-existing'">The customer already has this panel (no charge)</label>
                      </div>
                      @if (lineMessages('lines[' + i + '].existingPanel'); as messages) {
                        @if (messages.length > 0) {
                          <p class="field-error" [id]="'line-' + row.key + '-existing-error'"><span class="sr-only">Error: </span>{{ messages.join(' ') }}</p>
                        }
                      }
                    }
                  } @else if (row.kind === 'equipment') {
                    <div class="fields equipment-fields">
                      <div class="field grow">
                        <label [for]="'line-' + row.key + '-description'">What we are buying</label>
                        <input
                          class="input"
                          type="text"
                          autocomplete="off"
                          [attr.maxlength]="descriptionMax"
                          [id]="'line-' + row.key + '-description'"
                          [value]="row.description"
                          [attr.aria-invalid]="invalid('lines[' + i + '].equipment.description')"
                          [attr.aria-describedby]="describedBy('lines[' + i + '].equipment.description', 'line-' + row.key + '-description-error')"
                          (input)="edit(i, { description: $any($event.target).value })"
                        />
                        @if (lineMessages('lines[' + i + '].equipment.description'); as messages) {
                          @if (messages.length > 0) {
                            <p class="field-error" [id]="'line-' + row.key + '-description-error'"><span class="sr-only">Error: </span>{{ messages.join(' ') }}</p>
                          }
                        }
                      </div>
                      <div class="field small-field">
                        <label [for]="'line-' + row.key + '-quantity'">Quantity</label>
                        <input
                          class="input num"
                          type="text"
                          inputmode="numeric"
                          autocomplete="off"
                          [id]="'line-' + row.key + '-quantity'"
                          [value]="row.quantity"
                          [attr.aria-invalid]="invalid('lines[' + i + '].equipment.quantity') ?? (badWhole(row.quantity) ? 'true' : null)"
                          [attr.aria-describedby]="describedBy('lines[' + i + '].equipment.quantity', 'line-' + row.key + '-quantity-error')"
                          (input)="edit(i, { quantity: $any($event.target).value })"
                        />
                        @if (badWhole(row.quantity)) {
                          <p class="field-error"><span class="sr-only">Error: </span>Enter a whole number, such as 2.</p>
                        }
                        @if (lineMessages('lines[' + i + '].equipment.quantity'); as messages) {
                          @if (messages.length > 0) {
                            <p class="field-error" [id]="'line-' + row.key + '-quantity-error'"><span class="sr-only">Error: </span>{{ messages.join(' ') }}</p>
                          }
                        }
                      </div>
                      <div class="field small-field">
                        <label [for]="'line-' + row.key + '-cost'">Our cost for one</label>
                        <input
                          class="input num"
                          type="text"
                          inputmode="decimal"
                          autocomplete="off"
                          [id]="'line-' + row.key + '-cost'"
                          [value]="row.cost"
                          [attr.aria-invalid]="invalid('lines[' + i + '].equipment.unitCost') ?? (badNumber(row.cost) ? 'true' : null)"
                          [attr.aria-describedby]="describedBy('lines[' + i + '].equipment.unitCost', 'line-' + row.key + '-cost-error')"
                          (input)="edit(i, { cost: $any($event.target).value })"
                        />
                        @if (badNumber(row.cost)) {
                          <p class="field-error"><span class="sr-only">Error: </span>Enter a number, such as 400 or 12.50.</p>
                        }
                        @if (lineMessages('lines[' + i + '].equipment.unitCost'); as messages) {
                          @if (messages.length > 0) {
                            <p class="field-error" [id]="'line-' + row.key + '-cost-error'"><span class="sr-only">Error: </span>{{ messages.join(' ') }}</p>
                          }
                        }
                      </div>
                      <p class="amount num" aria-live="polite">{{ amountText(i) }}</p>
                    </div>
                    @if (info().equipmentFeePercent !== null) {
                      <p class="hint">The customer's price includes our {{ percent(info().equipmentFeePercent!) }} acquisition and stocking fee. They see one price for the line.</p>
                    }
                    @if (costText(i); as cost) {
                      <p class="hint">{{ cost }}</p>
                    }
                    @if (lineMessages('lines[' + i + '].equipment'); as messages) {
                      @if (messages.length > 0) {
                        <p class="field-error"><span class="sr-only">Error: </span>{{ messages.join(' ') }}</p>
                      }
                    }
                  } @else {
                    <div class="fields">
                      <div class="field grow">
                        <label [for]="'line-' + row.key + '-description'">What the labor is for</label>
                        <input
                          class="input"
                          type="text"
                          autocomplete="off"
                          [attr.maxlength]="descriptionMax"
                          [id]="'line-' + row.key + '-description'"
                          [value]="row.description"
                          [attr.aria-invalid]="invalid('lines[' + i + '].labor.description')"
                          [attr.aria-describedby]="describedBy('lines[' + i + '].labor.description', 'line-' + row.key + '-description-error')"
                          (input)="edit(i, { description: $any($event.target).value })"
                        />
                        @if (lineMessages('lines[' + i + '].labor.description'); as messages) {
                          @if (messages.length > 0) {
                            <p class="field-error" [id]="'line-' + row.key + '-description-error'"><span class="sr-only">Error: </span>{{ messages.join(' ') }}</p>
                          }
                        }
                      </div>
                      <div class="field small-field">
                        <label [for]="'line-' + row.key + '-hours'">Hours</label>
                        <input
                          class="input num"
                          type="text"
                          inputmode="decimal"
                          autocomplete="off"
                          [id]="'line-' + row.key + '-hours'"
                          [value]="row.hours"
                          [attr.aria-invalid]="invalid('lines[' + i + '].labor.hours') ?? (badNumber(row.hours) ? 'true' : null)"
                          [attr.aria-describedby]="describedBy('lines[' + i + '].labor.hours', 'line-' + row.key + '-hours-error')"
                          (input)="edit(i, { hours: $any($event.target).value })"
                        />
                        @if (badNumber(row.hours)) {
                          <p class="field-error"><span class="sr-only">Error: </span>Enter a number, such as 2 or 1.5.</p>
                        }
                        @if (lineMessages('lines[' + i + '].labor.hours'); as messages) {
                          @if (messages.length > 0) {
                            <p class="field-error" [id]="'line-' + row.key + '-hours-error'"><span class="sr-only">Error: </span>{{ messages.join(' ') }}</p>
                          }
                        }
                      </div>
                      <p class="amount num" aria-live="polite">{{ amountText(i) }}</p>
                    </div>
                    @if (info().laborRate !== null) {
                      <p class="hint">Labor is charged at {{ money(info().laborRate!) }} an hour.</p>
                    }
                    @if (lineMessages('lines[' + i + '].labor'); as messages) {
                      @if (messages.length > 0) {
                        <p class="field-error"><span class="sr-only">Error: </span>{{ messages.join(' ') }}</p>
                      }
                    }
                  }
                </li>
              }
            </ol>
          }

          <div class="adders">
            <button type="button" class="btn btn-quiet" [disabled]="draft().length >= maxLines || saving()" (click)="add('catalog')">Add a catalog line</button>
            <button type="button" class="btn btn-quiet" [disabled]="draft().length >= maxLines || saving() || info().laborRate === null" (click)="add('labor')">Add a labor line</button>
            @if (info().equipmentFeePercent !== null) {
              <button type="button" class="btn btn-quiet" [disabled]="draft().length >= maxLines || saving()" (click)="add('equipment')">Add purchased equipment</button>
            }
          </div>
          @if (info().laborRate === null) {
            <p class="hint">The labor rate is not set for this site, so labor lines can't be added.</p>
          }
          @if (draft().length >= maxLines) {
            <p class="hint">A quote has at most {{ maxLines }} lines.</p>
          }

          <div class="field discount">
            <label for="builder-discount">Discount (percent)</label>
            <input
              id="builder-discount"
              class="input num"
              type="text"
              inputmode="decimal"
              autocomplete="off"
              [value]="discount()"
              [attr.aria-invalid]="invalid('discountPercent') ?? (badNumber(discount()) || discount().trim() === '' ? 'true' : null)"
              [attr.aria-describedby]="describedBy('discountPercent', 'discount-error')"
              (input)="setDiscount($any($event.target).value)"
            />
            <p class="hint">From 0 to 100, with up to 2 decimals. The API takes it off the subtotal.</p>
            @if (badNumber(discount()) || discount().trim() === '') {
              <p class="field-error"><span class="sr-only">Error: </span>Enter a number from 0 to 100.</p>
            }
            @if (lineMessages('discountPercent'); as messages) {
              @if (messages.length > 0) {
                <p class="field-error" id="discount-error"><span class="sr-only">Error: </span>{{ messages.join(' ') }}</p>
              }
            }
          </div>

          </fieldset>

          <div class="totals" role="status" aria-live="polite" aria-labelledby="totals-title">
            <h3 class="totals-title" id="totals-title">Price</h3>
            @if (shown(); as amounts) {
              <dl class="facts">
                <dt>Subtotal</dt>
                <dd class="num">{{ amounts.priced ? money(amounts.subtotal) : 'Not priced' }}</dd>
                <dt>Discount</dt>
                <dd class="num">{{ percent(amounts.discountPercent) }}</dd>
                <dt>Total</dt>
                <dd class="num total">{{ amounts.priced ? money(amounts.total) : 'Not priced' }}</dd>
                <dt>Deposit</dt>
                <dd class="num">{{ money(amounts.deposit) }}</dd>
              </dl>
              @if (!amounts.priced) {
                <p class="hint">These lines are not priced yet: the total is not a price.</p>
              }
              @if (!dirty()) {
                <p class="hint">These are the saved amounts.</p>
              }
            } @else {
              <p class="muted price-note">{{ priceNote() }}</p>
              @if (priceState() === 'offline' || priceState() === 'failed' || priceState() === 'rate-limited') {
                <button type="button" class="btn btn-quiet" (click)="retryPrice()">Try again</button>
              }
            }
          </div>

          <div class="save-row">
            <button type="button" class="btn btn-primary" [disabled]="!canSave()" [attr.aria-busy]="saving()" (click)="save()">
              {{ saving() ? 'Saving…' : 'Save lines and price' }}
            </button>
            @if (!dirty()) {
              <span class="hint">Change a line or the discount to save.</span>
            } @else if (priceState() !== 'ready') {
              <span class="hint">Save is available once the price above is worked out.</span>
            }
          </div>
          <aj-admin-status class="save-status" [state]="saveStatus()" reloadLabel="Reload this quote" (reload)="reload()" />
        }
      }
    </section>
  `,
})
export class QuoteBuilder {
  private readonly api = inject(QuoteApi);
  private readonly delay = inject(CALCULATE_DELAY);
  private readonly destroyRef = inject(DestroyRef);

  readonly detail = input.required<QuoteDetail>();
  // The saved quote, as the API answered it.
  readonly saved = output<QuoteDetail>();
  // The admin asked to reload the quote after a 409.
  readonly stale = output<void>();

  // Only a change of site asks for the catalog again, not each new version of the quote.
  private readonly site = computed(() => this.detail().site);

  protected readonly maxLines = MAX_LINES;
  protected readonly descriptionMax = DESCRIPTION_MAX;

  protected readonly infoState = signal<'loading' | 'ready' | 'failed'>('loading');
  protected readonly infoStatus = signal<AdminStatusState>({ kind: 'idle' });
  private readonly infoValue = signal<BuilderInfo>({ laborRate: null, items: [], equipmentFeePercent: null });
  protected readonly info = this.infoValue.asReadonly();

  protected readonly draft = signal<readonly DraftLine[]>([]);
  protected readonly discount = signal('0');
  // What the draft looked like when it was last set from the API's quote: the admin's changes are measured from here.
  // Null until the catalog and the quote have been read: nothing is asked for before there is a draft to measure from.
  private readonly baseline = signal<string | null>(null);

  protected readonly calculation = signal<Calculation | null>(null);
  protected readonly priceState = signal<PriceState>('incomplete');
  private readonly priceDetail = signal<string | undefined>(undefined);
  private readonly priceRetryAfter = signal<number | undefined>(undefined);
  private readonly fieldErrors = signal<Readonly<Record<string, readonly string[]>>>({});

  protected readonly saving = signal(false);
  protected readonly saveStatus = signal<AdminStatusState>({ kind: 'idle' });

  private nextKey = 1;
  private timer: ReturnType<typeof setTimeout> | undefined;
  // Each price asked for takes a number; an answer for an older one is dropped.
  private run = 0;
  // Each load of the catalog takes a number too.
  private infoRun = 0;
  // What the draft was last set from.
  private loadedKey: string | null = null;
  private loadedInfo: BuilderInfo | null = null;

  // What would be sent, or null while a line is not finished (no item chosen, a number missing) or the discount is not a number.
  protected readonly request = computed<PriceRequest | null>(() => {
    const discount = this.discount().trim();
    if (!NUMBER.test(discount)) {
      return null;
    }
    const lines: LineRequest[] = [];
    for (const row of this.draft()) {
      if (row.kind === 'catalog') {
        if (row.itemId === '' || !NUMBER.test(row.quantity.trim())) {
          return null;
        }
        const quantity = Number(row.quantity.trim());
        lines.push(this.canBeExisting(row) && row.existing ? { catalogItemId: row.itemId, quantity, existingPanel: true } : { catalogItemId: row.itemId, quantity });
      } else if (row.kind === 'equipment') {
        if (row.description.trim() === '' || !WHOLE.test(row.quantity.trim()) || !NUMBER.test(row.cost.trim())) {
          return null;
        }
        lines.push({ equipment: { description: row.description.trim(), quantity: Number(row.quantity.trim()), unitCost: Number(row.cost.trim()) } });
      } else {
        if (row.description.trim() === '' || !NUMBER.test(row.hours.trim())) {
          return null;
        }
        lines.push({ labor: { description: row.description.trim(), hours: Number(row.hours.trim()) } });
      }
    }
    return { discountPercent: Number(discount), lines };
  });

  private readonly draftKey = computed(() =>
    JSON.stringify([this.discount().trim(), this.draft().map((row) => [row.kind, row.itemId, row.quantity.trim(), row.description.trim(), row.hours.trim(), row.cost.trim(), this.canBeExisting(row) && row.existing])]),
  );
  protected readonly dirty = computed(() => {
    const baseline = this.baseline();
    return baseline !== null && this.draftKey() !== baseline;
  });

  // The amounts on the page: the saved ones while nothing has changed, and the API's answer for what is typed now once it has
  // come. Never a number for inputs the API has not answered.
  protected readonly shown = computed(() => {
    if (!this.dirty()) {
      const d = this.detail();
      return { subtotal: d.subtotal, discountPercent: d.discountPercent, total: d.total, deposit: d.deposit, priced: d.priced };
    }
    const answer = this.calculation();
    return this.priceState() === 'ready' && answer !== null ? answer : null;
  });

  protected readonly canSave = computed(() => this.dirty() && this.priceState() === 'ready' && this.calculation() !== null && !this.saving());

  protected readonly priceNote = computed(() => {
    switch (this.priceState()) {
      case 'incomplete':
        return 'Finish every line and the discount to see the price.';
      case 'waiting':
        return 'Working out the price…';
      case 'invalid':
        return 'The price could not be worked out for these lines. Fix the fields marked above.';
      case 'offline':
        return ADMIN_OFFLINE_COPY;
      case 'rate-limited': {
        const when = retryText(this.priceRetryAfter());
        return `${this.priceDetail() ?? 'Too many requests just now.'}${when ? ` You can ${when}.` : ''}`;
      }
      default:
        return this.priceDetail() ?? 'The price could not be worked out. Try again.';
    }
  });

  constructor() {
    this.destroyRef.onDestroy(() => clearTimeout(this.timer));

    // The catalog and the labor rate of the quote's site, asked for when the builder opens (and when the site changes).
    effect(() => {
      const site = this.site();
      untracked(() => void this.fetchInfo(site));
    });

    // The draft starts from the stored lines, and goes back to them when the API gives a quote whose lines are not the ones the
    // draft started from (a save, or a reload after someone else's change). A new version with the same lines (a status move)
    // leaves what the admin has typed alone: the next save is made against the new version. Only a save re-prices the lines.
    effect(() => {
      const d = this.detail();
      const info = this.infoValue();
      const ready = this.infoState() === 'ready';
      untracked(() => {
        if (!ready) {
          return;
        }
        const key = JSON.stringify([d.site, d.quoteNumber, d.discountPercent, d.lines.map((line) => line.id)]);
        if (key !== this.loadedKey || info !== this.loadedInfo) {
          this.loadedKey = key;
          this.loadedInfo = info;
          this.resetFrom(d, info);
        }
      });
    });

    // A change of what would be sent asks the API for the price once it has settled.
    effect(() => {
      const request = this.request();
      const dirty = this.dirty();
      untracked(() => this.schedule(dirty ? request : null, dirty));
    });
  }

  protected money(amount: number): string {
    return formatMoney(amount);
  }

  protected percent(amount: number): string {
    return formatPercent(amount);
  }

  protected badNumber(text: string): boolean {
    return text.trim() !== '' && !NUMBER.test(text.trim());
  }

  // What a line costs, from the API's answer for the lines as typed: nothing is shown before the answer is there.
  protected amountText(index: number): string {
    const answer = this.priceState() === 'ready' ? this.calculation() : null;
    if (this.dirty()) {
      const line = answer?.lines[index];
      return line ? `${formatCount(line.quantity)} at ${formatMoney(line.unitPrice)} = ${formatMoney(line.lineTotal)}` : 'Price not worked out yet';
    }
    const stored: QuoteLine | undefined = this.detail().lines[index];
    return stored ? `${formatCount(stored.quantity)} at ${formatMoney(stored.unitPrice)} = ${formatMoney(stored.lineTotal)}` : 'Price not worked out yet';
  }

  // What the line cost us and the fee inside its price, from the API's answer (the saved quote's while nothing has changed).
  // Empty for a line that is not purchased equipment, and before the answer is there.
  protected costText(index: number): string {
    const answer = this.priceState() === 'ready' ? this.calculation() : null;
    const line: { unitCost: number | null; fee: number | null } | undefined = this.dirty() ? answer?.lines[index] : this.detail().lines[index];
    return line && line.unitCost !== null && line.fee !== null ? `Our cost ${formatMoney(line.unitCost)} for one, fee ${formatMoney(line.fee)} in the line's price.` : '';
  }

  protected kindTitle(kind: DraftLine['kind']): string {
    return kind === 'labor' ? 'Labor' : kind === 'equipment' ? 'Purchased equipment' : 'Catalog item';
  }

  protected badWhole(text: string): boolean {
    return text.trim() !== '' && !WHOLE.test(text.trim());
  }

  protected lineMessages(path: string): readonly string[] {
    return this.fieldErrors()[path] ?? [];
  }

  protected invalid(path: string): 'true' | null {
    return this.fieldErrors()[path] ? 'true' : null;
  }

  protected describedBy(path: string, errorId: string): string | null {
    return this.fieldErrors()[path] ? errorId : null;
  }

  protected add(kind: DraftLine['kind']): void {
    if (this.draft().length >= MAX_LINES) {
      return;
    }
    this.draft.update((rows) => [...rows, { key: this.nextKey++, kind, itemId: '', quantity: '1', description: '', hours: '1', cost: '', existing: false, was: null }]);
    this.touched();
  }

  protected remove(index: number): void {
    this.draft.update((rows) => rows.filter((_, i) => i !== index));
    this.touched();
  }

  protected move(index: number, by: -1 | 1): void {
    const target = index + by;
    this.draft.update((rows) => {
      if (target < 0 || target >= rows.length) {
        return rows;
      }
      const next = [...rows];
      [next[index], next[target]] = [next[target], next[index]];
      return next;
    });
    this.touched();
  }

  // Whether a line may carry the mark: its chosen item is one the API says can be a panel the customer already has.
  protected canBeExisting(row: DraftLine): boolean {
    return row.kind === 'catalog' && this.info().items.some((item) => item.id === row.itemId && item.canBeExistingPanel);
  }

  protected edit(index: number, change: Partial<Pick<DraftLine, 'itemId' | 'quantity' | 'description' | 'hours' | 'cost' | 'existing'>>): void {
    // Another item is another line: the mark is for the panel that was chosen, so a new choice starts without it.
    const reset = change.itemId !== undefined ? { existing: false } : {};
    this.draft.update((rows) => rows.map((row, i) => (i === index ? { ...row, ...change, ...reset, was: change.itemId ? null : row.was } : row)));
    this.touched();
  }

  protected setDiscount(value: string): void {
    this.discount.set(value);
    this.touched();
  }

  protected retryPrice(): void {
    const request = this.request();
    if (request) {
      this.schedule(request, true, true);
    }
  }

  protected reload(): void {
    this.saveStatus.set({ kind: 'idle' });
    this.stale.emit();
  }

  protected loadInfo(): void {
    void this.fetchInfo(this.detail().site);
  }

  protected async save(): Promise<void> {
    const d = this.detail();
    const request = this.request();
    if (!request || !this.canSave()) {
      return;
    }
    const run = ++this.run;
    clearTimeout(this.timer);
    this.saving.set(true);
    this.fieldErrors.set({});
    this.saveStatus.set({ kind: 'working', text: 'Saving the lines…' });
    const result = await this.api.saveLines(d.site, d.quoteNumber, { ...request, expectedStatus: d.status, expectedUpdatedAt: d.updatedAt });
    if (run !== this.run) {
      return;
    }
    this.saving.set(false);
    switch (result.kind) {
      case 'ok':
        this.saveStatus.set({ kind: 'done', text: 'Saved: the lines and the price.' });
        this.saved.emit(result.value);
        return;
      case 'invalid': {
        // The draft is kept as it was typed: only the messages are added.
        this.fieldErrors.set(result.byField);
        this.saveStatus.set({ kind: 'invalid', errors: this.errorLinks(result.byField), other: result.other });
        // The inputs did not change, so the answer for them still stands; the save is simply not available until they do.
        this.priceState.set('invalid');
        return;
      }
      case 'not-found':
        this.saveStatus.set({ kind: 'failed', detail: 'The quote could not be found.' });
        return;
      default:
        this.saveStatus.set(statusOf(result, 'change'));
    }
  }

  private async fetchInfo(site: string): Promise<void> {
    const run = ++this.infoRun;
    this.infoState.set('loading');
    const result = await this.api.builder(site);
    if (run !== this.infoRun) {
      return;
    }
    if (result.kind === 'ok') {
      this.infoValue.set(result.value);
      this.infoState.set('ready');
      this.infoStatus.set({ kind: 'idle' });
    } else {
      this.infoStatus.set(statusOf(result, 'catalog'));
      this.infoState.set('failed');
    }
  }

  // The draft from a quote the API gave: its stored lines, and its discount. A stored catalog line whose item the builder no
  // longer offers (inactive now) keeps its place with no item chosen, and says what it was.
  private resetFrom(detail: QuoteDetail, info: BuilderInfo): void {
    const rows: DraftLine[] = detail.lines.map((line) => {
      if (line.isLabor) {
        return { key: this.nextKey++, kind: 'labor', itemId: '', quantity: '', description: line.description, hours: String(line.laborHours ?? line.quantity), cost: '', existing: false, was: null };
      }
      // A line with a cost is purchased equipment. A line with no catalog item and no cost is one whose item was deleted: it
      // is a catalog line with no item chosen, below.
      if (line.unitCost !== null) {
        return { key: this.nextKey++, kind: 'equipment', itemId: '', quantity: String(line.quantity), description: line.description, hours: '', cost: String(line.unitCost), existing: false, was: null };
      }
      const offered = line.catalogItemId !== null && info.items.some((item) => item.id === line.catalogItemId);
      return {
        key: this.nextKey++,
        kind: 'catalog',
        itemId: offered ? line.catalogItemId! : '',
        quantity: String(line.quantity),
        description: '',
        hours: '',
        cost: '',
        existing: offered && line.existingPanel,
        was: offered ? null : line.description,
      };
    });
    this.draft.set(rows);
    this.discount.set(String(detail.discountPercent));
    this.baseline.set(this.draftKey());
    this.fieldErrors.set({});
    this.calculation.set(null);
    this.priceState.set('incomplete');
  }

  // Any change of the form: the messages of the last 400 and the last save's status are about inputs that are gone.
  private touched(): void {
    if (Object.keys(this.fieldErrors()).length > 0) {
      this.fieldErrors.set({});
    }
    if (this.saveStatus().kind !== 'idle' && this.saveStatus().kind !== 'working') {
      this.saveStatus.set({ kind: 'idle' });
    }
  }

  // Forgets the answer for the old inputs at once, and asks for the new ones after the delay (or now, for a retry). `request` is
  // null while there is nothing to ask: the form is unfinished, or nothing has changed from the saved quote.
  private schedule(request: PriceRequest | null, dirty: boolean, now = false): void {
    clearTimeout(this.timer);
    const run = ++this.run;
    this.calculation.set(null);
    if (!dirty || request === null) {
      this.priceState.set('incomplete');
      return;
    }
    this.priceState.set('waiting');
    this.timer = setTimeout(() => void this.price(request, run), now ? 0 : this.delay);
  }

  private async price(request: PriceRequest, run: number): Promise<void> {
    const d = this.detail();
    const result = await this.api.calculate(d.site, d.quoteNumber, request);
    if (run !== this.run) {
      return;
    }
    switch (result.kind) {
      case 'ok':
        this.calculation.set(result.value);
        this.priceState.set('ready');
        return;
      case 'invalid':
        this.fieldErrors.set(result.byField);
        this.priceState.set('invalid');
        return;
      case 'offline':
        this.priceState.set('offline');
        return;
      case 'rate-limited':
        this.priceDetail.set(result.detail);
        this.priceRetryAfter.set(result.retryAfter);
        this.priceState.set('rate-limited');
        return;
      case 'conflict':
        // A calculation writes nothing, so it has no version to disagree about; a 409 would mean the quote cannot be priced as it is.
        this.priceDetail.set(result.detail);
        this.priceState.set('failed');
        return;
      case 'not-found':
        this.priceDetail.set('The quote could not be found.');
        this.priceState.set('failed');
        return;
      default:
        this.priceDetail.set(result.detail);
        this.priceState.set('failed');
    }
  }

  // The summary of a failed save: each message linked to the control it is about.
  private errorLinks(byField: Readonly<Record<string, readonly string[]>>): FormStatusError[] {
    const rows = this.draft();
    const errors: FormStatusError[] = [];
    for (const [path, messages] of Object.entries(byField)) {
      const target = this.target(path, rows);
      for (const message of messages) {
        errors.push({ fieldId: target.id, label: target.label, message });
      }
    }
    return errors;
  }

  private target(path: string, rows: readonly DraftLine[]): { id: string; label: string } {
    if (path === 'discountPercent') {
      return { id: 'builder-discount', label: 'Discount' };
    }
    const match = /^lines\[(\d+)\](?:\.(.+))?$/.exec(path);
    if (!match) {
      return { id: 'builder-title', label: 'Lines' };
    }
    const row = rows[Number(match[1])];
    const label = `Line ${Number(match[1]) + 1}`;
    if (!row) {
      return { id: 'builder-title', label };
    }
    switch (match[2]) {
      case 'catalogItemId':
        return { id: `line-${row.key}-item`, label: `${label} item` };
      case 'quantity':
        return { id: `line-${row.key}-quantity`, label: `${label} quantity` };
      case 'existingPanel':
        return { id: `line-${row.key}-existing`, label: `${label} existing panel` };
      case 'labor.description':
      case 'equipment.description':
        return { id: `line-${row.key}-description`, label: `${label} description` };
      case 'equipment.quantity':
        return { id: `line-${row.key}-quantity`, label: `${label} quantity` };
      case 'equipment.unitCost':
        return { id: `line-${row.key}-cost`, label: `${label} cost for one` };
      case 'labor.hours':
        return { id: `line-${row.key}-hours`, label: `${label} hours` };
      default:
        return { id: row.kind === 'catalog' ? `line-${row.key}-item` : `line-${row.key}-description`, label };
    }
  }
}
