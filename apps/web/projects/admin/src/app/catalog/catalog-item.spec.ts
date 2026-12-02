import { withInterceptors } from '@angular/common/http';
import { HttpTestingController, type TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, type Params, Router, convertToParamMap, provideRouter } from '@angular/router';
import { provideSite } from '@aj/shared';
import { BehaviorSubject } from 'rxjs';
import { adminUnauthorizedInterceptor } from '../session/unauthorized.interceptor';
import { CatalogListMemory } from './catalog-filters';
import { ITEM_ID, OTHER_ID, PROTECTED_REASON, THIRD_ID, VERSION, catalogList, detail, listItem, part, problem } from './catalog-fixtures';
import { CatalogItemPage, EFFECTS_COPY } from './catalog-item';

const turn = () => new Promise((resolve) => setTimeout(resolve, 0));
const ITEM = (site = 'lan', id = ITEM_ID) => `/api/admin/${site}/catalog/${id}`;
const LIST = (site = 'lan') => `/api/admin/${site}/catalog`;
const LATER = '2026-11-20T12:05:00+00:00';

const SITE_ITEMS = [
  listItem(),
  listItem({ id: OTHER_ID, code: 'CAT6-KEYSTONE', name: 'Cat6 keystone', category: 'Equipment', price: 0 }),
  listItem({ id: THIRD_ID, code: 'LV-BRACKET', name: 'Low voltage bracket', category: 'Equipment', price: 0 }),
];

async function setup(params: Params = { site: 'lan', id: ITEM_ID }) {
  const params$ = new BehaviorSubject(convertToParamMap(params));
  TestBed.configureTestingModule({
    providers: [
      provideSite('admin', withInterceptors([adminUnauthorizedInterceptor])),
      provideHttpClientTesting(),
      provideRouter([]),
      { provide: ActivatedRoute, useValue: { snapshot: { paramMap: params$.value }, paramMap: params$ } },
    ],
  });
  const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
  const http = TestBed.inject(HttpTestingController);
  const fixture = TestBed.createComponent(CatalogItemPage);
  document.body.appendChild(fixture.nativeElement);
  await fixture.whenStable();
  const root = fixture.nativeElement as HTMLElement;
  const settle = async () => {
    await turn();
    await fixture.whenStable();
  };
  // The page asks for the item and for the site's list; the answers come in either order.
  const open = async (item: object = detail(), items: object[] = SITE_ITEMS, site = 'lan') => {
    http.expectOne(ITEM(site, (item as { id: string }).id)).flush(item);
    http.expectOne((r) => r.url === LIST(site)).flush(catalogList(items, { site }));
    await settle();
  };
  const openNew = async (items: object[] = SITE_ITEMS, site = 'lan') => {
    http.expectOne((r) => r.url === LIST(site)).flush(catalogList(items, { site }));
    await settle();
  };
  const $ = <T extends HTMLElement>(selector: string) => root.querySelector<T>(selector)!;
  const type = async (selector: string, value: string) => {
    const field = $<HTMLInputElement | HTMLTextAreaElement>(selector);
    field.value = value;
    field.dispatchEvent(new Event('input', { bubbles: true }));
    await settle();
  };
  const choose = async (selector: string, value: string) => {
    const select = $<HTMLSelectElement>(selector);
    select.value = value;
    select.dispatchEvent(new Event('change', { bubbles: true }));
    await settle();
  };
  const click = async (selector: string) => {
    $<HTMLElement>(selector).click();
    await settle();
  };
  const submitForm = async (): Promise<void> => {
    $<HTMLButtonElement>('aj-detail-panel form button[type="submit"]').click();
    await settle();
  };
  const buttonWithText = (text: string) => [...root.querySelectorAll<HTMLButtonElement>('button')].find((b) => b.textContent!.trim() === text)!;
  return { fixture, root, http, navigate, settle, open, openNew, $, type, choose, click, submitForm, buttonWithText };
}

function answered(request: TestRequest, body: object, status = 200) {
  request.flush(body, { status, statusText: status === 200 ? 'OK' : 'Problem' });
}

