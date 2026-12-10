import { withInterceptors } from '@angular/common/http';
import { HttpTestingController, type TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, type Params, Router, convertToParamMap, provideRouter } from '@angular/router';
import { provideSite } from '@aj/shared';
import { BehaviorSubject } from 'rxjs';
import { adminUnauthorizedInterceptor } from '../session/unauthorized.interceptor';
import { type PriceCarry, VehiclePriceCarry } from './vehicle-price-carry';
import { draftFromDetail } from './vehicle-price-draft';
import { VehiclePriceListMemory } from './vehicle-price-filters';
import {
  LATER,
  OTHER_PART_ID,
  PART_ID,
  PRICE_ID,
  VERSION,
  builderAnswer,
  builderItem,
  partView,
  priceDetail,
  problem,
} from './vehicle-price-fixtures';
import { EFFECTS_COPY, VehiclePricePage } from './vehicle-price-page';

const turn = () => new Promise((resolve) => setTimeout(resolve, 0));
const ENTRY = (id = PRICE_ID) => `/api/admin/car/vehicle-prices/${id}`;
const LIST = '/api/admin/car/vehicle-prices';
const BUILDER = '/api/admin/car/quotes/builder';
const CHANGED = 'This price changed since you opened it; reload it.';

async function setup(params: Params = { id: PRICE_ID }, carried?: PriceCarry) {
  const params$ = new BehaviorSubject(convertToParamMap(params));
  TestBed.configureTestingModule({
    providers: [
      provideSite('admin', withInterceptors([adminUnauthorizedInterceptor])),
      provideHttpClientTesting(),
      provideRouter([]),
      { provide: ActivatedRoute, useValue: { snapshot: { paramMap: params$.value }, paramMap: params$ } },
    ],
  });
  if (carried) {
    TestBed.inject(VehiclePriceCarry).put(PRICE_ID, carried);
  }
  const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
  const http = TestBed.inject(HttpTestingController);
  const fixture = TestBed.createComponent(VehiclePricePage);
  document.body.appendChild(fixture.nativeElement);
  await fixture.whenStable();
  const root = fixture.nativeElement as HTMLElement;
  const settle = async () => {
    await turn();
    await fixture.whenStable();
  };
  // The page asks for the entry and for the builder's items; the answers come in either order.
  const open = async (entry: object = priceDetail(), builder: object = builderAnswer()) => {
    http.expectOne(ENTRY((entry as { id: string }).id)).flush(entry);
    http.expectOne(BUILDER).flush(builder);
    await settle();
  };
  const openNew = async (builder: object = builderAnswer()) => {
    http.expectOne(BUILDER).flush(builder);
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
  const submitForm = async () => {
    $<HTMLButtonElement>('form button[type="submit"]').click();
    await settle();
  };
  const buttonWithText = (text: string) => [...root.querySelectorAll<HTMLButtonElement>('button')].find((b) => b.textContent!.trim() === text)!;
  return { fixture, root, http, navigate, settle, open, openNew, $, type, choose, click, submitForm, buttonWithText };
}

function answered(request: TestRequest, body: object, status = 200) {
  request.flush(body, { status, statusText: status === 200 ? 'OK' : 'Problem' });
}

describe('VehiclePricePage', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  describe('an entry', () => {
    it('shows the entry: its vehicle, years, service and state in words, its fields and what an entry does', async () => {
      const { root, open, $ } = await setup();
      expect(root.textContent).toContain('Loading the vehicle price…');
      await open();

      expect($('h1').textContent).toBe('Honda Civic');
      expect($('.identity').textContent).toContain('2018–2022');
      expect($('.identity').textContent).toContain('Car audio');
      expect($('.identity').textContent).toContain('On');
      expect($<HTMLInputElement>('#price-make').value).toBe('Honda');
      expect($<HTMLInputElement>('#price-model').value).toBe('Civic');
      expect($<HTMLInputElement>('#price-year-from').value).toBe('2018');
      expect($<HTMLInputElement>('#price-year-to').value).toBe('2022');
      expect($<HTMLSelectElement>('#price-service').value).toBe('car-audio');
      expect($<HTMLInputElement>('#price-hours').value).toBe('2.5');
      expect(root.textContent).toContain(EFFECTS_COPY);
    });

    it('offers the services of the contract and the years as numbers with the contract minimum as a hint', async () => {
      const { open, $, root } = await setup();
      await open();

      expect([...root.querySelectorAll('#price-service option')].map((o) => o.textContent!.trim())).toEqual([
        'Car audio',
        'Remote start',
        'Security and dash cams',
        'Lighting and accessories',
      ]);
      expect($('#price-year-from').getAttribute('type')).toBe('number');
      expect($('#price-year-from').getAttribute('min')).toBe('1950');
    });

    it('keeps a service the contract no longer lists, as stored', async () => {
      const { open, $, root } = await setup();
      await open(priceDetail({ service: 'retired', serviceLabel: 'Retired service' }));

      expect($<HTMLSelectElement>('#price-service').value).toBe('retired');
      expect(root.textContent).toContain('retired');
    });

    it('is not found, without a call, for an id that cannot name an entry', async () => {
      const { root, settle } = await setup({ id: 'nope' });
      await settle();

      expect(root.textContent).toContain('Vehicle price not found');
    });

    it('is not found, without a call, for the nil id', async () => {
      const { root, settle } = await setup({ id: '00000000-0000-0000-0000-000000000000' });
      await settle();

      expect(root.textContent).toContain('Vehicle price not found');
    });

    it('is not found when the API says so', async () => {
      const { root, http, settle } = await setup();
      http.expectOne(ENTRY()).flush(problem(404), { status: 404, statusText: 'Not Found' });
      http.expectOne(BUILDER).flush(builderAnswer());
      await settle();

      expect(root.textContent).toContain('Vehicle price not found');
    });

    it('says the server cannot be reached for a load that fails, and tries again', async () => {
      const { root, http, settle } = await setup();
      http.expectOne(ENTRY()).flush(problem(503), { status: 503, statusText: 'Unavailable' });
      http.expectOne(BUILDER).flush(problem(503), { status: 503, statusText: 'Unavailable' });
      await settle();
      expect(root.textContent).toContain("can't reach its server");

      root.querySelector<HTMLButtonElement>('aj-admin-status button')!.click();
      await settle();
      http.expectOne(ENTRY()).flush(priceDetail());
      http.expectOne(BUILDER).flush(builderAnswer());
      await settle();

      expect(root.querySelector('h1')!.textContent).toBe('Honda Civic');
    });

    it('says it could not read an answer of another shape', async () => {
      const { root, http, settle } = await setup();
      http.expectOne(ENTRY()).flush(priceDetail({ priceable: 'yes' }));
      http.expectOne(BUILDER).flush(builderAnswer());
      await settle();

      expect(root.textContent).toContain('could not read');
      expect(root.querySelector('form')).toBeNull();
    });

    it('has a link back to the list the admin came from', async () => {
      const { open, root } = await setup();
      TestBed.inject(VehiclePriceListMemory).params.set({ service: 'security' });
      await open();

      const back = root.querySelector('.back a')!;
      expect(back.getAttribute('href')).toBe('/vehicle-prices?service=security');
    });
  });

  describe('the pricing panel', () => {
    it('says the entry gives an instant price, in words, with the rate and the parts prices formatted', async () => {
      const { root, open, $ } = await setup();
      await open(priceDetail({ laborRate: 1234.5, parts: [partView({ unitPrice: 120, quantity: 2 })] }));

      const panel = $('.pricing');
      expect(panel.textContent).toContain('Gives an instant price');
      expect(panel.querySelector('[aria-hidden="true"]')!.textContent).toContain('✓');
      expect(panel.textContent).toContain('$1,234.50');
      expect(root.querySelector('.parts')!.textContent).toContain('$120.00');
      // The page adds and multiplies nothing: no total of a part's price and quantity, and no total of the entry.
      expect(root.textContent).not.toContain('$240.00');
    });

    it('says the entry does not price, with the API reason and no check mark', async () => {
      const { open, $ } = await setup();
      await open(priceDetail({ priceable: false, reason: 'A part is turned off: CAR-SPEAKER.' }));

      const panel = $('.pricing');
      expect(panel.textContent).toContain('Does not price: A part is turned off: CAR-SPEAKER.');
      expect(panel.textContent).not.toContain('Gives an instant price');
      expect(panel.querySelector('[aria-hidden="true"]')).toBeNull();
    });

    it('says the car labor rate is not set, and links to the settings of the car site', async () => {
      const { open, $ } = await setup();
      await open(priceDetail({ laborRate: null, priceable: false, reason: 'The car labor rate is not set.' }));

      const panel = $('.pricing');
      expect(panel.textContent).toContain('The car labor rate is not set');
      expect(panel.querySelector('a')!.getAttribute('href')).toBe('/settings?site=car');
    });
  });

  describe('the parts', () => {
    it('lists each part with its code, its price now and its quantity', async () => {
      const { root, open } = await setup();
      await open(priceDetail({ parts: [partView(), partView({ catalogItemId: OTHER_PART_ID, code: 'CAR-AMP', name: 'Amplifier', unitPrice: 300, quantity: 1 })] }));

      const rows = [...root.querySelectorAll('.parts li')];
      expect(rows).toHaveLength(2);
      expect(rows[0]!.textContent).toContain('Door speaker pair');
      expect(rows[0]!.textContent).toContain('CAR-SPEAKER');
      expect(rows[0]!.textContent).toContain('$120.00');
      expect((rows[0]!.querySelector('input') as HTMLInputElement).value).toBe('2');
      expect((rows[1]!.querySelector('input') as HTMLInputElement).value).toBe('1');
    });

    it('has no up or down buttons: the table keeps no order', async () => {
      const { root, open } = await setup();
      await open();

      expect(root.textContent).not.toMatch(/\b(Move up|Move down)\b/);
    });

    it('says a stored part that is no longer a part, with its code and name, and lets it only be removed', async () => {
      const { root, open, click } = await setup();
      await open(priceDetail({ parts: [partView({ isActive: false, isLineable: false })], priceable: false, reason: 'A part is turned off.' }), builderAnswer([builderItem({ id: OTHER_PART_ID, code: 'CAR-AMP', name: 'Amplifier' })]));

      const row = root.querySelector('.parts li')!;
      expect(row.textContent).toContain('CAR-SPEAKER');
      expect(row.textContent).toContain('Door speaker pair');
      expect(row.querySelector('.unavailable')!.textContent).toContain("can't be a part now");
      expect(row.querySelector<HTMLInputElement>('input')!.disabled).toBe(true);
      await click('.parts li button');

      expect(root.querySelectorAll('.parts li')).toHaveLength(0);
    });

    it('says a stored part that the builder does not list is not available, even when the API still calls it lineable', async () => {
      const { root, open } = await setup();
      await open(priceDetail(), builderAnswer([builderItem({ id: OTHER_PART_ID, code: 'CAR-AMP', name: 'Amplifier' })]));

      expect(root.querySelector('.parts li .unavailable')).not.toBeNull();
    });

    it('still shows the stored parts and lets the entry be saved when the builder cannot be loaded, and says adding a part cannot be done', async () => {
      const { root, http, settle, $ } = await setup();
      http.expectOne(ENTRY()).flush(priceDetail());
      http.expectOne(BUILDER).flush(problem(503), { status: 503, statusText: 'Unavailable' });
      await settle();

      expect(root.querySelectorAll('.parts li')).toHaveLength(1);
      expect(root.querySelector('.parts li .unavailable')).toBeNull();
      expect($('.parts-missing').textContent).toContain('could not be loaded');
      expect(root.querySelector('#part-pick')).toBeNull();
    });

    it('says there are no car catalog items yet, with a link to the car catalog', async () => {
      const { root, open } = await setup();
      await open(priceDetail({ parts: [], laborHours: 1 }), builderAnswer([]));

      expect(root.textContent).toContain('The car catalog has no items that can be a part yet.');
      expect(root.querySelector('.parts-empty a')!.getAttribute('href')).toBe('/catalog?site=car');
    });

    it('adds a part from the builder items, never one already in the list, and sends it with the save', async () => {
      const { root, http, open, choose, type, click, submitForm, settle } = await setup();
      await open();

      expect([...root.querySelectorAll('#part-pick option')].map((o) => o.textContent!.trim())).toEqual(['Choose an item', 'Amplifier (CAR-AMP)']);
      await choose('#part-pick', OTHER_PART_ID);
      await type('#part-new-qty', '3');
      await click('.add button');
      expect(root.querySelectorAll('.parts li')).toHaveLength(2);
      expect([...root.querySelectorAll('#part-pick option')].map((o) => o.textContent!.trim())).toEqual(['Choose an item']);

      await submitForm();
      const request = http.expectOne(ENTRY());
      expect(request.request.body.parts).toEqual([
        { catalogItemId: PART_ID, quantity: 2 },
        { catalogItemId: OTHER_PART_ID, quantity: 3 },
      ]);
      answered(request, priceDetail());
      await settle();
    });

    it('removes a part', async () => {
      const { root, http, open, click, submitForm, settle } = await setup();
      await open();

      await click('.parts li button');
      expect(root.querySelectorAll('.parts li')).toHaveLength(0);
      expect(root.textContent).toContain('This price has no parts');

      await submitForm();
      expect(http.expectOne(ENTRY()).request.body.parts).toEqual([]);
      await settle();
    });

    it('says at most 20 parts when the list is full, and offers no more', async () => {
      const many = Array.from({ length: 20 }, (_, i) => partView({ catalogItemId: `0198a1b2-3333-7000-8000-${String(i).padStart(12, '0')}`, code: `P${i}`, name: `Part ${i}` }));
      const { root, open } = await setup();
      await open(priceDetail({ parts: many }));

      expect(root.textContent).toContain('A price has at most 20 parts.');
      expect(root.querySelector('#part-pick')).toBeNull();
    });
  });

  describe('saving', () => {
    it('sends every field and the whole parts list with the version, then shows what the API answered', async () => {
      const { root, http, open, type, choose, submitForm, settle, $ } = await setup();
      await open();
      expect($<HTMLButtonElement>('form button[type="submit"]').disabled).toBe(true);

      await type('#price-model', ' Civic Si ');
      await type('#price-year-to', '2023');
      await type('#price-hours', '3');
      await choose('#price-service', 'security');
      await submitForm();

      const request = http.expectOne(ENTRY());
      expect(request.request.method).toBe('PUT');
      expect(request.request.body).toEqual({
        make: 'Honda',
        model: 'Civic Si',
        yearFrom: 2018,
        yearTo: 2023,
        service: 'security',
        laborHours: 3,
        installMinutesAdjust: 0,
        parts: [{ catalogItemId: PART_ID, quantity: 2 }],
        expectedUpdatedAt: VERSION,
      });
      expect(root.textContent).toContain('Saving…');
      answered(request, priceDetail({ model: 'Civic Si', yearTo: 2023, laborHours: 3, service: 'security', serviceLabel: 'Security and dash cams', updatedAt: LATER }));
      await settle();

      expect(root.textContent).toContain('Saved: the price is updated.');
      expect($('h1').textContent).toBe('Honda Civic Si');
      expect($<HTMLInputElement>('#price-model').value).toBe('Civic Si');
      expect($<HTMLButtonElement>('form button[type="submit"]').disabled).toBe(true);
    });

    it('uses the version of the last answer for the next save', async () => {
      const { http, open, type, submitForm, settle } = await setup();
      await open();

      await type('#price-hours', '3');
      await submitForm();
      answered(http.expectOne(ENTRY()), priceDetail({ laborHours: 3, updatedAt: LATER }));
      await settle();
      await type('#price-hours', '4');
      await submitForm();

      expect(http.expectOne(ENTRY()).request.body.expectedUpdatedAt).toBe(LATER);
      await settle();
    });

    it('says Saved for a save that changed nothing (the same version back)', async () => {
      const { root, http, open, type, submitForm, settle } = await setup();
      await open();

      await type('#price-hours', '2.50');
      await submitForm();
      answered(http.expectOne(ENTRY()), priceDetail());
      await settle();

      expect(root.textContent).toContain('Saved: the price is updated.');
    });

    it('sends nothing for a number that is not one, and says which field', async () => {
      const { root, open, type, submitForm, $ } = await setup();
      await open();

      await type('#price-hours', 'two');
      await submitForm();

      expect($('#hours-error').textContent).toContain('Enter a number, like 2.5.');
      expect(root.querySelector('aj-admin-status')!.textContent).toContain('1 problem to fix');
    });

    it('says a part quantity that is not a number on that part, and sends nothing', async () => {
      const { root, open, type, submitForm } = await setup();
      await open();

      await type(`#part-qty-${PART_ID}`, 'x');
      await submitForm();

      expect(root.querySelector('.parts li .field-error')!.textContent).toContain('Enter a number, like 2.');
    });

    it('puts the API 400 on its fields, the overlap under year from, and a part error on that part', async () => {
      const { root, http, open, type, submitForm, settle, $ } = await setup();
      await open();

      await type('#price-year-from', '2019');
      await submitForm();
      http.expectOne(ENTRY()).flush(
        problem(400, {
          errors: {
            yearFrom: ['2018–2022 Honda Civic (Car audio) already has a price.'],
            laborHours: ['The labor hours must be from 0 to 9999.99, with at most 2 decimals.'],
            'parts[0].quantity': ['The quantity must be over 0.'],
            parts: ['A price has at most 20 parts.'],
          },
        }),
        { status: 400, statusText: 'Bad' },
      );
      await settle();

      expect($('#year-from-error').textContent).toContain('already has a price');
      expect($('#price-year-from').getAttribute('aria-invalid')).toBe('true');
      expect($('#hours-error').textContent).toContain('at most 2 decimals');
      expect(root.querySelector('.parts li .field-error')!.textContent).toContain('The quantity must be over 0.');
      expect(root.querySelector('#parts-error')!.textContent).toContain('at most 20 parts');
      const summary = root.querySelector('aj-admin-status')!;
      expect(summary.textContent).toContain('4 problems to fix');
      expect(summary.textContent).toContain('CAR-SPEAKER: The quantity must be over 0.');
    });

    it('clears the messages when the form is edited, and keeps what was typed after a failed save', async () => {
      const { root, http, open, type, submitForm, settle, $ } = await setup();
      await open();

      await type('#price-year-from', '2019');
      await submitForm();
      http.expectOne(ENTRY()).flush(problem(400, { errors: { yearFrom: ['Overlap.'] } }), { status: 400, statusText: 'Bad' });
      await settle();
      expect($<HTMLInputElement>('#price-year-from').value).toBe('2019');
      expect(root.querySelector('#year-from-error')).not.toBeNull();

      await type('#price-year-from', '2020');
      expect(root.querySelector('#year-from-error')).toBeNull();
    });

    it('shows the API sentence with Reload for a 409, keeps the typed draft, and reloads on request', async () => {
      const { root, http, open, type, submitForm, settle, buttonWithText, $ } = await setup();
      await open();

      await type('#price-hours', '9');
      await submitForm();
      http.expectOne(ENTRY()).flush(problem(409, { detail: CHANGED }), { status: 409, statusText: 'Conflict' });
      await settle();

      expect(root.querySelector('aj-admin-status')!.textContent).toContain(CHANGED);
      expect($<HTMLInputElement>('#price-hours').value).toBe('9');
      buttonWithText('Reload this price').click();
      await settle();
      http.expectOne(ENTRY()).flush(priceDetail({ laborHours: 4, updatedAt: LATER }));
      http.expectOne(BUILDER).flush(builderAnswer());
      await settle();

      expect($<HTMLInputElement>('#price-hours').value).toBe('4');
    });

    it('keeps an edit made while the save is out, and sends it against the new version', async () => {
      const { http, open, type, submitForm, settle, $ } = await setup();
      await open();

      await type('#price-hours', '3');
      await submitForm();
      const first = http.expectOne(ENTRY());
      await type('#price-make', 'Acura');
      answered(first, priceDetail({ laborHours: 3, updatedAt: LATER }));
      await settle();

      expect($<HTMLInputElement>('#price-make').value).toBe('Acura');
      expect($<HTMLButtonElement>('form button[type="submit"]').disabled).toBe(false);
      await submitForm();
      expect(http.expectOne(ENTRY()).request.body).toMatchObject({ make: 'Acura', laborHours: 3, expectedUpdatedAt: LATER });
      await settle();
    });

    it('is not found when the entry was deleted meanwhile', async () => {
      const { root, http, open, type, submitForm, settle } = await setup();
      await open();

      await type('#price-hours', '3');
      await submitForm();
      http.expectOne(ENTRY()).flush(problem(404), { status: 404, statusText: 'Not Found' });
      await settle();

      expect(root.textContent).toContain('Vehicle price not found');
    });
  });

  describe('a new entry', () => {
    it('shows an empty form, with no On or off, no pricing panel and no Delete', async () => {
      const { root, openNew, $ } = await setup({});
      await openNew();

      expect($('h1').textContent).toBe('New vehicle price');
      expect($<HTMLInputElement>('#price-make').value).toBe('');
      expect($<HTMLSelectElement>('#price-service').value).toBe('');
      expect([...root.querySelectorAll('#price-service option')][0]!.textContent!.trim()).toBe('Choose a service');
      expect(root.querySelector('#price-active')).toBeNull();
      expect(root.querySelector('.pricing')).toBeNull();
      expect(root.textContent).not.toContain('Delete');
      expect($<HTMLButtonElement>('form button[type="submit"]').textContent!.trim()).toBe('Make this price');
    });

    it('posts the entry with no version, then goes to its page in place of this one', async () => {
      const { http, navigate, openNew, type, choose, click, submitForm, settle } = await setup({});
      await openNew();

      await type('#price-make', ' Honda ');
      await type('#price-model', 'Civic');
      await type('#price-year-from', '2018');
      await type('#price-year-to', '2022');
      await choose('#price-service', 'car-audio');
      await type('#price-hours', '');
      await choose('#part-pick', PART_ID);
      await click('.add button');
      await submitForm();

      const request = http.expectOne(LIST);
      expect(request.request.method).toBe('POST');
      expect(request.request.body).toEqual({
        make: 'Honda',
        model: 'Civic',
        yearFrom: 2018,
        yearTo: 2022,
        service: 'car-audio',
        laborHours: 0,
        installMinutesAdjust: 0,
        parts: [{ catalogItemId: PART_ID, quantity: 1 }],
      });
      answered(request, priceDetail(), 201);
      await settle();

      expect(navigate).toHaveBeenCalledWith(['/vehicle-prices', PRICE_ID], { replaceUrl: true });
    });

    it('carries what was typed while the POST was out to the page of the new entry, and only that', async () => {
      const { http, navigate, openNew, type, choose, submitForm, settle } = await setup({});
      await openNew();

      await type('#price-make', 'Honda');
      await type('#price-model', 'Civic');
      await type('#price-year-from', '2018');
      await type('#price-year-to', '2022');
      await choose('#price-service', 'car-audio');
      await submitForm();
      const request = http.expectOne(LIST);
      await type('#price-model', 'Accord');
      answered(request, priceDetail(), 201);
      await settle();

      expect(navigate).toHaveBeenCalledWith(['/vehicle-prices', PRICE_ID], { replaceUrl: true });
      const carry = TestBed.inject(VehiclePriceCarry).take(PRICE_ID);
      expect(carry?.draft).toMatchObject({ make: 'Honda', model: 'Accord' });
      expect(carry?.parts).toBeUndefined();
    });

    it('carries nothing when nothing was typed while the POST was out', async () => {
      const { http, openNew, type, choose, submitForm, settle } = await setup({});
      await openNew();

      await type('#price-make', 'Honda');
      await type('#price-model', 'Civic');
      await type('#price-year-from', '2018');
      await type('#price-year-to', '2022');
      await choose('#price-service', 'car-audio');
      await submitForm();
      answered(http.expectOne(LIST), priceDetail(), 201);
      await settle();

      expect(TestBed.inject(VehiclePriceCarry).take(PRICE_ID)).toBeNull();
    });

    it('drops what it carried when the navigation to the new entry is refused', async () => {
      const { http, navigate, openNew, type, choose, submitForm, settle } = await setup({});
      await openNew();
      navigate.mockResolvedValue(false);

      await type('#price-make', 'Honda');
      await type('#price-model', 'Civic');
      await type('#price-year-from', '2018');
      await type('#price-year-to', '2022');
      await choose('#price-service', 'car-audio');
      await submitForm();
      const request = http.expectOne(LIST);
      await type('#price-model', 'Accord');
      answered(request, priceDetail(), 201);
      await settle();

      expect(TestBed.inject(VehiclePriceCarry).take(PRICE_ID)).toBeNull();
    });

    it('shows the carried edits over the loaded entry, as unsaved changes, and uses them once', async () => {
      const { open, settle, $ } = await setup({ id: PRICE_ID }, { draft: { ...draftFromDetail(priceDetail()), model: 'Accord' } });
      await open();

      expect($<HTMLInputElement>('#price-model').value).toBe('Accord');
      expect($<HTMLInputElement>('#price-make').value).toBe(priceDetail().make);
      expect($<HTMLButtonElement>('form button[type="submit"]').disabled).toBe(false);
      expect(TestBed.inject(VehiclePriceCarry).take(PRICE_ID)).toBeNull();
      await settle();
    });

    it('does not go to the new entry when the admin has left the page before the answer', async () => {
      const { fixture, http, navigate, openNew, type, choose, submitForm, settle } = await setup({});
      await openNew();

      await type('#price-make', 'Honda');
      await type('#price-model', 'Civic');
      await type('#price-year-from', '2018');
      await type('#price-year-to', '2022');
      await choose('#price-service', 'car-audio');
      await submitForm();
      const request = http.expectOne(LIST);
      fixture.destroy();
      answered(request, priceDetail(), 201);
      await settle();

      expect(navigate).not.toHaveBeenCalled();
    });

    it('puts the 400 of a new entry on its fields', async () => {
      const { root, http, openNew, type, submitForm, settle, $ } = await setup({});
      await openNew();

      await type('#price-make', 'Honda');
      await submitForm();
      http.expectOne(LIST).flush(problem(400, { errors: { service: ['Choose a service from the list.'], model: ['Model is required.'] } }), { status: 400, statusText: 'Bad' });
      await settle();

      expect($('#service-error').textContent).toContain('Choose a service from the list.');
      expect($('#model-error').textContent).toContain('Model is required.');
      expect(root.querySelector('aj-admin-status')!.textContent).toContain('2 problems to fix');
    });
  });

  describe('On or off', () => {
    it('is a checkbox on one line with its label, and applies at once with the version', async () => {
      const { root, http, open, click, settle, $ } = await setup();
      await open();

      const line = $('.check-line');
      expect(line.querySelector('input[type="checkbox"]')).not.toBeNull();
      expect(line.querySelector('label')!.textContent!.trim()).toBe('Active');
      expect($<HTMLInputElement>('#price-active').checked).toBe(true);
      await click('#price-active');
      const request = http.expectOne(ENTRY() + '/active');
      expect(request.request.method).toBe('PATCH');
      expect(request.request.body).toEqual({ isActive: false, expectedUpdatedAt: VERSION });
      answered(request, priceDetail({ isActive: false, updatedAt: LATER, priceable: false, reason: 'This price is turned off.' }));
      await settle();

      expect(root.textContent).toContain('Turned off.');
      expect($('.identity').textContent).toContain('Off');
      expect($('.pricing').textContent).toContain('Does not price: This price is turned off.');
    });

    it('goes back to what the entry is when the change is refused, and says why', async () => {
      const { root, http, open, click, settle, $ } = await setup();
      await open();

      await click('#price-active');
      http.expectOne(ENTRY() + '/active').flush(problem(409, { detail: CHANGED }), { status: 409, statusText: 'Conflict' });
      await settle();

      expect($<HTMLInputElement>('#price-active').checked).toBe(true);
      expect(root.textContent).toContain(CHANGED);
    });

    it('keeps what was typed and not yet saved when the entry is turned on or off', async () => {
      const { http, open, click, type, settle, $ } = await setup();
      await open();

      await type('#price-hours', '7');
      await click('#price-active');
      answered(http.expectOne(ENTRY() + '/active'), priceDetail({ isActive: false, updatedAt: LATER }));
      await settle();

      expect($<HTMLInputElement>('#price-hours').value).toBe('7');
    });
  });

  describe('delete', () => {
    it('asks in the page first, then deletes with the version and goes back to the list the admin came from', async () => {
      const { root, http, navigate, open, click, settle, buttonWithText } = await setup();
      TestBed.inject(VehiclePriceListMemory).params.set({ active: 'off' });
      const confirm = vi.spyOn(window, 'confirm');
      await open();

      await click('.delete-open');
      expect(root.textContent).toContain("Delete Honda Civic (2018–2022, Car audio)? This can't be undone.");
      expect(root.querySelector('.delete-open')).toBeNull();
      buttonWithText('Yes, delete it').click();
      await settle();
      const request = http.expectOne(ENTRY());
      expect(request.request.method).toBe('DELETE');
      expect(request.request.body).toEqual({ expectedUpdatedAt: VERSION });
      request.flush(null, { status: 204, statusText: 'No Content' });
      await settle();

      expect(navigate).toHaveBeenCalledWith(['/vehicle-prices'], { queryParams: { active: 'off' } });
      expect(confirm).not.toHaveBeenCalled();
    });

    it('does not go back to the list when the admin has left the page before the answer', async () => {
      const { fixture, http, navigate, open, click, settle, buttonWithText } = await setup();
      await open();

      await click('.delete-open');
      buttonWithText('Yes, delete it').click();
      await settle();
      const request = http.expectOne(ENTRY());
      fixture.destroy();
      request.flush(null, { status: 204, statusText: 'No Content' });
      await settle();

      expect(navigate).not.toHaveBeenCalled();
    });

    it('keeps the entry when the admin keeps it', async () => {
      const { root, open, click, buttonWithText, settle } = await setup();
      await open();

      await click('.delete-open');
      buttonWithText('Keep it').click();
      await settle();

      expect(root.querySelector('.delete-open')).not.toBeNull();
    });

    it('says the API sentence for a 409 and offers Reload', async () => {
      const { root, http, open, click, settle, buttonWithText } = await setup();
      await open();

      await click('.delete-open');
      buttonWithText('Yes, delete it').click();
      await settle();
      http.expectOne(ENTRY()).flush(problem(409, { detail: CHANGED }), { status: 409, statusText: 'Conflict' });
      await settle();

      expect(root.textContent).toContain(CHANGED);
      expect(root.querySelector('.delete-open')).not.toBeNull();
    });

    it('goes back to the list when the entry is already gone', async () => {
      const { http, navigate, open, click, settle, buttonWithText } = await setup();
      await open();

      await click('.delete-open');
      buttonWithText('Yes, delete it').click();
      await settle();
      http.expectOne(ENTRY()).flush(problem(404), { status: 404, statusText: 'Not Found' });
      await settle();

      expect(navigate).toHaveBeenCalledWith(['/vehicle-prices'], { queryParams: {} });
    });
  });

  describe('the install time adjustment', () => {
    it('shows the stored adjustment, with a hint that says what it is and a link to the car settings', async () => {
      const { root, open, $ } = await setup();
      await open(priceDetail({ installMinutesAdjust: -45 }));

      expect($<HTMLInputElement>('#price-adjust').value).toBe('-45');
      expect(root.querySelector('label[for="price-adjust"]')!.textContent).toBe('Install time adjustment (minutes)');
      const hint = $('#adjust-hint');
      expect(hint.textContent).toContain('from -240 to 240 in steps of 15');
      expect(hint.textContent).toContain('Leave empty for none');
      expect(hint.querySelector('a')!.getAttribute('href')).toBe('/settings?site=car');
    });

    it('sends the adjustment typed, a negative one included, with the rest of the entry', async () => {
      const { http, open, type, submitForm, settle, $ } = await setup();
      await open();

      await type('#price-adjust', '-30');
      await submitForm();

      const request = http.expectOne(ENTRY());
      expect(request.request.body).toMatchObject({ installMinutesAdjust: -30, laborHours: 2.5, expectedUpdatedAt: VERSION });
      answered(request, priceDetail({ installMinutesAdjust: -30, updatedAt: LATER }));
      await settle();

      expect($<HTMLInputElement>('#price-adjust').value).toBe('-30');
      expect($<HTMLButtonElement>('form button[type="submit"]').disabled).toBe(true);
    });

    it('sends 0 for an emptied field', async () => {
      const { http, open, type, submitForm, settle } = await setup();
      await open(priceDetail({ installMinutesAdjust: 60 }));

      await type('#price-adjust', '');
      await submitForm();

      const request = http.expectOne(ENTRY());
      expect(request.request.body).toMatchObject({ installMinutesAdjust: 0 });
      answered(request, priceDetail({ installMinutesAdjust: 0, updatedAt: LATER }));
      await settle();
    });

    it('sends nothing for text that is not whole minutes, and says which field', async () => {
      const { root, open, type, submitForm, $ } = await setup();
      await open();

      await type('#price-adjust', '1.5');
      await submitForm();

      expect($('#adjust-error').textContent).toContain('Enter a whole number.');
      expect($('#price-adjust').getAttribute('aria-invalid')).toBe('true');
      expect(root.querySelector('aj-admin-status')!.textContent).toContain('1 problem to fix');
    });

    it('puts the API sentence under the field and keeps what was typed', async () => {
      const { http, open, type, submitForm, settle, $ } = await setup();
      await open();

      await type('#price-adjust', '25');
      await submitForm();
      http.expectOne(ENTRY()).flush(
        problem(400, { errors: { installMinutesAdjust: ['The install time adjustment must be a whole number of minutes from -240 to 240, in steps of 15.'] } }),
        { status: 400, statusText: 'Bad' },
      );
      await settle();

      expect($('#adjust-error').textContent).toContain('in steps of 15');
      expect($<HTMLInputElement>('#price-adjust').value).toBe('25');
    });

    it('is a text field, not a numeric keypad, because a signed number needs a minus key (iOS has none on the numeric pad)', async () => {
      const { open, $ } = await setup();
      await open();

      expect($('#price-adjust').getAttribute('inputmode')).toBe('text');
    });

    it('is empty on a new entry', async () => {
      const { openNew, $ } = await setup({});
      await openNew();

      expect($<HTMLInputElement>('#price-adjust').value).toBe('');
    });
  });
});
