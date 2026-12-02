import { ChangeDetectionStrategy, Component, computed, effect, inject, input, output, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { statusOf } from '../consultations/consultation-api';
import { type AdminStatusState, AdminStatus } from '../ui/admin-status';
import { CatalogApi } from './catalog-api';
import { type PartDraft, partsBody, partsFromDetail, partsKey } from './catalog-draft';
import { type CatalogDetail, type CatalogListItem, MAX_PARTS } from './catalog-models';

// The parts list (bill of materials) of one item: what it is made of, each part with a quantity. The list is edited whole (add,
// change a quantity, remove) and saved whole, with the version of the item the admin saw; a 409 offers to reload. The API refuses an
// item as a part of itself, a part twice, another site's item and a loop (an item that already needs this one), each said under
// the part's code. The table keeps no order of its own, so the parts are listed by code after a save and there are no up and
// down buttons. What the admin has typed is kept through a failed save, and an edit made while a save is out is not lost.
@Component({
  selector: 'aj-catalog-parts',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [AdminStatus, RouterLink],
  styleUrl: './catalog-parts.css',
  template: `
    @let d = detail();
    @if (drafts().length === 0) {
      <p class="muted">This item has no parts. Add the items it is made of, with how many of each.</p>
    } @else {
      <ul class="parts">
        @for (part of drafts(); track part.itemId; let index = $index) {
          <li>
            <span class="part-name">
              <a class="row-link" [routerLink]="['/catalog', d.site, part.itemId]">{{ part.name }}</a>
              <span class="muted num">{{ part.code }}</span>
            </span>
            <span class="field part-qty">
              <label [for]="'part-qty-' + index">Quantity<span class="sr-only"> of {{ part.code }}</span></label>
              <input
                [id]="'part-qty-' + index"
                class="input num"
                type="text"
                inputmode="decimal"
                autocomplete="off"
                [value]="part.quantity"
                (input)="setQuantity(part.itemId, $any($event.target).value)"
              />
            </span>
            <button type="button" class="btn btn-quiet" [attr.aria-label]="'Remove ' + part.code + ' from the parts'" (click)="remove(part.itemId)">Remove</button>
          </li>
        }
      </ul>
    }

    @if (choices(); as items) {
      <div class="add">
        <h3 class="add-title">Add a part</h3>
        @if (drafts().length >= maxParts) {
          <p class="hint">An item has at most {{ maxParts }} parts.</p>
        } @else {
          <div class="add-fields">
            <div class="field grow">
              <label for="part-pick">Item</label>
              <select id="part-pick" class="select" (change)="picked.set($any($event.target).value)">
                <option value="" [selected]="picked() === ''">Choose an item</option>
                @for (item of available(items); track item.id) {
                  <option [value]="item.id" [selected]="picked() === item.id">{{ item.name }} ({{ item.code }})</option>
                }
              </select>
            </div>
            <div class="field">
              <label for="part-new-qty">Quantity</label>
              <input id="part-new-qty" class="input num" type="text" inputmode="decimal" autocomplete="off" [value]="newQuantity()" (input)="newQuantity.set($any($event.target).value)" />
            </div>
          </div>
          <button type="button" class="btn btn-quiet" [disabled]="picked() === ''" (click)="add(items)">Add part</button>
        }
      </div>
    } @else {
      <p class="notice">The list of items could not be loaded, so a part can't be added now. Reload the page to try again.</p>
    }

    <div class="save">
      <button type="button" class="btn btn-primary" [disabled]="saving() || !changed()" [attr.aria-busy]="saving()" (click)="save()">
        {{ saving() ? 'Saving…' : 'Save parts' }}
      </button>
    </div>
    <aj-admin-status class="status" [state]="status()" reloadLabel="Reload this item" (reload)="reload.emit()" />
  `,
})
export class CatalogParts {
  private readonly api = inject(CatalogApi);

  readonly detail = input.required<CatalogDetail>();
  // Every item of the site, to pick a part from; null when the list could not be loaded.
  readonly choices = input.required<readonly CatalogListItem[] | null>();
  readonly saved = output<CatalogDetail>();
  readonly reload = output<void>();

  protected readonly maxParts = MAX_PARTS;
  protected readonly drafts = signal<readonly PartDraft[]>([]);
  private readonly loadedKey = signal(partsKey([]));
  protected readonly changed = computed(() => partsKey(this.drafts()) !== this.loadedKey());
  protected readonly saving = signal(false);
  protected readonly status = signal<AdminStatusState>({ kind: 'idle' });
  protected readonly picked = signal('');
  protected readonly newQuantity = signal('1');

  constructor() {
    // The item changed under the page (a save of its fields, a turn on or off): the list follows it unless the admin has an
    // edit in it, which stays.
    effect(() => {
      const fresh = partsFromDetail(this.detail());
      untracked(() => {
        if (!this.changed()) {
          this.drafts.set(fresh);
        }
        this.loadedKey.set(partsKey(fresh));
      });
    });
  }

  // The items that can still be added: not this item, and not one already in the list.
  protected available(items: readonly CatalogListItem[]): readonly CatalogListItem[] {
    const taken = new Set(this.drafts().map((part) => part.itemId));
    const self = this.detail().id;
    return items.filter((item) => item.id !== self && !taken.has(item.id));
  }

  protected setQuantity(itemId: string, quantity: string): void {
    this.drafts.update((parts) => parts.map((part) => (part.itemId === itemId ? { ...part, quantity } : part)));
  }

  protected remove(itemId: string): void {
    this.drafts.update((parts) => parts.filter((part) => part.itemId !== itemId));
  }

  protected add(items: readonly CatalogListItem[]): void {
    const item = items.find((candidate) => candidate.id === this.picked());
    if (!item || this.drafts().length >= MAX_PARTS || this.drafts().some((part) => part.itemId === item.id)) {
      return;
    }
    this.drafts.update((parts) => [...parts, { itemId: item.id, code: item.code, name: item.name, quantity: this.newQuantity().trim() === '' ? '1' : this.newQuantity() }]);
    this.picked.set('');
    this.newQuantity.set('1');
  }

  protected async save(): Promise<void> {
    const d = this.detail();
    if (this.saving() || !this.changed()) {
      return;
    }
    const built = partsBody(this.drafts(), d.updatedAt);
    if (built.kind === 'invalid') {
      this.status.set({ kind: 'invalid', errors: [], other: built.errors });
      return;
    }
    // What the list held when it was sent: an edit made while the save is out is not part of it, and is kept.
    const sent = partsKey(this.drafts());
    const codes = this.drafts().map((part) => part.code);
    this.saving.set(true);
    this.status.set({ kind: 'working', text: 'Saving…' });
    const result = await this.api.saveParts(d.site, d.id, built.body, codes);
    this.saving.set(false);
    if (result.kind === 'ok') {
      const stillSent = partsKey(this.drafts()) === sent;
      this.loadedKey.set(partsKey(partsFromDetail(result.value)));
      if (stillSent) {
        this.drafts.set(partsFromDetail(result.value));
      }
      this.saved.emit(result.value);
      this.status.set({ kind: 'done', text: 'Saved: the parts are updated.' });
    } else if (result.kind === 'invalid') {
      this.status.set({ kind: 'invalid', errors: [], other: result.other });
    } else if (result.kind === 'not-found') {
      this.status.set({ kind: 'failed', detail: 'This item could not be found. It may have been deleted. Reload the page.' });
    } else {
      this.status.set(statusOf(result, 'parts'));
    }
  }
}
