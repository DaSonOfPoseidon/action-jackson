import { detail, listItem, payment } from './invoice-fixtures';
import {
  INVOICE_STATUSES,
  PAYMENT_METHODS,
  amountText,
  formatCount,
  formatMoney,
  formatPercent,
  invoiceStatusLabel,
  isAmountText,
  isInvoiceNumber,
  isInvoiceRoute,
  isInvoiceStatus,
  isPaymentMethod,
  parseInvoiceDetail,
  parseInvoicePage,
  paymentMethodLabel,
} from './invoice-models';

describe('invoice statuses', () => {
  it('knows the five names the API uses, exactly', () => {
    expect([...INVOICE_STATUSES]).toEqual(['Draft', 'Sent', 'Paid', 'Overdue', 'Cancelled']);
    expect(isInvoiceStatus('Draft')).toBe(true);
    expect(isInvoiceStatus('draft')).toBe(false);
    expect(isInvoiceStatus('Pending')).toBe(false);
    expect(isInvoiceStatus(3)).toBe(false);
  });

  it('says a status in words, and a status it does not know as it came', () => {
    expect(invoiceStatusLabel('Overdue')).toBe('Overdue');
    expect(invoiceStatusLabel('Void')).toBe('Void');
  });
});

describe('payment methods', () => {
  it('knows the five names the API uses, exactly, and says Bank transfer as two words', () => {
    expect([...PAYMENT_METHODS]).toEqual(['Cash', 'Check', 'Card', 'BankTransfer', 'Other']);
    expect(isPaymentMethod('BankTransfer')).toBe(true);
    expect(isPaymentMethod('bank transfer')).toBe(false);
    expect(paymentMethodLabel('BankTransfer')).toBe('Bank transfer');
    expect(paymentMethodLabel('Wire')).toBe('Wire');
  });
});

describe('isInvoiceRoute', () => {
  it.each([
    ['lan', 'INV-2026-0001', true],
    ['car', 'INV-2026-12345', true],
    ['car', 'INV-2026-999999', true],
    ['LAN', 'INV-2026-0001', false],
    ['main', 'INV-2026-0001', false],
    ['lan', 'INV-2026-001', false],
    ['lan', 'INV-2026-1000000', false],
    ['lan', 'inv-2026-0001', false],
    ['lan', 'INV-26-0001', false],
    ['lan', '12345678', false],
    ['lan', 'INV-2026-0001\n', false],
    ['lan', '../x', false],
  ])('%s/%s is %s', (site, number, valid) => {
    expect(isInvoiceRoute(site, number)).toBe(valid);
  });

  it('knows an invoice number by its shape alone', () => {
    expect(isInvoiceNumber('INV-2026-0001')).toBe(true);
    expect(isInvoiceNumber('INV-2026-00001')).toBe(true);
    expect(isInvoiceNumber('12345678')).toBe(false);
    expect(isInvoiceNumber(null)).toBe(false);
  });
});

describe('parseInvoicePage', () => {
  it('reads a page of the API', () => {
    const page = { items: [listItem(), listItem({ dueOn: null, issuedOn: null, status: 'Draft' })], next: 'CURSOR' };

    expect(parseInvoicePage(page)).toEqual(page);
  });

  it.each([
    ['not an object', 'nope'],
    ['no items', { next: null }],
    ['items that are not a list', { items: 'x', next: null }],
    ['a next that is a number', { items: [], next: 3 }],
    ['an item with an unknown status', { items: [{ ...listItem(), status: 'Void' }], next: null }],
    ['an item with a made-up site', { items: [{ ...listItem(), site: 'main' }], next: null }],
    ['an item whose number is not an invoice number', { items: [{ ...listItem(), invoiceNumber: '12345678' }], next: null }],
    ['an item with a total that is text', { items: [{ ...listItem(), total: '700' }], next: null }],
    ['an item with a due date that is not a day', { items: [{ ...listItem(), dueOn: 'soon' }], next: null }],
    ['an item with no pastDue', { items: [{ ...listItem(), pastDue: undefined }], next: null }],
  ])('is unreadable for %s', (_name, body) => {
    expect(parseInvoicePage(body)).toBeNull();
  });
});

describe('parseInvoiceDetail', () => {
  it('reads a detail of the API', () => {
    const full = detail({ notes: 'Net 14.', payments: [payment(), payment({ id: '0198f3a0-0000-7000-8000-0000000000b2', reference: null, note: 'wire', method: 'BankTransfer' })] });

    expect(parseInvoiceDetail(full)).toEqual(full);
  });

  it('reads a draft with no dates and no notes', () => {
    const draft = detail({ status: 'Draft', issuedOn: null, dueOn: null, notes: null, payments: [] });

    expect(parseInvoiceDetail(draft)).toEqual(draft);
  });

  it('keeps the balance the API sent, and works out nothing', () => {
    // A balance that is not the total less what was paid: the page shows the API's, it never recomputes it.
    const odd = detail({ total: 100, paid: 40, balance: 12.34 });

    expect(parseInvoiceDetail(odd)!.balance).toBe(12.34);
  });

  it.each([
    ['not an object', null],
    ['an unknown status', { ...detail(), status: 'Void' }],
    ['an unknown allowed status', { ...detail(), allowedStatuses: ['Void'] }],
    ['no customer', { ...detail(), customer: null }],
    ['a payment with an unknown method', { ...detail(), payments: [{ ...payment(), method: 'Wire' }] }],
    ['a payment with no amount', { ...detail(), payments: [{ ...payment(), amount: undefined }] }],
    ['a line with no description', { ...detail(), lines: [{ ...detail().lines[0], description: undefined }] }],
    ['no canRecordPayment', { ...detail(), canRecordPayment: undefined }],
    ['no canEditDueDate', { ...detail(), canEditDueDate: undefined }],
    ['no updatedAt', { ...detail(), updatedAt: undefined }],
    ['a notes that is a number', { ...detail(), notes: 4 }],
    ['a balance that is text', { ...detail(), balance: '60' }],
    ['a due date that is not a day', { ...detail(), dueOn: '12/04/2026' }],
  ])('is unreadable for %s', (_name, body) => {
    expect(parseInvoiceDetail(body)).toBeNull();
  });
});

describe('formatting', () => {
  it('formats money, counts and percents without changing them', () => {
    expect(formatMoney(1234.5)).toBe('$1,234.50');
    expect(formatCount(2.5)).toBe('2.5');
    expect(formatPercent(12.5)).toBe('12.5%');
  });

  it('writes an amount of the API as the text of an amount field: two decimals, no sign, no separators', () => {
    expect(amountText(59.75)).toBe('59.75');
    expect(amountText(60)).toBe('60.00');
    expect(amountText(0.5)).toBe('0.50');
    expect(amountText(1234.56)).toBe('1234.56');
    expect(amountText(9999999999.99)).toBe('9999999999.99');
  });
});

describe('isAmountText', () => {
  it.each([
    ['25', true],
    ['25.5', true],
    ['25.50', true],
    ['0.01', true],
    ['9999999999.99', true],
    ['', false],
    ['25.', false],
    ['.5', false],
    ['25.505', false],
    ['-5', false],
    ['1,000', false],
    ['$25', false],
    ['1e3', false],
    ['abc', false],
    ['12345678901', false],
    ['25\n', false],
  ])('%j is %s', (text, valid) => {
    expect(isAmountText(text)).toBe(valid);
  });
});
