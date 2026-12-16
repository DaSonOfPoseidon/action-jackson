import { detail, detailJson, item, ID } from './refusal-fixtures';
import { KIND_LABELS, isRefusalRoute, kindLabel, parseDetail, parsePage, quoteNumberOf, requestRows } from './refusal-models';

const rows = (site: 'lan' | 'car', kind: string, body: unknown) => requestRows(site, kind, body).map((row) => `${row.label}: ${row.value}`);

describe('refusal models', () => {
  it('says each kind in words, and an unknown one as it came', () => {
    expect(KIND_LABELS.consultation).toBe('Consultation request');
    expect(KIND_LABELS.booking).toBe('Booking request');
    expect(kindLabel('booking')).toBe('Booking request');
    expect(kindLabel('constructor')).toBe('constructor');
    expect(kindLabel('quote')).toBe('quote');
  });

  describe('isRefusalRoute', () => {
    it('takes lan or car and a hyphenated id', () => {
      expect(isRefusalRoute('lan', ID)).toBe(true);
      expect(isRefusalRoute('car', ID.toUpperCase())).toBe(true);
    });

    it.each([
      ['main', ID],
      ['LAN', ID],
      ['lan', ''],
      ['lan', ID.replace(/-/g, '')],
      ['lan', `{${ID}}`],
      ['lan', `${ID} `],
      ['lan', '12345678'],
      ['lan', `${ID}/../x`],
    ])('refuses %s / %s', (site, id) => {
      expect(isRefusalRoute(site, id)).toBe(false);
    });
  });

  describe('parsePage', () => {
    it('reads a page and its cursor', () => {
      const page = parsePage({ items: [item(), item({ id: 'aaaaaaaa-1e2f-4a3b-8c4d-5e6f7a8b9c0d' })], next: 'abc' });
      expect(page?.items).toHaveLength(2);
      expect(page?.next).toBe('abc');
    });

    it('reads an item with every nullable null', () => {
      const raw = { ...item(), detail: null, name: null, email: null, phone: null };
      const page = parsePage({ items: [raw], next: null });
      expect(page?.items[0]).toMatchObject({ detail: null, name: null, email: null, phone: null });
    });

    it('keeps a kind it does not know', () => {
      expect(parsePage({ items: [{ ...item(), kind: 'quote' }], next: null })?.items[0].kind).toBe('quote');
    });

    it.each([
      ['not an object', 'x'],
      ['null', null],
      ['no items', { next: null }],
      ['items that is not a list', { items: {}, next: null }],
      ['an unknown site', { items: [{ ...item(), site: 'main' }], next: null }],
      ['an id that is not a guid', { items: [{ ...item(), id: '12345678' }], next: null }],
      ['a status that is a string', { items: [{ ...item(), status: '409' }], next: null }],
      ['a status that is not finite', { items: [{ ...item(), status: null }], next: null }],
      ['a title that is missing', { items: [{ ...item(), title: undefined }], next: null }],
      ['a name that is a number', { items: [{ ...item(), name: 5 }], next: null }],
      ['a time that is missing', { items: [{ ...item(), receivedAt: undefined }], next: null }],
      ['a cursor that is a number', { items: [], next: 5 }],
    ])('refuses %s', (_label, body) => {
      expect(parsePage(body)).toBeNull();
    });
  });

  describe('parseDetail', () => {
    it('reads the item, the errors with their paths and the body', () => {
      const read = parseDetail(detailJson({ errors: { date: ['That day is closed.'], 'customer.email': ['Bad.', 'Worse.'] } }));
      expect(read?.errors).toEqual([
        { path: 'date', messages: ['That day is closed.'] },
        { path: 'customer.email', messages: ['Bad.', 'Worse.'] },
      ]);
      expect(read?.body).toEqual(detail().body);
      expect(read?.idempotencyKey).toBe('key-1');
      expect(read?.title).toBe('That time is no longer open.');
    });

    it('reads no errors, a null body and no key', () => {
      const read = parseDetail(detailJson({ errors: {}, body: null, idempotencyKey: null }));
      expect(read?.errors).toEqual([]);
      expect(read?.body).toBeNull();
      expect(read?.idempotencyKey).toBeNull();
    });

    it('reads a body that is a string, a list or a number as it is', () => {
      expect(parseDetail(detailJson({ body: 'not json {' }))?.body).toBe('not json {');
      expect(parseDetail(detailJson({ body: [1] }))?.body).toEqual([1]);
      expect(parseDetail(detailJson({ body: 42 }))?.body).toBe(42);
    });

    it('reads a missing body as null', () => {
      const raw = detailJson();
      delete raw['body'];
      expect(parseDetail(raw)?.body).toBeNull();
    });

    it('keeps an error path that is __proto__ as a path', () => {
      const errors = JSON.parse('{"__proto__":["x"],"constructor":["y"]}');
      expect(parseDetail(detailJson({ errors }))?.errors).toEqual([
        { path: '__proto__', messages: ['x'] },
        { path: 'constructor', messages: ['y'] },
      ]);
    });

    it.each([
      ['not an object', 'x'],
      ['no errors', { ...detailJson(), errors: undefined }],
      ['errors that is a list', detailJson({ errors: [] })],
      ['errors with a message that is a number', detailJson({ errors: { a: [1] } })],
      ['errors with a value that is a string', detailJson({ errors: { a: 'x' } })],
      ['an unknown site', detailJson({ site: 'main' })],
      ['a key that is a number', detailJson({ idempotencyKey: 5 })],
    ])('refuses %s', (_label, body) => {
      expect(parseDetail(body)).toBeNull();
    });
  });

  describe('requestRows', () => {
    const lan = {
      customer: { name: 'Jane', email: 'jane@example.test', phone: '555' },
      property: { squareFootage: '1,500-2,500', isp: 'Cox', currentIssues: ['Weak WiFi', 'Dead zones'] },
      interestedServices: ['networking', 'smart-home'],
      interestedPackage: 'foundation',
      honeypot: '',
    };

    it('puts a lan consultation in words, in the order of the form, without the customer or the honeypot', () => {
      expect(rows('lan', 'consultation', lan)).toEqual([
        'Home size: 1,500 - 2,500 sq ft',
        'Internet provider: Cox',
        'Current issues: Weak WiFi, Dead zones',
        'Services: Networking, Smart Home',
        'Package: Foundation Network ($799–$1,499)',
      ]);
    });

    it('puts a car consultation in words', () => {
      const body = {
        customer: { name: 'K', email: 'k@example.test', phone: '555' },
        vehicle: { year: 2019, make: 'Ford', model: 'F-150', trim: 'XLT' },
        interestedServices: ['car-audio', 'remote-start'],
        message: 'Two subs please',
        honeypot: '',
      };
      expect(rows('car', 'consultation', body)).toEqual(['Vehicle: 2019 Ford F-150 XLT', 'Services: Car audio, Remote start', 'Message: Two subs please']);
    });

    it('puts a booking in words, with the date and time as one row', () => {
      const body = { quoteNumber: '12345678', email: 'a@b.co', kind: 'survey', date: '2026-11-24', time: '09:00', durationMinutes: 120, phone: '555', notes: 'Side door', honeypot: '' };
      expect(rows('lan', 'booking', body)).toEqual([
        'Quote number: 12345678',
        'What for: Site Survey',
        'Requested time: Nov 24, 2026, 9:00 AM Central Time',
        'Length: 120 minutes',
        'Notes: Side door',
      ]);
      expect(rows('car', 'booking', { kind: 'car-install', date: '2026-07-04', time: '13:30' })).toEqual([
        'What for: Install',
        'Requested time: Jul 4, 2026, 1:30 PM Central Time',
      ]);
    });

    it('says a booking time that is not a real date and time as it was sent', () => {
      expect(rows('lan', 'booking', { date: '2026-02-30', time: '09:00' })).toEqual(['Requested time: 2026-02-30 09:00']);
      expect(rows('lan', 'booking', { date: '2026-11-24', time: '25:00' })).toEqual(['Requested time: 2026-11-24 25:00']);
      expect(rows('lan', 'booking', { date: '<b>x</b>', time: 'soon' })).toEqual(['Requested time: <b>x</b> soon']);
      expect(rows('lan', 'booking', { date: '2026-11-24' })).toEqual(['Requested time: 2026-11-24']);
      expect(rows('lan', 'booking', { time: '09:00' })).toEqual(['Requested time: 09:00']);
    });

    it('shows a value the contract does not list as it was sent', () => {
      expect(rows('lan', 'consultation', { interestedServices: ['hologram'], interestedPackage: 'gold', property: { squareFootage: 'huge' } })).toEqual([
        'Home size: huge',
        'Services: hologram',
        'Package: gold',
      ]);
      expect(rows('lan', 'booking', { kind: 'spa-day' })).toEqual(['What for: spa-day']);
    });

    it('never looks an option up through the prototype', () => {
      const body = { interestedServices: ['__proto__', 'constructor', 'toString'], interestedPackage: 'constructor', property: { squareFootage: '__proto__' } };
      expect(rows('lan', 'consultation', body)).toEqual(['Home size: __proto__', 'Services: __proto__, constructor, toString', 'Package: constructor']);
      expect(rows('car', 'consultation', { interestedServices: ['constructor'] })).toEqual(['Services: constructor']);
    });

    it.each([
      ['null', null],
      ['an empty list', []],
      ['a string', 'text'],
      ['a number', 42],
      ['an empty object', {}],
      ['a body of the wrong shapes', { customer: 5, property: 'x', interestedServices: 'networking', interestedPackage: 7 }],
      ['nested wrong types', { property: { squareFootage: 5, isp: ['a'], currentIssues: [1, 2] }, interestedServices: [null] }],
      ['blank values', { property: { squareFootage: ' ', isp: '' }, interestedServices: [], interestedPackage: '  ' }],
    ])('gives no row and does not throw for %s (lan consultation)', (_label, body) => {
      expect(rows('lan', 'consultation', body)).toEqual([]);
    });

    it.each([
      ['null', null],
      ['a string', 'x'],
      ['a number', 1],
      ['wrong types', { quoteNumber: 12345678, kind: [], date: 5, time: {}, durationMinutes: '120', notes: false }],
      ['a duration that is not finite', { durationMinutes: null }],
    ])('gives no row and does not throw for %s (booking)', (_label, body) => {
      expect(rows('lan', 'booking', body)).toEqual([]);
      expect(rows('car', 'booking', body)).toEqual([]);
    });

    it('gives no row for a vehicle of the wrong types, and uses what is given of a partial one', () => {
      expect(rows('car', 'consultation', { vehicle: 'Ford', message: 3 })).toEqual([]);
      expect(rows('car', 'consultation', { vehicle: { year: '2019', make: 'Ford', model: 5 } })).toEqual(['Vehicle: Ford']);
      expect(rows('car', 'consultation', { vehicle: { year: Infinity, make: ' ' } })).toEqual([]);
    });

    it('gives no row for a duration that is not a finite number', () => {
      expect(rows('lan', 'booking', { durationMinutes: Number.NaN })).toEqual([]);
      expect(rows('lan', 'booking', { durationMinutes: 1 })).toEqual(['Length: 1 minute']);
    });

    it('leaves a kind it does not know with no rows', () => {
      expect(rows('lan', 'quote', lan)).toEqual([]);
    });
  });

  describe('quoteNumberOf', () => {
    it('gives the 8-digit quote number of a booking', () => {
      expect(quoteNumberOf('booking', { quoteNumber: '12345678' })).toBe('12345678');
    });

    it.each([
      ['a consultation', 'consultation', { quoteNumber: '12345678' }],
      ['7 digits', 'booking', { quoteNumber: '1234567' }],
      ['9 digits', 'booking', { quoteNumber: '123456789' }],
      ['letters', 'booking', { quoteNumber: '1234567a' }],
      ['a line break after the digits', 'booking', { quoteNumber: '12345678\n' }],
      ['a number', 'booking', { quoteNumber: 12345678 }],
      ['a string body', 'booking', '12345678'],
      ['null', 'booking', null],
      ['no member', 'booking', {}],
    ])('gives none for %s', (_label, kind, body) => {
      expect(quoteNumberOf(kind, body)).toBeNull();
    });
  });
});