describe('CatalogItemPage', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  describe('an item', () => {
    it('shows the item, its state in words, its price from the API and what a change does', async () => {
      const { root, open, $ } = await setup();
      expect(root.textContent).toContain('Loading the item…');
      await open(detail({ price: 1234.5 }));

      expect($('h1').textContent).toBe('PoE Camera Install');
      expect($('.identity').textContent).toContain('CAMERA-INSTALL');
      expect($('.identity').textContent).toContain('On');
      expect($('.price').textContent).toBe('$1,234.50');
      expect(($('#item-name') as HTMLInputElement).value).toBe('PoE Camera Install');
      expect(($('#item-price') as HTMLInputElement).value).toBe('1234.5');
      expect(($('#item-unit-type') as HTMLSelectElement).value).toBe('PerUnit');
      expect(root.textContent).toContain(EFFECTS_COPY);
      expect(root.querySelector('#item-code')).toBeNull();
    });

    it('is not found, without a call, for an id that cannot name an item', async () => {
      const { root, settle } = await setup({ site: 'lan', id: 'nope' });
      await settle();

      expect(root.textContent).toContain('Item not found');
    });

    it('is not found for a site that is not lan or car', async () => {
      const { root, settle } = await setup({ site: 'main', id: ITEM_ID });
      await settle();

      expect(root.textContent).toContain('Item not found');
    });

    it('is not found when the API says so', async () => {
      const { root, http, settle } = await setup();
      http.expectOne(ITEM('lan')).flush(problem(404), { status: 404, statusText: 'Not Found' });
      http.expectOne((r) => r.url === LIST()).flush(catalogList());
      await settle();

      expect(root.textContent).toContain('Item not found');
    });

    it('says the server cannot be reached for a load that fails, and tries again', async () => {
      const { root, http, settle } = await setup();
      http.expectOne(ITEM('lan')).flush(problem(503), { status: 503, statusText: 'Unavailable' });
      http.expectOne((r) => r.url === LIST()).flush(problem(503), { status: 503, statusText: 'Unavailable' });
      await settle();
      expect(root.textContent).toContain("can't reach its server");

      root.querySelector<HTMLButtonElement>('aj-admin-status button')!.click();
      await settle();
      http.expectOne(ITEM('lan')).flush(detail());
      http.expectOne((r) => r.url === LIST()).flush(catalogList());
      await settle();

      expect(root.querySelector('h1')!.textContent).toBe('PoE Camera Install');
    });

    it('goes back to the list the admin came from', async () => {
      const { root, open } = await setup();
      TestBed.inject(CatalogListMemory).params.set({ site: 'car', active: 'off' });
      await open();

      expect(root.querySelector('.back a')!.getAttribute('href')).toBe('/catalog?site=car&active=off');
    });
  });

  describe('editing', () => {
    it('keeps Save off until a field changes, then sends every field with the version it saw', async () => {
      const { root, http, open, type, submitForm, settle, $ } = await setup();
      await open();
      const save = () => root.querySelector<HTMLButtonElement>('aj-detail-panel form button[type="submit"]')!;
      expect(save().disabled).toBe(true);

      await type('#item-price', '55.5');
      expect(save().disabled).toBe(false);
      await submitForm();
      const request = http.expectOne({ method: 'PUT', url: ITEM() });
      expect(request.request.body).toEqual({
        name: 'PoE Camera Install',
        description: 'Mounts and aims a camera.',
        category: 'Services',
        unitType: 'PerUnit',
        unitLabel: 'camera',
        price: 55.5,
        thresholdAmount: null,
        materialCost: null,
        costUnitType: null,
        laborHours: 0.5,
        purchaseUrl: null,
        sortOrder: 0,
        expectedUpdatedAt: VERSION,
      });
      answered(request, detail({ price: 55.5, updatedAt: LATER }));
      await settle();

      expect($('.price').textContent).toBe('$55.50');
      expect(root.textContent).toContain('Saved: the item is updated.');
      expect(save().disabled).toBe(true);
    });

    it('sends the next save against the version just answered', async () => {
      const { http, open, type, submitForm, settle } = await setup();
      await open();

      await type('#item-price', '51');
      await submitForm();
      answered(http.expectOne({ method: 'PUT', url: ITEM() }), detail({ price: 51, updatedAt: LATER }));
      await settle();
      await type('#item-price', '52');
      await submitForm();

      expect(http.expectOne({ method: 'PUT', url: ITEM() }).request.body.expectedUpdatedAt).toBe(LATER);
    });

    it('puts the API sentence under its field for a 400, in the summary too, and keeps what was typed', async () => {
      const { root, http, open, type, submitForm, settle, $ } = await setup();
      await open();

      await type('#item-price', '1.005');
      await type('#item-url', 'javascript:alert(1)');
      await submitForm();
      answered(
        http.expectOne({ method: 'PUT', url: ITEM() }),
        problem(400, {
          errors: {
            price: ['The price must be from 0 to 1000000.00, with at most 2 decimals.'],
            purchaseUrl: ['The purchase link must be a web address starting with http:// or https://.'],
          },
        }),
        400,
      );
      await settle();

      expect($('#price-error').textContent).toContain('at most 2 decimals');
      expect($('#purchaseUrl-error').textContent).toContain('http://');
      expect($('#item-price').getAttribute('aria-invalid')).toBe('true');
      expect($('aj-admin-status .notice').textContent).toContain('2 problems to fix');
      expect(($('#item-price') as HTMLInputElement).value).toBe('1.005');
      expect(($('#item-url') as HTMLInputElement).value).toBe('javascript:alert(1)');

      await type('#item-price', '1');
      expect(root.querySelector('#price-error')).toBeNull();
    });

    it('says a price that is not a number without a call', async () => {
      const { root, open, type, submitForm, $ } = await setup();
      await open();

      await type('#item-price', 'about fifty');
      await submitForm();

      expect($('#price-error').textContent).toContain('Enter a number');
      expect(root.querySelector('aj-admin-status .notice')!.textContent).toContain('1 problem to fix');
    });

    it('offers to reload on a 409 and reloads the item, dropping what was typed', async () => {
      const { root, http, open, type, submitForm, settle, $ } = await setup();
      await open();

      await type('#item-price', '70');
      await submitForm();
      answered(http.expectOne({ method: 'PUT', url: ITEM() }), problem(409, { detail: 'This item changed since you opened it; reload it.' }), 409);
      await settle();
      expect(root.textContent).toContain('This item changed since you opened it; reload it.');
      expect(($('#item-price') as HTMLInputElement).value).toBe('70');

      [...root.querySelectorAll<HTMLButtonElement>('aj-admin-status button')].find((b) => b.textContent!.includes('Reload'))!.click();
      await settle();
      http.expectOne(ITEM('lan')).flush(detail({ price: 60, updatedAt: LATER }));
      http.expectOne((r) => r.url === LIST()).flush(catalogList(SITE_ITEMS));
      await settle();

      expect(($('#item-price') as HTMLInputElement).value).toBe('60');
    });

    it('keeps an edit typed while a save is out', async () => {
      const { http, open, type, submitForm, settle, $ } = await setup();
      await open();

      await type('#item-price', '55');
      await submitForm();
      const request = http.expectOne({ method: 'PUT', url: ITEM() });
      await type('#item-name', 'Renamed while saving');
      answered(request, detail({ price: 55, updatedAt: LATER }));
      await settle();

      expect(($('#item-name') as HTMLInputElement).value).toBe('Renamed while saving');
      expect(($('#item-price') as HTMLInputElement).value).toBe('55');
    });

    it('shows the category suggestions from the site and the purchase link as a url field', async () => {
      const { open, $ } = await setup();
      await open();

      expect([...document.querySelectorAll('#item-categories option')].map((o) => o.getAttribute('value'))).toEqual(['Cable Runs', 'Services']);
      expect($('#item-url').getAttribute('type')).toBe('url');
    });

    it('asks for a threshold amount only for a threshold item', async () => {
      const { root, open, $ } = await setup();
      await open(detail({ unitType: 'Threshold', thresholdAmount: 100, protected: true, protectedReason: PROTECTED_REASON, code: 'DEPOSIT-DROPS' }));

      expect(($('#item-threshold') as HTMLInputElement).value).toBe('100');
      expect(($('#item-unit-type') as HTMLSelectElement).disabled).toBe(true);
      expect(root.querySelector('#item-unit-type option[value="Threshold"]')).not.toBeNull();
    });
  });

  describe('an item the public quote needs', () => {
    const needed = () => detail({ code: 'CAT6-RUN', name: 'Cat6 run', unitType: 'PerRun', protected: true, protectedReason: PROTECTED_REASON, canDelete: false, deleteBlockedReason: 'The public quote needs this item, so it can\'t be deleted. Change its price instead.' });

    it('says so, locks the unit type and the Active box with the reason, and still lets the price change', async () => {
      const { root, open, $ } = await setup();
      await open(needed());

      expect($('.identity').textContent).toContain('Needed by the public quote');
      expect(($('#item-unit-type') as HTMLSelectElement).disabled).toBe(true);
      expect($('#unit-type-hint').textContent).toContain(PROTECTED_REASON);
      const active = $('#item-active') as HTMLInputElement;
      expect(active.disabled).toBe(true);
      expect(active.checked).toBe(true);
      expect($('#active-hint').textContent).toContain(PROTECTED_REASON);
      expect(($('#item-price') as HTMLInputElement).disabled).toBe(false);
      expect(root.textContent).toContain("can't be deleted: The public quote needs this item");
      expect(root.querySelector('.confirm-delete')).toBeNull();
    });

    it('lets a needed item that is off be turned on', async () => {
      const { open, $ } = await setup();
      await open({ ...needed(), isActive: false });

      expect(($('#item-active') as HTMLInputElement).disabled).toBe(false);
    });
  });

  describe('on and off', () => {
    it('has the Active checkbox and its label on one line', async () => {
      const { open, $ } = await setup();
      await open();

      const line = $('.check-line');
      expect(line.querySelector('input#item-active')).not.toBeNull();
      expect(line.querySelector('label[for="item-active"]')!.textContent).toBe('Active');
    });

    it('turns an item off with the version it saw and shows its new state', async () => {
      const { root, http, open, settle, $ } = await setup();
      await open();

      const box = $('#item-active') as HTMLInputElement;
      box.checked = false;
      box.dispatchEvent(new Event('change', { bubbles: true }));
      await settle();
      const request = http.expectOne({ method: 'PATCH', url: `${ITEM()}/active` });
      expect(request.request.body).toEqual({ isActive: false, expectedUpdatedAt: VERSION });
      answered(request, detail({ isActive: false, updatedAt: LATER }));
      await settle();

      expect(root.textContent).toContain('Turned off.');
      expect($('.identity').textContent).toContain('Off');
      expect((root.querySelector('#item-active') as HTMLInputElement).checked).toBe(false);
    });

    it('puts the box back and says why when the API refuses', async () => {
      const { root, http, open, settle, $ } = await setup();
      await open();

      const box = $('#item-active') as HTMLInputElement;
      box.checked = false;
      box.dispatchEvent(new Event('change', { bubbles: true }));
      await settle();
      answered(http.expectOne({ method: 'PATCH', url: `${ITEM()}/active` }), problem(409, { detail: 'This item changed since you opened it; reload it.' }), 409);
      await settle();

      expect(box.checked).toBe(true);
      expect(root.textContent).toContain('This item changed since you opened it; reload it.');
    });

    it('keeps the fields the admin has typed and not saved when the item is turned off', async () => {
      const { http, open, type, settle, $ } = await setup();
      await open();

      await type('#item-price', '77');
      const box = $('#item-active') as HTMLInputElement;
      box.checked = false;
      box.dispatchEvent(new Event('change', { bubbles: true }));
      await settle();
      answered(http.expectOne({ method: 'PATCH', url: `${ITEM()}/active` }), detail({ isActive: false, updatedAt: LATER }));
      await settle();

      expect(($('#item-price') as HTMLInputElement).value).toBe('77');
    });
  });

  describe('parts', () => {
    it('lists the parts with their quantities and has no up or down buttons', async () => {
      const { root, open } = await setup();
      await open(detail({ components: [part(), part({ itemId: THIRD_ID, code: 'LV-BRACKET', name: 'Low voltage bracket', quantity: 0.5 })] }));

      const inputs = [...root.querySelectorAll<HTMLInputElement>('aj-catalog-parts .parts input')];
      expect(inputs.map((i) => i.value)).toEqual(['2', '0.5']);
      expect([...root.querySelectorAll('aj-catalog-parts button')].map((b) => b.textContent!.trim())).not.toContain('Up');
      expect(root.querySelector('aj-catalog-parts')!.textContent).not.toMatch(/move (up|down)/i);
    });

    it('adds a part from the site, never the item itself or one already listed, and saves the whole list', async () => {
      const { root, http, open, choose, type, click, settle, $, buttonWithText } = await setup();
      await open(detail({ components: [part()] }));

      const options = [...root.querySelectorAll('#part-pick option')].map((o) => o.textContent);
      expect(options).toEqual(['Choose an item', 'Low voltage bracket (LV-BRACKET)']);

      await choose('#part-pick', THIRD_ID);
      await type('#part-new-qty', '3');
      await click('aj-catalog-parts .add button');
      expect(root.querySelectorAll('aj-catalog-parts .parts li')).toHaveLength(2);
      expect($('#part-pick').textContent).not.toContain('LV-BRACKET');

      buttonWithText('Save parts').click();
      await settle();
      const request = http.expectOne({ method: 'PUT', url: `${ITEM()}/components` });
      expect(request.request.body).toEqual({
        components: [
          { componentId: OTHER_ID, quantity: 2 },
          { componentId: THIRD_ID, quantity: 3 },
        ],
        expectedUpdatedAt: VERSION,
      });
      answered(request, detail({ components: [part(), part({ itemId: THIRD_ID, code: 'LV-BRACKET', name: 'Low voltage bracket', quantity: 3 })], updatedAt: LATER }));
      await settle();

      expect(root.textContent).toContain('Saved: the parts are updated.');
      expect(buttonWithText('Save parts').disabled).toBe(true);
    });

    it('removes a part and saves the shorter list', async () => {
      const { root, http, open, click, settle, buttonWithText } = await setup();
      await open(detail({ components: [part()] }));

      await click('aj-catalog-parts .parts .btn');
      expect(root.querySelector('aj-catalog-parts')!.textContent).toContain('This item has no parts');
      buttonWithText('Save parts').click();
      await settle();
      const request = http.expectOne({ method: 'PUT', url: `${ITEM()}/components` });
      expect(request.request.body.components).toEqual([]);
      answered(request, detail({ updatedAt: LATER }));
      await settle();
    });

    it('says a loop under the part code and keeps the list', async () => {
      const { root, http, open, type, settle, buttonWithText } = await setup();
      await open(detail({ components: [part()] }));

      await type('#part-qty-0', '4');
      buttonWithText('Save parts').click();
      await settle();
      answered(
        http.expectOne({ method: 'PUT', url: `${ITEM()}/components` }),
        problem(400, { errors: { 'components[0].componentId': ["That item already needs this one, directly or through other items, so it can't be one of its parts."] } }),
        400,
      );
      await settle();

      expect(root.querySelector('aj-catalog-parts aj-admin-status')!.textContent).toContain("CAT6-KEYSTONE: That item already needs this one");
      expect((root.querySelector('#part-qty-0') as HTMLInputElement).value).toBe('4');
    });

    it('says a quantity that is not a number without a call', async () => {
      const { root, open, type, settle, buttonWithText } = await setup();
      await open(detail({ components: [part()] }));

      await type('#part-qty-0', 'lots');
      buttonWithText('Save parts').click();
      await settle();

      expect(root.querySelector('aj-catalog-parts aj-admin-status')!.textContent).toContain('CAT6-KEYSTONE: Enter a number');
    });

    it('says the picker is not available when the list of items could not be loaded', async () => {
      const { root, http, settle } = await setup();
      http.expectOne(ITEM()).flush(detail());
      http.expectOne((r) => r.url === LIST()).flush(problem(503), { status: 503, statusText: 'Unavailable' });
      await settle();

      expect(root.querySelector('aj-catalog-parts')!.textContent).toContain('could not be loaded, so a part can');
    });

    it('lists the items that use this one', async () => {
      const { root, open } = await setup();
      await open(detail({ usedBy: [part({ itemId: THIRD_ID, code: 'KIT-1', name: 'A kit' })] }));

      const used = root.querySelector('.used')!;
      expect(used.textContent).toContain('A kit');
      expect(used.querySelector('a')!.getAttribute('href')).toBe(`/catalog/lan/${THIRD_ID}`);
    });
  });

  describe('deleting', () => {
    const deletable = () => detail({ seeded: false, canDelete: true, deleteBlockedReason: null, code: 'MY-ITEM', name: 'My item' });

    it('asks first, in the page, and deletes with the version only after the confirmation', async () => {
      const { root, http, navigate, open, settle, buttonWithText } = await setup();
      TestBed.inject(CatalogListMemory).params.set({ active: 'on' });
      await open(deletable());

      buttonWithText('Delete this item').click();
      await settle();
      expect(root.querySelector('.confirm-delete')!.textContent).toContain("Delete My item (MY-ITEM)? This can't be undone.");
      http.expectNone({ method: 'DELETE', url: ITEM() });

      buttonWithText('Yes, delete it').click();
      await settle();
      const request = http.expectOne({ method: 'DELETE', url: ITEM() });
      expect(request.request.body).toEqual({ expectedUpdatedAt: VERSION });
      request.flush(null, { status: 204, statusText: 'No Content' });
      await settle();

      expect(navigate).toHaveBeenCalledWith(['/catalog'], { queryParams: { active: 'on' } });
    });

    it('goes back to the page when the admin keeps the item', async () => {
      const { root, open, settle, buttonWithText } = await setup();
      await open(deletable());

      buttonWithText('Delete this item').click();
      await settle();
      buttonWithText('Keep it').click();
      await settle();

      expect(root.querySelector('.confirm-delete')).toBeNull();
      expect(buttonWithText('Delete this item')).toBeDefined();
    });

    it('says the API refusal, closes the question and keeps the item', async () => {
      const { root, http, navigate, open, settle, buttonWithText } = await setup();
      await open(deletable());

      buttonWithText('Delete this item').click();
      await settle();
      buttonWithText('Yes, delete it').click();
      await settle();
      answered(http.expectOne({ method: 'DELETE', url: ITEM() }), problem(409, { detail: 'KIT-1 has this item as a part. Remove it from the parts list first.' }), 409);
      await settle();

      expect(root.textContent).toContain('KIT-1 has this item as a part.');
      expect(root.querySelector('.confirm-delete')).toBeNull();
      expect(navigate).not.toHaveBeenCalled();
    });

    it('has no Delete button for an item that cannot be deleted and says why', async () => {
      const { root, open } = await setup();
      await open(detail({ canDelete: false, deleteBlockedReason: 'Only a superadmin can delete catalog items.' }));

      expect([...root.querySelectorAll('button')].some((b) => b.textContent!.includes('Delete this item'))).toBe(false);
      expect(root.textContent).toContain("can't be deleted: Only a superadmin can delete catalog items.");
    });
  });

  describe('a new item', () => {
    it('has a code field and asks only for the site list', async () => {
      const { root, openNew, $ } = await setup({ site: 'car' });
      await openNew([], 'car');

      expect($('h1').textContent).toBe('New item');
      expect(($('#item-code') as HTMLInputElement).value).toBe('');
      expect($('#code-hint').textContent).toContain("can't be changed later");
      expect(root.querySelector('aj-catalog-parts')).toBeNull();
      expect(($('#item-unit-type') as HTMLSelectElement).value).toBe('PerUnit');
      expect(([...root.querySelectorAll('#item-unit-type option')] as HTMLOptionElement[]).map((o) => o.value)).toEqual(['PerFoot', 'PerRun', 'PerUnit', 'FlatFee']);
    });

    it('makes the item with its code and no version, then goes to its page', async () => {
      const { http, navigate, openNew, type, submitForm, settle } = await setup({ site: 'lan' });
      await openNew();

      await type('#item-code', 'NEW-1');
      await type('#item-name', 'New thing');
      await type('#item-category', 'Services');
      await type('#item-price', '12.5');
      await submitForm();
      const request = http.expectOne({ method: 'POST', url: LIST() });
      expect(request.request.body).toMatchObject({ code: 'NEW-1', name: 'New thing', category: 'Services', price: 12.5, unitType: 'PerUnit', sortOrder: 0, thresholdAmount: null });
      expect(request.request.body).not.toHaveProperty('expectedUpdatedAt');
      answered(request, detail({ code: 'NEW-1', id: THIRD_ID }), 201);
      await settle();

      expect(navigate).toHaveBeenCalledWith(['/catalog', 'lan', THIRD_ID]);
    });

    it('puts a taken code under the code field and keeps the form', async () => {
      const { http, openNew, type, submitForm, settle, $ } = await setup({ site: 'lan' });
      await openNew();

      await type('#item-code', 'CAMERA-INSTALL');
      await type('#item-name', 'Dup');
      await type('#item-category', 'Services');
      await type('#item-price', '1');
      await submitForm();
      answered(http.expectOne({ method: 'POST', url: LIST() }), problem(400, { errors: { code: ['That code is already used by another item.'] } }), 400);
      await settle();

      expect($('#code-error').textContent).toContain('already used');
      expect(($('#item-name') as HTMLInputElement).value).toBe('Dup');
    });
  });
});
