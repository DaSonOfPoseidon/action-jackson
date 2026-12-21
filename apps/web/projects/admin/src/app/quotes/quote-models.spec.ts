import { builder, calculation, carRequest, detail, line, listItem } from './quote-fixtures';
import {
  QUOTE_STATUSES,
  formatCount,
  formatMoney,
  formatPercent,
  isQuoteRoute,
  isQuoteStatus,
  kindLabel,
  parseBuilder,
  parseCalculation,
  parseQuoteDetail,
  parseQuotePage,
  quoteStatusLabel,
} from './quote-models';

describe('quote statuses', () => {
  it('knows the five names the API uses, exactly', () => {
    expect([...QUOTE_STATUSES]).toEqual(['Pending', 'Reviewed', 'Approved', 'Rejected', 'Completed']);
    expect(isQuoteStatus('Pending')).toBe(true);
    expect(isQuoteStatus('pending')).toBe(false);
    expect(isQuoteStatus('New')).toBe(false);
    expect(isQuoteStatus(3)).toBe(false);
  });

  it('says a status in words, and a status it does not know as it came', () => {
    expect(quoteStatusLabel('Reviewed')).toBe('Reviewed');
    expect(quoteStatusLabel('Archived')).toBe('Archived');
  });

  it('says the kinds of quote, and a kind it does not know as it came', () => {
    expect(kindLabel('drops-only')).toBe('Drops only');
    expect(kindLabel('whole-home')).toBe('Whole home');
    expect(kindLabel('something-else')).toBe('something-else');
  });
});

describe('isQuoteRoute', () => {
  it.each([
    ['lan', '12345678', true],
    ['car', '00000001', true],
    ['LAN', '12345678', false],
    ['main', '12345678', false],
    ['lan', '1234567', false],
    ['lan', '123456789', false],
    ['lan', '1234567a', false],
    ['lan', 'builder', false],
    ['lan', '12345678\n', false],
  ])('%s/%s is %s', (site, number, valid) => {
    expect(isQuoteRoute(site, number)).toBe(valid);
  });
});

describe('formatting', () => {
  it('formats money to the cent with a dollar sign and separators, and does not change the amount', () => {
    expect(formatMoney(0)).toBe('$0.00');
    expect(formatMoney(59.16)).toBe('$59.16');
    expect(formatMoney(1234.5)).toBe('$1,234.50');
    expect(formatMoney(9999999999.99)).toBe('$9,999,999,999.99');
  });

  it('formats a quantity and a percent as the API sent them', () => {
    expect(formatCount(2)).toBe('2');
    expect(formatCount(2.5)).toBe('2.5');
    expect(formatCount(1234.56)).toBe('1,234.56');
    expect(formatPercent(12.5)).toBe('12.5%');
    expect(formatPercent(0)).toBe('0%');
  });
});

describe('parseQuotePage', () => {
  it('reads a page', () => {
    expect(parseQuotePage({ items: [listItem()], next: 'C' })).toEqual({ items: [listItem()], next: 'C' });
  });

  it.each([
    ['not an object', 'x'],
    ['no items', { next: null }],
    ['an item of another shape', { items: [{ quoteNumber: '1' }], next: null }],
    ['an unknown status', { items: [{ ...listItem(), status: 'Archived' }], next: null }],
    ['an unknown site', { items: [{ ...listItem(), site: 'main' }], next: null }],
    ['an amount that is text', { items: [{ ...listItem(), total: '700' }], next: null }],
    ['a next that is a number', { items: [], next: 3 }],
  ])('is null for %s', (_name, body) => {
    expect(parseQuotePage(body)).toBeNull();
  });
});

