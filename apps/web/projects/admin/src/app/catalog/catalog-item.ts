import { ChangeDetectionStrategy, Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { type FormStatusError } from '@aj/shared';
import { map } from 'rxjs';
import { statusOf } from '../consultations/consultation-api';
import { type Site, isSite, siteLabel } from '../consultations/consultation-models';
import { type AdminStatusState, AdminStatus } from '../ui/admin-status';
import { SiteBadge } from '../ui/badges';
import { DetailPanel } from '../ui/detail-panel';
import { CatalogApi } from './catalog-api';
import { type ItemDraft, type ItemField, draftFromDetail, draftKey, emptyDraft, itemBody } from './catalog-draft';
import { CatalogListMemory } from './catalog-filters';
import {
  CATEGORY_MAX,
  CODE_MAX,
  DESCRIPTION_MAX,
  NAME_MAX,
  URL_MAX,
  UNIT_LABEL_MAX,
  type CatalogDetail,
  type CatalogList,
  formatMoney,
  isItemRoute,
  unitTypeLabel,
} from './catalog-models';
import { CatalogParts } from './catalog-parts';

type Load = 'loading' | 'ready' | 'missing' | 'failed';

const FIELD_IDS: Readonly<Record<ItemField, string>> = {
  code: 'item-code',
  name: 'item-name',
  description: 'item-description',
  category: 'item-category',
  unitType: 'item-unit-type',
  unitLabel: 'item-unit-label',
  price: 'item-price',
  thresholdAmount: 'item-threshold',
  materialCost: 'item-material',
  costUnitType: 'item-cost-unit-type',
  laborHours: 'item-hours',
  purchaseUrl: 'item-url',
  sortOrder: 'item-sort',
};

const FIELD_LABELS: Readonly<Record<ItemField, string>> = {
  code: 'Code',
  name: 'Name',
  description: 'Description',
  category: 'Category',
  unitType: 'Unit type',
  unitLabel: 'Unit label',
  price: 'Price',
  thresholdAmount: 'Threshold amount',
  materialCost: 'Material cost',
  costUnitType: 'Cost unit type',
  laborHours: 'Labor hours',
  purchaseUrl: 'Purchase link',
  sortOrder: 'Sort order',
};

const FIELD_ORDER = Object.keys(FIELD_IDS) as readonly ItemField[];

// What a change does, as the API does it. Said on the page because an admin who changes a price should know where it shows up.
export const EFFECTS_COPY =
  'A price change applies at once to the public calculator and to new quotes. A quote that is already saved keeps its prices until an admin saves it again in the quote builder, and invoices never change. No email is sent.';

// One item (/catalog/:site/:id), or a new one (/catalog/:site/new): its fields, whether it is on, its parts and who uses it. The page
// keeps no rules of its own about which item the public quote needs, which came with the site or who may delete: the API says so on
// each item (`protected`, `seeded`, `canDelete`) and the page shows exactly that, with the API's sentence for why. Every change
// sends the version (updatedAt) the admin saw, and a 409 offers to reload, never overwriting silently. What the admin has typed is
// kept through a failed save. The code is chosen when an item is made and never changes. Deleting asks first, in the page.
@Component({
  selector: 'aj-catalog-item',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [AdminStatus, CatalogParts, DetailPanel, RouterLink, SiteBadge],
  styleUrl: './catalog-item.css',
  template: `
    <p class="back"><a [routerLink]="['/catalog']" [queryParams]="memory.params()">Back to the catalog</a></p>

    @switch (load()) {
      @case ('loading') {
        <aj-admin-status [state]="loadStatus()" />
      }
      @case ('missing') {
        <div class="panel">
          <h1 class="page-title">Item not found</h1>
          <p class="muted">There is no catalog item like this on this site. It may have been deleted, or the address mistyped.</p>
        </div>
      }
      @case ('failed') {
        <aj-admin-status [state]="loadStatus()" [retryable]="true" (retry)="reload()" />
      }
      @case ('ready') {
        <div class="page-head">
          <div>
            @if (detail(); as d) {
              <h1 class="page-title">{{ d.name }}</h1>
              <p class="identity">
                <span class="num">{{ d.code }}</span>
                <aj-site-badge [site]="d.site" />
                <span class="badge" [class]="d.isActive ? 'badge-done' : 'badge-closed'">
                  @if (d.isActive) {
                    <span aria-hidden="true">&#10003;</span>
                  }
                  {{ d.isActive ? 'On' : 'Off' }}
                </span>
                @if (d.protected) {
                  <span class="badge badge-active">Needed by the public quote</span>
                }
              </p>
            } @else {
              <h1 class="page-title">New item</h1>
              <p class="identity"><aj-site-badge [site]="site()" /></p>
            }
          </div>
          @if (detail(); as d) {
            <p class="price num" aria-label="Price">{{ money(d.price) }}</p>
          }
        </div>

        <aj-detail-panel [heading]="detail() ? 'Details' : 'Make this item'" titleId="details-title">
          <form novalidate (submit)="save($event)">
            @if (!detail()) {
              <div class="field">
                <label for="item-code">Code</label>
                <input
                  id="item-code"
                  class="input num"
                  type="text"
                  autocomplete="off"
                  spellcheck="false"
                  [attr.maxlength]="codeMax"
                  [value]="draft().code"
                  [attr.aria-invalid]="fieldInvalid('code')"
                  [attr.aria-describedby]="describedBy('code', 'code-hint')"
                  (input)="edit('code', $any($event.target).value)"
                />
                <p id="code-hint" class="hint">Capital letters, digits and hyphens. It names the item for good: it can't be changed later.</p>
                @if (fieldError('code'); as text) {
                  <p id="code-error" class="field-error"><span class="sr-only">Error: </span>{{ text }}</p>
                }
              </div>
            }

            <div class="field">
              <label for="item-name">Name</label>
              <input
                id="item-name"
                class="input"
                type="text"
                autocomplete="off"
                [attr.maxlength]="nameMax"
                [value]="draft().name"
                [attr.aria-invalid]="fieldInvalid('name')"
                [attr.aria-describedby]="describedBy('name')"
                (input)="edit('name', $any($event.target).value)"
              />
              @if (fieldError('name'); as text) {
                <p id="name-error" class="field-error"><span class="sr-only">Error: </span>{{ text }}</p>
              }
            </div>

            <div class="field">
              <label for="item-category">Category</label>
              <input
                id="item-category"
                class="input"
                type="text"
                list="item-categories"
                autocomplete="off"
                [attr.maxlength]="categoryMax"
                [value]="draft().category"
                [attr.aria-invalid]="fieldInvalid('category')"
                [attr.aria-describedby]="describedBy('category')"
                (input)="edit('category', $any($event.target).value)"
              />
              <datalist id="item-categories">
                @for (category of categories(); track category) {
                  <option [value]="category"></option>
                }
              </datalist>
              @if (fieldError('category'); as text) {
                <p id="category-error" class="field-error"><span class="sr-only">Error: </span>{{ text }}</p>
              }
            </div>

            <div class="field">
              <label for="item-description">Description</label>
              <textarea
                id="item-description"
                class="textarea"
                [attr.maxlength]="descriptionMax"
                [value]="draft().description"
                [attr.aria-invalid]="fieldInvalid('description')"
                [attr.aria-describedby]="describedBy('description')"
                (input)="edit('description', $any($event.target).value)"
              ></textarea>
              @if (fieldError('description'); as text) {
                <p id="description-error" class="field-error"><span class="sr-only">Error: </span>{{ text }}</p>
              }
            </div>

            <div class="pair">
              <div class="field">
                <label for="item-unit-type">Unit type</label>
                <select
                  id="item-unit-type"
                  class="select"
                  [disabled]="unitTypeLocked()"
                  [attr.aria-invalid]="fieldInvalid('unitType')"
                  [attr.aria-describedby]="describedBy('unitType', unitTypeLocked() ? 'unit-type-hint' : '')"
                  (change)="edit('unitType', $any($event.target).value)"
                >
                  @for (type of unitTypeChoices(); track type) {
                    <option [value]="type" [selected]="draft().unitType === type">{{ unitTypeName(type) }}</option>
                  }
                </select>
                @if (unitTypeLocked()) {
                  <p id="unit-type-hint" class="hint">{{ lockedReason() }}</p>
                }
                @if (fieldError('unitType'); as text) {
                  <p id="unitType-error" class="field-error"><span class="sr-only">Error: </span>{{ text }}</p>
                }
              </div>
              <div class="field">
                <label for="item-unit-label">Unit label</label>
                <input
                  id="item-unit-label"
                  class="input"
                  type="text"
                  autocomplete="off"
                  [attr.maxlength]="unitLabelMax"
                  [value]="draft().unitLabel"
                  [attr.aria-invalid]="fieldInvalid('unitLabel')"
                  [attr.aria-describedby]="describedBy('unitLabel', 'unit-label-hint')"
                  (input)="edit('unitLabel', $any($event.target).value)"
                />
                <p id="unit-label-hint" class="hint">Optional: what one unit is called, such as "camera".</p>
                @if (fieldError('unitLabel'); as text) {
                  <p id="unitLabel-error" class="field-error"><span class="sr-only">Error: </span>{{ text }}</p>
                }
              </div>
            </div>

            <div class="pair">
              <div class="field">
                <label for="item-price">Price (US dollars)</label>
                <input
                  id="item-price"
                  class="input num"
                  type="text"
                  inputmode="decimal"
                  autocomplete="off"
                  [value]="draft().price"
                  [attr.aria-invalid]="fieldInvalid('price')"
                  [attr.aria-describedby]="describedBy('price')"
                  (input)="edit('price', $any($event.target).value)"
                />
                @if (fieldError('price'); as text) {
                  <p id="price-error" class="field-error"><span class="sr-only">Error: </span>{{ text }}</p>
                }
              </div>
              @if (draft().unitType === 'Threshold') {
                <div class="field">
                  <label for="item-threshold">Threshold amount (US dollars)</label>
                  <input
                    id="item-threshold"
                    class="input num"
                    type="text"
                    inputmode="decimal"
                    autocomplete="off"
                    [value]="draft().thresholdAmount"
                    [attr.aria-invalid]="fieldInvalid('thresholdAmount')"
                    [attr.aria-describedby]="describedBy('thresholdAmount', 'threshold-hint')"
                    (input)="edit('thresholdAmount', $any($event.target).value)"
                  />
                  <p id="threshold-hint" class="hint">A quote owes this deposit only when its total is over this amount.</p>
                  @if (fieldError('thresholdAmount'); as text) {
                    <p id="thresholdAmount-error" class="field-error"><span class="sr-only">Error: </span>{{ text }}</p>
                  }
                </div>
              }
            </div>

            <div class="pair">
              <div class="field">
                <label for="item-material">Material cost (US dollars)</label>
                <input
                  id="item-material"
                  class="input num"
                  type="text"
                  inputmode="decimal"
                  autocomplete="off"
                  [value]="draft().materialCost"
                  [attr.aria-invalid]="fieldInvalid('materialCost')"
                  [attr.aria-describedby]="describedBy('materialCost', 'cost-hint')"
                  (input)="edit('materialCost', $any($event.target).value)"
                />
                <p id="cost-hint" class="hint">Optional: what the material costs you. Customers never see it.</p>
                @if (fieldError('materialCost'); as text) {
                  <p id="materialCost-error" class="field-error"><span class="sr-only">Error: </span>{{ text }}</p>
                }
              </div>
              <div class="field">
                <label for="item-cost-unit-type">Cost unit type</label>
                <select
                  id="item-cost-unit-type"
                  class="select"
                  [attr.aria-invalid]="fieldInvalid('costUnitType')"
                  [attr.aria-describedby]="describedBy('costUnitType')"
                  (change)="edit('costUnitType', $any($event.target).value)"
                >
                  <option value="" [selected]="draft().costUnitType === ''">None</option>
                  @for (type of costUnitTypes(); track type) {
                    <option [value]="type" [selected]="draft().costUnitType === type">{{ unitTypeName(type) }}</option>
                  }
                </select>
                @if (fieldError('costUnitType'); as text) {
                  <p id="costUnitType-error" class="field-error"><span class="sr-only">Error: </span>{{ text }}</p>
                }
              </div>
            </div>

            <div class="pair">
              <div class="field">
                <label for="item-hours">Labor hours</label>
                <input
                  id="item-hours"
                  class="input num"
                  type="text"
                  inputmode="decimal"
                  autocomplete="off"
                  [value]="draft().laborHours"
                  [attr.aria-invalid]="fieldInvalid('laborHours')"
                  [attr.aria-describedby]="describedBy('laborHours')"
                  (input)="edit('laborHours', $any($event.target).value)"
                />
                @if (fieldError('laborHours'); as text) {
                  <p id="laborHours-error" class="field-error"><span class="sr-only">Error: </span>{{ text }}</p>
                }
              </div>
              <div class="field">
                <label for="item-sort">Sort order</label>
                <input
                  id="item-sort"
                  class="input num"
                  type="text"
                  inputmode="numeric"
                  autocomplete="off"
                  [value]="draft().sortOrder"
                  [attr.aria-invalid]="fieldInvalid('sortOrder')"
                  [attr.aria-describedby]="describedBy('sortOrder', 'sort-hint')"
                  (input)="edit('sortOrder', $any($event.target).value)"
                />
                <p id="sort-hint" class="hint">Items sort by category, then by this number, then by code.</p>
                @if (fieldError('sortOrder'); as text) {
                  <p id="sortOrder-error" class="field-error"><span class="sr-only">Error: </span>{{ text }}</p>
                }
              </div>
            </div>

            <div class="field">
              <label for="item-url">Purchase link</label>
              <input
                id="item-url"
                class="input"
                type="url"
                autocomplete="off"
                spellcheck="false"
                [attr.maxlength]="urlMax"
                [value]="draft().purchaseUrl"
                [attr.aria-invalid]="fieldInvalid('purchaseUrl')"
                [attr.aria-describedby]="describedBy('purchaseUrl')"
                (input)="edit('purchaseUrl', $any($event.target).value)"
              />
              @if (fieldError('purchaseUrl'); as text) {
                <p id="purchaseUrl-error" class="field-error"><span class="sr-only">Error: </span>{{ text }}</p>
              }
            </div>

            <p class="hint effects">{{ effects }}</p>

            <button type="submit" class="btn btn-primary" [disabled]="saving() || !changed()" [attr.aria-busy]="saving()">
              {{ detail() ? (saving() ? 'Saving…' : 'Save changes') : saving() ? 'Making…' : 'Make this item' }}
            </button>
          </form>
          <aj-admin-status class="status" [state]="saveStatus()" reloadLabel="Reload this item" (reload)="reload()" />
        </aj-detail-panel>

        @if (detail(); as d) {
          <aj-detail-panel heading="On or off" titleId="active-title">
            <div class="check-line">
              <input
                id="item-active"
                type="checkbox"
                [checked]="d.isActive"
                [disabled]="activeLocked() || togglingActive()"
                [attr.aria-describedby]="'active-hint'"
                (change)="toggleActive($event)"
              />
              <label for="item-active">Active</label>
            </div>
            <p id="active-hint" class="hint">
              @if (activeLocked()) {
                {{ d.protectedReason }}
              } @else {
                An item that is off can't be put on a quote in the builder. Turning it off or on takes effect at once.
              }
            </p>
            <aj-admin-status class="status" [state]="activeStatus()" reloadLabel="Reload this item" (reload)="reload()" />
          </aj-detail-panel>

          <aj-detail-panel heading="Parts" titleId="parts-title">
            <p class="hint">What this item is made of. The parts are listed by code.</p>
            <aj-catalog-parts [detail]="d" [choices]="choices()" (saved)="replace($event)" (reload)="reload()" />
          </aj-detail-panel>

          <aj-detail-panel heading="Used as a part by" titleId="used-title">
            @if (d.usedBy.length === 0) {
              <p class="muted">No other item has this one as a part.</p>
            } @else {
              <ul class="used">
                @for (user of d.usedBy; track user.itemId) {
                  <li>
                    <a class="row-link" [routerLink]="['/catalog', d.site, user.itemId]">{{ user.name }}</a>
                    <span class="muted num">{{ user.code }}</span>
                  </li>
                }
              </ul>
            }
          </aj-detail-panel>

          <aj-detail-panel heading="Delete" titleId="delete-title">
            @if (d.canDelete) {
              @if (!confirming()) {
                <p class="hint">Deleting is for good. Quotes and invoices that used this item keep their lines and prices.</p>
                <button type="button" class="btn btn-quiet" (click)="confirming.set(true)">Delete this item</button>
              } @else {
                <div class="notice confirm-delete" role="group" aria-labelledby="confirm-title">
                  <p id="confirm-title">Delete {{ d.name }} ({{ d.code }})? This can't be undone.</p>
                  <div class="confirm-actions">
                    <button type="button" class="btn btn-primary" [disabled]="deleting()" [attr.aria-busy]="deleting()" (click)="remove()">
                      {{ deleting() ? 'Deleting…' : 'Yes, delete it' }}
                    </button>
                    <button type="button" class="btn btn-quiet" [disabled]="deleting()" (click)="confirming.set(false)">Keep it</button>
                  </div>
                </div>
              }
            } @else {
              <p class="muted">This item can't be deleted: {{ d.deleteBlockedReason }}</p>
            }
            <aj-admin-status class="status" [state]="deleteStatus()" reloadLabel="Reload this item" (reload)="reload()" />
          </aj-detail-panel>
        }
      }
    }
  `,
})
export class CatalogItemPage {
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly api = inject(CatalogApi);
  protected readonly memory = inject(CatalogListMemory);

  protected readonly codeMax = CODE_MAX;
  protected readonly nameMax = NAME_MAX;
  protected readonly categoryMax = CATEGORY_MAX;
  protected readonly unitLabelMax = UNIT_LABEL_MAX;
  protected readonly descriptionMax = DESCRIPTION_MAX;
  protected readonly urlMax = URL_MAX;
  protected readonly effects = EFFECTS_COPY;

  // The address: the site and the id (or the word "new"). Both are untrusted: a value that cannot name an item is "not found"
  // without a call.
  private readonly params = toSignal(this.route.paramMap.pipe(map((params) => ({ site: params.get('site') ?? '', id: params.get('id') }))), {
    initialValue: { site: this.route.snapshot.paramMap.get('site') ?? '', id: this.route.snapshot.paramMap.get('id') },
  });
  protected readonly site = computed<Site>(() => {
    const site = this.params().site;
    return isSite(site) ? site : 'lan';
  });

  protected readonly load = signal<Load>('loading');
  protected readonly loadStatus = signal<AdminStatusState>({ kind: 'working', text: 'Loading the item…' });
  // Null for a new item.
  protected readonly detail = signal<CatalogDetail | null>(null);
  // The site's catalog list: the categories to suggest, the unit types to offer and the items a part can be picked from. Null while
  // it has not been (or could not be) loaded.
  private readonly list = signal<CatalogList | null>(null);
  protected readonly choices = computed(() => this.list()?.items ?? null);
  protected readonly categories = computed(() => this.list()?.categories ?? []);

  // The form: what the fields hold now, and the key of the draft as last loaded (to tell whether anything changed).
  protected readonly draft = signal<ItemDraft>(emptyDraft());
  private readonly loadedKey = signal(draftKey(emptyDraft()));
  protected readonly changed = computed(() => draftKey(this.draft()) !== this.loadedKey());
  protected readonly saving = signal(false);
  protected readonly saveStatus = signal<AdminStatusState>({ kind: 'idle' });
  // The API's messages by field, from its last 400. They go when the admin changes the form.
  private readonly fieldErrors = signal<Readonly<Record<string, readonly string[]>>>({});

  protected readonly togglingActive = signal(false);
  protected readonly activeStatus = signal<AdminStatusState>({ kind: 'idle' });
  protected readonly confirming = signal(false);
  protected readonly deleting = signal(false);
  protected readonly deleteStatus = signal<AdminStatusState>({ kind: 'idle' });

  // An item the public quote needs cannot be turned off (the API says so; it can still be turned on).
  protected readonly activeLocked = computed(() => {
    const d = this.detail();
    return d !== null && d.protected && d.isActive;
  });
  // The unit type of an item the public quote needs, and of the deposit's threshold, is fixed.
  protected readonly unitTypeLocked = computed(() => {
    const d = this.detail();
    return d !== null && (d.protected || d.unitType === 'Threshold');
  });
  protected readonly lockedReason = computed(() => this.detail()?.protectedReason ?? 'This item is a threshold, so its unit type is fixed.');
  protected readonly unitTypeChoices = computed(() => {
    const types = this.detail()?.unitTypes ?? this.list()?.unitTypes ?? [];
    const current = this.draft().unitType;
    return types.includes(current) || current === '' ? types : [...types, current];
  });
  protected readonly costUnitTypes = computed(() => this.detail()?.unitTypes ?? this.list()?.unitTypes ?? []);

  // Each load takes a number; an answer for an older load, or for an item the admin has since left, is ignored.
  private run = 0;

  constructor() {
    effect(() => {
      this.params();
      untracked(() => void this.fetch());
    });
    // Editing the form clears the messages of the last failed save.
    effect(() => {
      this.draft();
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

  protected unitTypeName(type: string): string {
    return unitTypeLabel(type);
  }

  protected fieldError(field: ItemField): string {
    return this.fieldErrors()[field]?.join(' ') ?? '';
  }

  protected fieldInvalid(field: ItemField): 'true' | null {
    return this.fieldErrors()[field] ? 'true' : null;
  }

  protected describedBy(field: ItemField, hint = ''): string | null {
    const ids = [hint, this.fieldErrors()[field] ? `${field}-error` : ''].filter((id) => id !== '');
    return ids.length > 0 ? ids.join(' ') : null;
  }

  protected edit(field: ItemField, value: string): void {
    this.draft.update((draft) => ({ ...draft, [field]: value }));
  }

  protected reload(): void {
    void this.fetch();
  }

  // A detail the parts list answered with: the page's copy of the item follows it (its version has moved).
  protected replace(detail: CatalogDetail): void {
    this.detail.set(detail);
  }

  protected async save(event: Event): Promise<void> {
    event.preventDefault();
    const d = this.detail();
    if (this.saving() || !this.changed()) {
      return;
    }
    const sentDraft = this.draft();
    const built = itemBody(sentDraft, d ? { kind: 'edit', expectedUpdatedAt: d.updatedAt } : { kind: 'new' });
    if (built.kind === 'invalid') {
      this.showInvalid(Object.fromEntries(Object.entries(built.errors).map(([field, message]) => [field, [message]])), []);
      return;
    }
    const run = this.run;
    this.saving.set(true);
    this.fieldErrors.set({});
    this.saveStatus.set({ kind: 'working', text: d ? 'Saving…' : 'Making the item…' });
    const result = d ? await this.api.save(d.site, d.id, built.body) : await this.api.create(this.site(), built.body);
    if (run !== this.run) {
      return;
    }
    this.saving.set(false);
    switch (result.kind) {
      case 'ok':
        if (!d) {
          await this.router.navigate(['/catalog', result.value.site, result.value.id]);
          return;
        }
        this.show(result.value, draftKey(sentDraft));
        this.saveStatus.set({ kind: 'done', text: 'Saved: the item is updated.' });
        return;
      case 'not-found':
        this.detail.set(null);
        this.load.set('missing');
        return;
      case 'invalid':
        this.showInvalid(result.byField, result.other);
        return;
      default:
        this.saveStatus.set(statusOf(result, 'item'));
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
    const result = await this.api.setActive(d.site, d.id, want, d.updatedAt);
    if (run !== this.run) {
      return;
    }
    this.togglingActive.set(false);
    if (result.kind === 'ok') {
      this.show(result.value);
      this.activeStatus.set({ kind: 'done', text: result.value.isActive ? 'Turned on.' : 'Turned off.' });
      return;
    }
    // The box goes back to what the item is: nothing was changed.
    box.checked = d.isActive;
    if (result.kind === 'not-found') {
      this.detail.set(null);
      this.load.set('missing');
    } else {
      this.activeStatus.set(statusOf(result, 'item'));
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
    const result = await this.api.remove(d.site, d.id, d.updatedAt);
    if (run !== this.run) {
      return;
    }
    this.deleting.set(false);
    if (result.kind === 'ok' || result.kind === 'not-found') {
      // An item that is already gone is what the admin wanted.
      await this.router.navigate(['/catalog'], { queryParams: this.memory.params() });
      return;
    }
    this.confirming.set(false);
    this.deleteStatus.set(statusOf(result, 'item'));
  }

  private showInvalid(byField: Readonly<Record<string, readonly string[]>>, other: readonly string[]): void {
    const errors: FormStatusError[] = [];
    for (const field of FIELD_ORDER) {
      for (const message of byField[field] ?? []) {
        errors.push({ fieldId: FIELD_IDS[field], label: FIELD_LABELS[field], message });
      }
    }
    this.fieldErrors.set(byField);
    this.saveStatus.set({ kind: 'invalid', errors, other });
  }

  private async fetch(): Promise<void> {
    const run = ++this.run;
    const { site, id } = this.params();
    this.load.set('loading');
    this.loadStatus.set({ kind: 'working', text: 'Loading the item…' });
    this.saveStatus.set({ kind: 'idle' });
    this.activeStatus.set({ kind: 'idle' });
    this.deleteStatus.set({ kind: 'idle' });
    this.fieldErrors.set({});
    this.saving.set(false);
    this.togglingActive.set(false);
    this.confirming.set(false);
    this.deleting.set(false);
    this.list.set(null);

    if (!isSite(site) || (id !== null && !isItemRoute(site, id))) {
      this.detail.set(null);
      this.load.set('missing');
      return;
    }
    if (id === null) {
      // A new item: nothing to read but the site's list, for its categories and unit types.
      this.detail.set(null);
      this.setDraft(emptyDraft());
      await this.fetchList(run, site);
      if (run === this.run) {
        this.load.set('ready');
      }
      return;
    }

    const [result] = await Promise.all([this.api.get(site, id), this.fetchList(run, site)]);
    if (run !== this.run) {
      return;
    }
    switch (result.kind) {
      case 'ok':
        this.detail.set(result.value);
        this.setDraft(draftFromDetail(result.value));
        this.load.set('ready');
        return;
      case 'not-found':
        this.detail.set(null);
        this.load.set('missing');
        return;
      default:
        this.detail.set(null);
        this.loadStatus.set(statusOf(result, 'item'));
        this.load.set('failed');
    }
  }

  // The site's list. Without it the page still works, minus the suggestions and the picker of parts (which say so).
  private async fetchList(run: number, site: Site): Promise<void> {
    const result = await this.api.list({ site, active: 'all', q: '', category: '' });
    if (run === this.run && result.kind === 'ok') {
      this.list.set(result.value);
    }
  }

  private setDraft(draft: ItemDraft): void {
    this.draft.set(draft);
    this.loadedKey.set(draftKey(draft));
  }

  // Puts an answer on the page and the form back to match it. After a save, `sentKey` is what that save carried: if the admin has
  // edited the form since, it keeps their edit (the next save sends it against the version just answered), and the form is only
  // brought back to the answer when it still equals what was sent. An answer to a call that carried no fields (turning the item on
  // or off) keeps whatever the admin has typed and not yet saved.
  private show(detail: CatalogDetail, sentKey?: string): void {
    const edited = sentKey === undefined ? this.changed() : draftKey(this.draft()) !== sentKey;
    this.detail.set(detail);
    const fresh = draftFromDetail(detail);
    this.loadedKey.set(draftKey(fresh));
    if (!edited) {
      this.draft.set(fresh);
    }
  }
}
