import { ChangeDetectionStrategy, Component, computed, input, output, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { type BuilderItem } from '../quotes/quote-models';
import { type PartDraft } from './vehicle-price-draft';
import { MAX_PARTS, formatMoney } from './vehicle-price-models';

// The parts list of one vehicle price: the car catalog items that go on a customer's quote with it, each with a quantity. The page
// owns the list and saves it whole with the rest of the entry; this component only shows it and says what the admin did (add a part,
// change a quantity, remove one). The picker offers the car quote builder's items, which are the ones the API accepts as a part. The
// table keeps no order, so there are no up and down buttons. A part the API no longer accepts (its item was turned off) keeps its row,
// says so with its code and name, and can only be removed. Every price shown is the catalog's price now, only formatted: nothing is
// multiplied by a quantity here.
@Component({
  selector: 'aj-vehicle-price-parts',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink],
  styleUrl: './vehicle-price-parts.css',
  template: `
    @if (parts().length === 0) {
      <p class="muted">This price has no parts. Add the catalog items that go on the quote, or give labor hours.</p>
    } @else {
      <ul class="parts">
        @for (part of parts(); track part.catalogItemId) {
          <li>
            <span class="part-name">
              <span>{{ part.name }}</span>
              <span class="muted num">{{ part.code }}@if (priceText(part.catalogItemId); as price) {, {{ price }} each}</span>
              @if (unavailable().has(part.catalogItemId)) {
                <span class="unavailable hint">{{ part.code }} ({{ part.name }}) can't be a part now: it is turned off or can't be put on a quote. Remove it to save this price.</span>
              }
            </span>
            <span class="field part-qty">
              <label [for]="'part-qty-' + part.catalogItemId">Quantity<span class="sr-only"> of {{ part.code }}</span></label>
              <input
                [id]="'part-qty-' + part.catalogItemId"
                class="input num"
                type="text"
                inputmode="decimal"
                autocomplete="off"
                [disabled]="unavailable().has(part.catalogItemId)"
                [attr.aria-invalid]="errors()[key(part.catalogItemId)] ? 'true' : null"
                [attr.aria-describedby]="errors()[key(part.catalogItemId)] ? 'part-error-' + part.catalogItemId : null"
                [value]="part.quantity"
                (input)="quantity.emit({ catalogItemId: part.catalogItemId, quantity: $any($event.target).value })"
              />
            </span>
            <button type="button" class="btn btn-quiet" [attr.aria-label]="'Remove ' + part.code + ' from the parts'" (click)="remove.emit(part.catalogItemId)">Remove</button>
            @if (errors()[key(part.catalogItemId)]; as messages) {
              <p [id]="'part-error-' + part.catalogItemId" class="field-error part-error"><span class="sr-only">Error: </span>{{ messages.join(' ') }}</p>
            }
          </li>
        }
      </ul>
    }
    @if (listError() !== '') {
      <p id="parts-error" class="field-error"><span class="sr-only">Error: </span>{{ listError() }}</p>
    }

    @if (choices(); as items) {
      @if (items.length === 0) {
        <p class="parts-empty hint">The car catalog has no items that can be a part yet. Make them in the <a [routerLink]="['/catalog']" [queryParams]="{ site: 'car' }">car catalog</a>, or price this entry with labor hours alone.</p>
      } @else {
        <div class="add">
          <h3 class="add-title">Add a part</h3>
          @if (parts().length >= maxParts) {
            <p class="hint">A price has at most {{ maxParts }} parts.</p>
          } @else {
            <div class="add-fields">
              <div class="field grow">
                <label for="part-pick">Item</label>
                <select id="part-pick" class="select" (change)="picked.set($any($event.target).value)">
                  <option value="" [selected]="picked() === ''">Choose an item</option>
                  @for (item of available(); track item.id) {
                    <option [value]="item.id" [selected]="picked() === item.id">{{ item.name }} ({{ item.code }})</option>
                  }
                </select>
              </div>
              <div class="field">
                <label for="part-new-qty">Quantity</label>
                <input
                  id="part-new-qty"
                  class="input num"
                  type="text"
                  inputmode="decimal"
                  autocomplete="off"
                  [value]="newQuantity()"
                  (input)="newQuantity.set($any($event.target).value)"
                  (keydown.enter)="$event.preventDefault(); addPicked()"
                />
              </div>
            </div>
            <button type="button" class="btn btn-quiet" [disabled]="picked() === ''" (click)="addPicked()">Add part</button>
          }
        </div>
      }
    } @else {
      <p class="parts-missing notice">The list of car catalog items could not be loaded, so a part can't be added now. Reload the page to try again.</p>
    }
  `,
})
export class VehiclePriceParts {
  readonly parts = input.required<readonly PartDraft[]>();
  // The car quote builder's items, to pick a part from; null when the list could not be loaded.
  readonly choices = input.required<readonly BuilderItem[] | null>();
  // The catalog price now of each part, by catalog item id.
  readonly prices = input.required<Readonly<Record<string, number>>>();
  // The parts that can no longer be one.
  readonly unavailable = input.required<ReadonlySet<string>>();
  // The API's messages for a part (key `part:<id>`), from the last 400.
  readonly errors = input.required<Readonly<Record<string, readonly string[]>>>();
  // The API's message about the list as a whole ("A price has at most 20 parts.").
  readonly listError = input('');

  readonly add = output<PartDraft>();
  readonly quantity = output<{ readonly catalogItemId: string; readonly quantity: string }>();
  readonly remove = output<string>();

  protected readonly maxParts = MAX_PARTS;
  protected readonly picked = signal('');
  protected readonly newQuantity = signal('1');

  // The items that can still be added: not one already in the list.
  protected readonly available = computed(() => {
    const taken = new Set(this.parts().map((part) => part.catalogItemId));
    return (this.choices() ?? []).filter((item) => !taken.has(item.id));
  });

  protected key(catalogItemId: string): string {
    return `part:${catalogItemId}`;
  }

  protected priceText(catalogItemId: string): string {
    const price = this.prices()[catalogItemId];
    return price === undefined ? '' : formatMoney(price);
  }

  protected addPicked(): void {
    const item = (this.choices() ?? []).find((candidate) => candidate.id === this.picked());
    if (!item || this.parts().length >= MAX_PARTS || this.parts().some((part) => part.catalogItemId === item.id)) {
      return;
    }
    this.add.emit({ catalogItemId: item.id, code: item.code, name: item.name, quantity: this.newQuantity().trim() === '' ? '1' : this.newQuantity().trim() });
    this.picked.set('');
    this.newQuantity.set('1');
  }
}
