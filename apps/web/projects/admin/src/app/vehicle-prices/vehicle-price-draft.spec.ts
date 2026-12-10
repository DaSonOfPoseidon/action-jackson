import { OTHER_PART_ID, PART_ID, VERSION, partView, priceDetail } from './vehicle-price-fixtures';
import { type PartDraft, type PriceDraft, draftFromDetail, draftKey, emptyDraft, partsFromDetail, priceBody } from './vehicle-price-draft';
import { parseVehiclePriceDetail } from './vehicle-price-models';

const read = (overrides: object = {}) => parseVehiclePriceDetail(priceDetail(overrides))!;
const filled = (overrides: Partial<PriceDraft> = {}): PriceDraft => ({
  make: 'Honda',
  model: 'Civic',
  yearFrom: '2018',
  yearTo: '2022',
  service: 'car-audio',
  laborHours: '2.5',
  installMinutesAdjust: '0',
  ...overrides,
});
const part = (overrides: Partial<PartDraft> = {}): PartDraft => ({ catalogItemId: PART_ID, code: 'CAR-SPEAKER', name: 'Door speaker pair', quantity: '2', ...overrides });

describe('the draft of an entry', () => {
  it('starts empty, with no service chosen', () => {
    expect(emptyDraft()).toEqual({ make: '', model: '', yearFrom: '', yearTo: '', service: '', laborHours: '', installMinutesAdjust: '' });
  });

  it('is made from a detail, every field as text', () => {
    expect(draftFromDetail(read())).toEqual(filled());
    expect(draftFromDetail(read({ laborHours: 0, yearTo: 2018 }))).toMatchObject({ laborHours: '0', yearTo: '2018' });
  });

  it('has a key that changes with any field', () => {
    const base = draftKey(filled());

    expect(draftKey(filled())).toBe(base);
    expect(draftKey(filled({ model: 'Accord' }))).not.toBe(base);
    expect(draftKey(filled({ service: 'security' }))).not.toBe(base);
  });

  it('makes the parts drafts of a detail, with the quantity as text', () => {
    expect(partsFromDetail(read({ parts: [partView({ quantity: 1.5 }), partView({ catalogItemId: OTHER_PART_ID, code: 'B', name: 'Bee', quantity: 3 })] }))).toEqual([
      { catalogItemId: PART_ID, code: 'CAR-SPEAKER', name: 'Door speaker pair', quantity: '1.5' },
      { catalogItemId: OTHER_PART_ID, code: 'B', name: 'Bee', quantity: '3' },
    ]);
  });
});

describe('priceBody', () => {
  it('sends the text trimmed and the numbers as numbers, the parts in order, and no version for a new entry', () => {
    const built = priceBody(filled({ make: '  Honda ', model: ' Civic  ' }), [part(), part({ catalogItemId: OTHER_PART_ID, code: 'B', quantity: ' 1.5 ' })], { kind: 'new' });

    expect(built).toEqual({
      kind: 'ok',
      body: {
        make: 'Honda',
        model: 'Civic',
        yearFrom: 2018,
        yearTo: 2022,
        service: 'car-audio',
        laborHours: 2.5,
        installMinutesAdjust: 0,
        parts: [
          { catalogItemId: PART_ID, quantity: 2 },
          { catalogItemId: OTHER_PART_ID, quantity: 1.5 },
        ],
      },
    });
  });

  it('sends the version the admin saw for an edit', () => {
    const built = priceBody(filled(), [], { kind: 'edit', expectedUpdatedAt: VERSION });

    expect(built).toMatchObject({ kind: 'ok', body: { expectedUpdatedAt: VERSION, parts: [] } });
  });

  it('sends 0 for empty labor hours', () => {
    expect(priceBody(filled({ laborHours: '  ' }), [], { kind: 'new' })).toMatchObject({ kind: 'ok', body: { laborHours: 0 } });
  });

  it('reads the install time adjustment as text: signed, whole, and empty is 0', () => {
    expect(draftFromDetail(read({ installMinutesAdjust: -45 }))).toMatchObject({ installMinutesAdjust: '-45' });
    expect(priceBody(filled({ installMinutesAdjust: ' -45 ' }), [], { kind: 'new' })).toMatchObject({ kind: 'ok', body: { installMinutesAdjust: -45 } });
    expect(priceBody(filled({ installMinutesAdjust: '30' }), [], { kind: 'new' })).toMatchObject({ kind: 'ok', body: { installMinutesAdjust: 30 } });
    expect(priceBody(filled({ installMinutesAdjust: '' }), [], { kind: 'new' })).toMatchObject({ kind: 'ok', body: { installMinutesAdjust: 0 } });
  });

  it.each(['abc', '1.5', '+30', '1,5', '- 5'])('says "%s" is not a whole number of minutes, without a call', (text) => {
    expect(priceBody(filled({ installMinutesAdjust: text }), [], { kind: 'new' })).toEqual({
      kind: 'invalid',
      errors: { installMinutesAdjust: 'Enter a whole number.' },
      partErrors: {},
    });
  });

  it('sends an empty year as none, for the API to refuse in its words', () => {
    expect(priceBody(filled({ yearFrom: '', yearTo: ' ' }), [], { kind: 'new' })).toMatchObject({ kind: 'ok', body: { yearFrom: null, yearTo: null } });
  });

  it('does not check the order of the years or any range: the API does', () => {
    expect(priceBody(filled({ yearFrom: '2030', yearTo: '1900', laborHours: '99999' }), [], { kind: 'new' })).toMatchObject({ kind: 'ok', body: { yearFrom: 2030, yearTo: 1900, laborHours: 99999 } });
  });

  it.each([
    ['a year with a decimal', { yearFrom: '2018.5' }, 'yearFrom', 'Enter a whole number.'],
    ['a year in words', { yearTo: 'later' }, 'yearTo', 'Enter a whole number.'],
    ['hours in words', { laborHours: 'two' }, 'laborHours', 'Enter a number, like 2.5.'],
    ['hours with a comma', { laborHours: '1,5' }, 'laborHours', 'Enter a number, like 2.5.'],
  ])('says %s and sends nothing', (_name, overrides, field, message) => {
    expect(priceBody(filled(overrides), [], { kind: 'new' })).toEqual({ kind: 'invalid', errors: { [field]: message }, partErrors: {} });
  });

  it('says a quantity that is not a number, or empty, under its part', () => {
    const built = priceBody(filled(), [part({ quantity: 'x' }), part({ catalogItemId: OTHER_PART_ID, code: 'B', quantity: ' ' })], { kind: 'new' });

    expect(built).toEqual({
      kind: 'invalid',
      errors: {},
      partErrors: { [PART_ID]: 'Enter a number, like 2.', [OTHER_PART_ID]: 'The quantity is required.' },
    });
  });
});
