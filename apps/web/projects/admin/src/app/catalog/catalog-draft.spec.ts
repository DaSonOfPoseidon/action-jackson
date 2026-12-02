import { detail, part } from './catalog-fixtures';
import { draftFromDetail, draftKey, emptyDraft, itemBody, partsBody, partsFromDetail, partsKey } from './catalog-draft';
import { type CatalogDetail, parseCatalogDetail } from './catalog-models';

const read = (overrides: object = {}): CatalogDetail => parseCatalogDetail(detail(overrides))!;

describe('the item draft', () => {
  it('holds every field as text, with none as empty', () => {
    const draft = draftFromDetail(read({ laborHours: 0.5, materialCost: 1.25, costUnitType: 'PerUnit', purchaseUrl: 'https://example.com' }));

    expect(draft).toMatchObject({
      name: 'PoE Camera Install',
      price: '50',
      laborHours: '0.5',
      materialCost: '1.25',
      thresholdAmount: '',
      costUnitType: 'PerUnit',
      purchaseUrl: 'https://example.com',
      sortOrder: '0',
    });
    expect(draftFromDetail(read({ laborHours: null, purchaseUrl: null, costUnitType: null }))).toMatchObject({ laborHours: '', purchaseUrl: '', costUnitType: '' });
  });

  it('has a key that changes with any field', () => {
    const draft = draftFromDetail(read());

    expect(draftKey(draft)).toBe(draftKey(draftFromDetail(read())));
    expect(draftKey({ ...draft, price: '51' })).not.toBe(draftKey(draft));
  });

  it('starts a new item with a unit type and a sort order and nothing else', () => {
    expect(emptyDraft()).toMatchObject({ code: '', name: '', unitType: 'PerUnit', sortOrder: '0', price: '' });
  });
});

describe('itemBody', () => {
  it('makes the body of an edit: numbers as numbers, empty as none, the version and no code', () => {
    const draft = { ...draftFromDetail(read()), price: ' 12.50 ', laborHours: '', purchaseUrl: '  ', costUnitType: '', sortOrder: '3' };

    const built = itemBody(draft, { kind: 'edit', expectedUpdatedAt: 'V' });

    expect(built).toEqual({
      kind: 'ok',
      body: {
        name: 'PoE Camera Install',
        description: 'Mounts and aims a camera.',
        category: 'Services',
        unitType: 'PerUnit',
        unitLabel: 'camera',
        price: 12.5,
        thresholdAmount: null,
        materialCost: null,
        costUnitType: null,
        laborHours: null,
        purchaseUrl: null,
        sortOrder: 3,
        expectedUpdatedAt: 'V',
      },
    });
  });

  it('makes the body of a new item with its code and no version', () => {
    const built = itemBody({ ...emptyDraft(), code: 'NEW-1', name: 'N', category: 'C', price: '1' }, { kind: 'new' });

    expect(built.kind).toBe('ok');
    if (built.kind === 'ok') {
      expect(built.body['code']).toBe('NEW-1');
      expect(built.body).not.toHaveProperty('expectedUpdatedAt');
    }
  });

  it('sends a threshold amount for a threshold item only', () => {
    const threshold = { ...draftFromDetail(read({ unitType: 'Threshold', thresholdAmount: 100 })) };
    const plain = { ...draftFromDetail(read()), thresholdAmount: '75' };

    const kept = itemBody(threshold, { kind: 'edit', expectedUpdatedAt: 'V' });
    const dropped = itemBody(plain, { kind: 'edit', expectedUpdatedAt: 'V' });

    expect(kept.kind === 'ok' && kept.body['thresholdAmount']).toBe(100);
    expect(dropped.kind === 'ok' && dropped.body['thresholdAmount']).toBeNull();
  });

  it.each([
    ['price', 'abc'],
    ['price', '1,5'],
    ['price', '12.'],
    ['materialCost', '$3'],
    ['laborHours', '1e3'],
    ['sortOrder', '1.5'],
  ] as const)('says a %s of "%s" is not a number, without a call', (field, value) => {
    const built = itemBody({ ...draftFromDetail(read()), [field]: value }, { kind: 'edit', expectedUpdatedAt: 'V' });

    expect(built.kind).toBe('invalid');
    if (built.kind === 'invalid') {
      expect(Object.keys(built.errors)).toEqual([field]);
    }
  });

  it('leaves the range and the decimals to the API', () => {
    const built = itemBody({ ...draftFromDetail(read()), price: '-5', laborHours: '0.001' }, { kind: 'edit', expectedUpdatedAt: 'V' });

    expect(built.kind).toBe('ok');
    expect(built.kind === 'ok' && built.body['price']).toBe(-5);
  });
});

describe('the parts list', () => {
  const drafts = () => partsFromDetail(read({ components: [part(), part({ itemId: 'c', code: 'C', name: 'C item', quantity: 0.5 })] }));

  it('is the parts as text, in the order the API sent', () => {
    expect(drafts().map((p) => [p.itemId, p.code, p.quantity])).toEqual([
      ['0198a1b2-0000-7000-8000-000000000002', 'CAT6-KEYSTONE', '2'],
      ['c', 'C', '0.5'],
    ]);
  });

  it('has a key that changes with a quantity and ignores spaces around it', () => {
    const list = drafts();

    expect(partsKey(list)).toBe(partsKey(list.map((p) => ({ ...p, quantity: ` ${p.quantity} ` }))));
    expect(partsKey(list)).not.toBe(partsKey([{ ...list[0]!, quantity: '3' }, list[1]!]));
    expect(partsKey(list)).not.toBe(partsKey([list[0]!]));
  });

  it('makes the whole list with the version', () => {
    expect(partsBody(drafts(), 'V')).toEqual({
      kind: 'ok',
      body: {
        components: [
          { componentId: '0198a1b2-0000-7000-8000-000000000002', quantity: 2 },
          { componentId: 'c', quantity: 0.5 },
        ],
        expectedUpdatedAt: 'V',
      },
    });
    expect(partsBody([], 'V')).toEqual({ kind: 'ok', body: { components: [], expectedUpdatedAt: 'V' } });
  });

  it('names the part whose quantity is not a number or is missing', () => {
    const list = drafts().map((p, i) => ({ ...p, quantity: i === 0 ? 'many' : '' }));

    const built = partsBody(list, 'V');

    expect(built.kind).toBe('invalid');
    if (built.kind === 'invalid') {
      expect(built.errors).toEqual(['CAT6-KEYSTONE: Enter a number, like 12.50.', 'C: The quantity is required.']);
    }
  });
});
