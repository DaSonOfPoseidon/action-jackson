import carOptions from '@contracts/car-options.json';
import { PRICE_ID, listRow, partView, priceDetail, priceList } from './vehicle-price-fixtures';
import {
  ADJUST_LIMITS,
  MAKE_MAX,
  MODEL_MAX,
  SERVICE_OPTIONS,
  YEAR_MIN,
  adjustText,
  isServiceValue,
  isVehiclePriceId,
  parseVehiclePriceDetail,
  parseVehiclePriceList,
  serviceLabel,
  yearsText,
} from './vehicle-price-models';

describe('isVehiclePriceId', () => {
  it('accepts a hyphenated id, in any case', () => {
    expect(isVehiclePriceId(PRICE_ID)).toBe(true);
    expect(isVehiclePriceId(PRICE_ID.toUpperCase())).toBe(true);
  });

  it.each([
    [null],
    ['new'],
    [''],
    ['00000000-0000-0000-0000-000000000000'],
    [`{${PRICE_ID}}`],
    [PRICE_ID.replaceAll('-', '')],
    [`${PRICE_ID}/x`],
    ['../x'],
  ])('refuses %s without a call', (id) => {
    expect(isVehiclePriceId(id)).toBe(false);
  });
});

describe('the contract', () => {
  it('gives the services and the limits, never a copy', () => {
    expect(SERVICE_OPTIONS).toEqual(carOptions.quote.services);
    expect(MAKE_MAX).toBe(carOptions.limits.make.max);
    expect(MODEL_MAX).toBe(carOptions.limits.model.max);
    expect(YEAR_MIN).toBe(carOptions.limits.vehicleYearMin);
    expect(ADJUST_LIMITS).toEqual(carOptions.limits.booking.installAdjustMinutes);
    expect(ADJUST_LIMITS).toEqual({ min: -240, max: 240, step: 15 });
  });

  it('knows a service by its value, and says one it does not know as it came', () => {
    expect(isServiceValue('car-audio')).toBe(true);
    expect(isServiceValue('bogus')).toBe(false);
    expect(isServiceValue(null)).toBe(false);
    expect(serviceLabel('car-audio')).toBe('Car audio');
    expect(serviceLabel('retired-service')).toBe('retired-service');
  });
});

describe('yearsText', () => {
  it('says a range, or one year once', () => {
    expect(yearsText(2018, 2022)).toBe('2018–2022');
    expect(yearsText(2019, 2019)).toBe('2019');
  });
});

describe('parseVehiclePriceList', () => {
  it('reads an answer', () => {
    const list = parseVehiclePriceList(priceList([listRow(), listRow({ id: 'b', model: 'Accord' })], { truncated: true }));

    expect(list?.items.map((row) => row.model)).toEqual(['Civic', 'Accord']);
    expect(list?.items[0]).toMatchObject({ make: 'Honda', yearFrom: 2018, yearTo: 2022, serviceLabel: 'Car audio', laborHours: 2.5, partCount: 1, isActive: true });
    expect(list?.truncated).toBe(true);
  });

  it.each([
    ['null', null],
    ['an array', []],
    ['no items', { truncated: false }],
    ['items that are not a list', priceList([], { items: 'x' })],
    ['no truncated flag', { items: [] }],
    ['a row with a text year', priceList([listRow({ yearFrom: '2018' })])],
    ['a row that lost its hours', priceList([listRow({ laborHours: undefined })])],
    ['a row that lost its flag', priceList([listRow({ isActive: undefined })])],
    ['a row that lost its adjustment', priceList([listRow({ installMinutesAdjust: undefined })])],
    ['a row with a fractional adjustment', priceList([listRow({ installMinutesAdjust: 7.5 })])],
    ['a row that is not an object', priceList(['x' as unknown as object])],
  ])('refuses %s', (_name, body) => {
    expect(parseVehiclePriceList(body)).toBeNull();
  });
});

describe('parseVehiclePriceDetail', () => {
  it('reads an answer with its parts, its rate and its reason', () => {
    const read = parseVehiclePriceDetail(priceDetail({ priceable: false, reason: 'A part is turned off.', laborRate: null, parts: [partView(), partView({ code: 'X', isLineable: false, isActive: false })] }));

    expect(read).toMatchObject({ id: PRICE_ID, make: 'Honda', service: 'car-audio', serviceLabel: 'Car audio', laborHours: 2.5, priceable: false, reason: 'A part is turned off.', laborRate: null });
    expect(read?.parts).toHaveLength(2);
    expect(read?.parts[0]).toMatchObject({ code: 'CAR-SPEAKER', unitPrice: 120, quantity: 2, isActive: true, isLineable: true });
    expect(read?.parts[1]).toMatchObject({ isLineable: false, isActive: false });
    expect(read?.updatedAt).toBe('2026-11-20T12:00:00+00:00');
  });

  it('reads a priceable entry with no reason', () => {
    expect(parseVehiclePriceDetail(priceDetail())).toMatchObject({ priceable: true, reason: null, laborRate: 75 });
  });

  it.each([
    ['null', null],
    ['an array', []],
    ['no parts', priceDetail({ parts: undefined })],
    ['a part with a text price', priceDetail({ parts: [partView({ unitPrice: '120' })] })],
    ['a part that lost its flag', priceDetail({ parts: [partView({ isLineable: undefined })] })],
    ['no priceable flag', priceDetail({ priceable: undefined })],
    ['a reason that is a number', priceDetail({ reason: 3 })],
    ['a rate that is a text', priceDetail({ laborRate: '75' })],
    ['a rate that is missing', priceDetail({ laborRate: undefined })],
    ['no version', priceDetail({ updatedAt: undefined })],
    ['no service label', priceDetail({ serviceLabel: undefined })],
  ])('refuses %s', (_name, body) => {
    expect(parseVehiclePriceDetail(body)).toBeNull();
  });
});

describe('adjustText', () => {
  it.each([
    [30, '+30 min'],
    [-15, '−15 min'],
    [240, '+240 min'],
    [-240, '−240 min'],
    [0, ''],
  ])('says %i as "%s"', (minutes, text) => {
    expect(adjustText(minutes)).toBe(text);
  });
});