describe('parseQuoteDetail', () => {
  it('reads a detail, with its lines, appointments and the moves the API allows', () => {
    const body = detail({ appointments: [{ id: 'a1', startsAt: '2026-11-30T15:00:00+00:00', status: 'Scheduled' }] });

    expect(parseQuoteDetail(body)).toEqual(body);
  });

  it('keeps the customer request the API sent, and takes missing parts as none', () => {
    const parsed = parseQuoteDetail({ ...detail(), request: { wholeHome: { scope: { networking: true }, notes: 'Call first' } } })!;

    expect(parsed.request.address).toBeNull();
    expect(parsed.request.wholeHome!.scope).toEqual({ networking: true, security: false, voip: false });
    expect(parsed.request.wholeHome!.notes).toBe('Call first');
    expect(parseQuoteDetail({ ...detail(), request: 'junk' })!.request).toEqual({ address: null, homeInfo: null, centralization: null, wholeHome: null, car: null });
  });

  it('reads a car request: the vehicle, the services, the equipment and the description, and a lan one has none', () => {
    const parsed = parseQuoteDetail(carRequest())!;

    expect(parsed.request.car).toEqual({
      vehicle: { year: 2019, make: 'Ford', model: 'F-150', trim: 'XLT' },
      services: ['Car audio', 'Lighting and accessories'],
      equipment: 'We supply the parts',
      description: 'Head unit and a <i>backup</i> camera',
    });
    expect(parsed.request.address).toBeNull();
    expect(parsed.request.homeInfo).toBeNull();
    expect(parseQuoteDetail(detail())!.request.car).toBeNull();
  });

  it('takes a car part of another shape as parts that were not given, never as a page that fails', () => {
    const odd = parseQuoteDetail({ ...detail(), request: { car: { vehicle: 'oops', services: { a: 1 }, equipment: 4, description: null } } })!;
    const junk = parseQuoteDetail({ ...detail(), request: { car: 'junk' } })!;

    expect(odd.request.car).toEqual({ vehicle: null, services: [], equipment: null, description: null });
    expect(junk.request.car).toBeNull();
  });

  it('reads the live invoice and whether an invoice may be made, and no invoice is null', () => {
    const made = detail({ status: 'Approved', invoice: { invoiceNumber: 'INV-2026-0003', status: 'Sent' }, canInvoice: false });

    expect(parseQuoteDetail(made)!.invoice).toEqual({ invoiceNumber: 'INV-2026-0003', status: 'Sent' });
    expect(parseQuoteDetail(made)!.canInvoice).toBe(false);
    expect(parseQuoteDetail(detail({ canInvoice: true }))!.canInvoice).toBe(true);
    expect(parseQuoteDetail(detail())!.invoice).toBeNull();
    expect(parseQuoteDetail({ ...detail(), invoice: undefined })!.invoice).toBeNull();
  });

  it.each([
    ['an unknown status', { status: 'Archived' }],
    ['no canInvoice flag', { canInvoice: undefined }],
    ['an invoice of another shape', { invoice: { invoiceNumber: 3 } }],
    ['a site that is not a business site', { site: 'main' }],
    ['no editable flag', { editable: undefined }],
    ['an allowed status it does not know', { allowedStatuses: ['Pending', 'Closed'] }],
    ['a total that is text', { total: '100' }],
    ['a line of another shape', { lines: [{ id: 'x' }] }],
    ['an appointment of another shape', { appointments: [{ id: 3 }] }],
    ['no customer', { customer: null }],
  ])('is null for %s', (_name, change) => {
    expect(parseQuoteDetail({ ...detail(), ...change })).toBeNull();
  });
});

describe('parseBuilder and parseCalculation', () => {
  it('reads the builder with a labor rate, or with none', () => {
    expect(parseBuilder(builder())).toEqual(builder());
    expect(parseBuilder({ ...builder(), laborRate: null })!.laborRate).toBeNull();
    expect(parseBuilder({ ...builder(), laborRate: '50' })).toBeNull();
    expect(parseBuilder({ laborRate: 50, items: [{ id: 'x' }] })).toBeNull();
  });

  it('reads which items may be an existing panel, and an answer without the member says none may', () => {
    const [camera, , panel] = parseBuilder(builder())!.items;
    expect(camera.canBeExistingPanel).toBe(false);
    expect(panel.canBeExistingPanel).toBe(true);
    const older = { ...builder(), items: builder().items.map(({ canBeExistingPanel: _ignored, ...rest }) => rest) };
    expect(parseBuilder(older)!.items.every((item) => !item.canBeExistingPanel)).toBe(true);
  });

  it('reads a line\'s existing-panel mark, and no mark is false', () => {
    const body = detail({ lines: [line({ existingPanel: true }), line({ id: 'b' })] });
    const withoutMark = { ...body, lines: body.lines.map(({ existingPanel: _ignored, ...rest }) => rest) };
    expect(parseQuoteDetail(body)!.lines.map((l) => l.existingPanel)).toEqual([true, false]);
    expect(parseQuoteDetail(withoutMark)!.lines.map((l) => l.existingPanel)).toEqual([false, false]);
  });

  it('reads the fee percent of equipment lines, none for a site without them, and refuses one that is not a number', () => {
    expect(parseBuilder(builder())!.equipmentFeePercent).toBe(10);
    expect(parseBuilder({ ...builder(), equipmentFeePercent: null })!.equipmentFeePercent).toBeNull();
    const { equipmentFeePercent: _ignored, ...older } = builder();
    expect(parseBuilder(older)!.equipmentFeePercent).toBeNull();
    expect(parseBuilder({ ...builder(), equipmentFeePercent: '10' })).toBeNull();
  });

  it('reads the cost and the fee of an equipment line, and none on any other line', () => {
    const body = detail({ lines: [line({ id: 'a', catalogItemId: null, description: 'Camera kit', quantity: 1, unitPrice: 440, lineTotal: 440, unitCost: 400, fee: 40 }), line({ id: 'b' })] });
    const read = parseQuoteDetail(body)!.lines;
    expect(read.map((l) => [l.unitCost, l.fee])).toEqual([[400, 40], [null, null]]);
    const { unitCost: _cost, fee: _fee, ...bare } = body.lines[1];
    expect(parseQuoteDetail({ ...body, lines: [bare] })!.lines[0]).toMatchObject({ unitCost: null, fee: null });
  });

  it('reads the cost and the fee of a calculated equipment line', () => {
    const answer = calculation({ lines: [{ catalogItemId: null, description: 'Camera kit', quantity: 1, unitPrice: 440, lineTotal: 440, isLabor: false, laborHours: null, unitCost: 400, fee: 40 }] });
    expect(parseCalculation(answer)!.lines[0]).toMatchObject({ unitCost: 400, fee: 40 });
  });

  it('reads a calculation', () => {
    expect(parseCalculation(calculation())).toEqual(calculation());
    expect(parseCalculation({ ...calculation(), total: 'x' })).toBeNull();
    expect(parseCalculation({ ...calculation(), lines: [{ description: 'x' }] })).toBeNull();
    expect(parseCalculation(null)).toBeNull();
  });
});
