import { SITE_META } from '@aj/shared';
import { ABOUT, ABOUT_META, BOOKING_FAQ, HOME, HOME_FAQS, HOME_META, NOT_FOUND, PLACEHOLDER, PRICE_LIST_FAQ, WHO_FAQ } from './copy';
import { BOOKING, BOOKING_QUEUED } from './booking-copy';
import { BOOK_PAGE, CONSULTATION, FIELDS, GET_STARTED_PAGE, MESSAGES, QUEUED, QUOTE, QUOTE_PAGE } from './form-copy';
import { BOOKING_KINDS } from './options';
import { SERVICES } from './services';
import { breadcrumbList, faqPage, localBusiness, serviceSchema } from './structured-data';

function strings(value: unknown): string[] {
  if (typeof value === 'string') {
    return [value];
  }
  if (Array.isArray(value)) {
    return value.flatMap(strings);
  }
  if (value && typeof value === 'object') {
    return Object.values(value).flatMap(strings);
  }
  return [];
}

describe('the car copy', () => {
  // The functions of MESSAGES are called with sample numbers, so their words are read too.
  const messages = { ...MESSAGES, year: MESSAGES.year(1950, 2027), length: MESSAGES.length(40), contact: MESSAGES.contact('us@example.test') };
  // The booking form's functions are called with sample values too.
  const booking = {
    ...BOOKING,
    length: BOOKING.length('3 hours'),
    timesLegend: BOOKING.timesLegend('Mon, Nov 30'),
    snapshotNote: [BOOKING.snapshotNote(null), BOOKING.snapshotNote('Monday, November 23, 2026 at 12:00 PM Central Time')],
  };
  const quote = { ...QUOTE, snapshotNote: [QUOTE.snapshotNote(null), QUOTE.snapshotNote('Monday, November 23, 2026 at 12:00 PM Central Time')] };
  // The words for a request the edge queued, called with sample values: with a kind and a time, with neither.
  const queued = {
    ...QUEUED,
    booking: [
      BOOKING_QUEUED.title,
      BOOKING_QUEUED.received('Consultation, Monday, November 23, 2026, 9:00 AM Central Time'),
      BOOKING_QUEUED.received(''),
      BOOKING_QUEUED.notConfirmed(true),
      BOOKING_QUEUED.notConfirmed(false),
    ],
  };
  const forms = { GET_STARTED_PAGE, QUOTE_PAGE, BOOK_PAGE, FIELDS, messages, CONSULTATION, QUOTE: quote, booking, queued };
  const all = { HOME, HOME_META, HOME_FAQS, ABOUT, ABOUT_META, NOT_FOUND, forms };

  it('has no empty string', () => {
    for (const text of strings(all)) {
      expect(text.trim()).not.toBe('');
    }
  });

  it('marks what Jackson has not written with the visible word PLACEHOLDER', () => {
    expect(PLACEHOLDER).toBe('PLACEHOLDER');
    expect(HOME.lede).toContain(PLACEHOLDER);
    expect(ABOUT.paragraphs.every((p) => p.includes(PLACEHOLDER))).toBe(true);
    expect(HOME_FAQS.some((faq) => faq.answer.includes(PLACEHOLDER))).toBe(true);
  });

  it('has no holding page left: every form page has its form, so no copy says a page is not ready', () => {
    expect(strings(all).join(' ')).not.toMatch(/not ready yet|later update/i);
  });

  it('has no PLACEHOLDER in the words of the forms: they are written', () => {
    expect(strings(forms).filter((text) => text.includes(PLACEHOLDER))).toEqual([]);
  });

  it('says in the forms only what the API does: a number is made and we follow up, with no email, time or discount promised', () => {
    const text = strings({ CONSULTATION, QUOTE: quote }).join(' ');
    expect(text).not.toMatch(/within|hours|days|inbox|e-?mail(ed)? (you|was|has been)|we('ll| will) email|confirmation|discount|free/i);
    expect(QUOTE.book).toBe('Book an appointment');
    expect(QUOTE.sentKeep).toMatch(/need it to book/);
    expect(QUOTE.priceOwnParts).toMatch(/always a request/);
  });

  // An answer the edge wrote from its snapshot says it is from the last update, and when, in Central Time. It promises nothing else: no
  // saved request, no queue, no email (the edge refuses a quote or a booking while the PC is down).
  it('says of a snapshot answer only that it is from the last update, with the time when there is one', () => {
    expect(QUOTE.snapshotNote('Monday, November 23, 2026 at 12:00 PM Central Time')).toBe(
      "This answer is from our last update, Monday, November 23, 2026 at 12:00 PM Central Time, because our booking system wasn't answering when we checked.",
    );
    expect(QUOTE.snapshotNote(null)).toBe("This answer is from our last update because our booking system wasn't answering when we checked.");
    expect(BOOKING.snapshotNote('Monday, November 23, 2026 at 12:00 PM Central Time')).toBe(
      "These open times are from our last update, Monday, November 23, 2026 at 12:00 PM Central Time, because our booking system wasn't answering when we checked.",
    );
    expect(BOOKING.snapshotNote(null)).toBe("These open times are from our last update because our booking system wasn't answering when we checked.");
  });

  // The booking copy says "hours" (a consultation is one hour, an install's length is the API's), but promises no email, reminder or time.
  it('says in the booking form only what the API does: no email, reminder, confirmation or time promised', () => {
    const text = strings(booking).join(' ');
    expect(text).not.toMatch(/within|\d+ days|inbox|remind|e-?mail(ed)? (you|was|has been)|we('ll| will) (email|contact|call|text)|confirmation|discount|free/i);
    expect(booking.length).toBe('This install takes about 3 hours.');
  });

  // The queued words are the one place the copy promises an email, and only for when the booking system is back. They never say a time is booked
  // or confirmed, and they keep the request apart from a booking: no number, no reference.
  it('says of a queued request that it is received, not booked or confirmed, and promises an email only for when the system is back', () => {
    expect(QUEUED.consultation).toBe("We have your request. Our booking system isn't answering right now, so we'll email you once it's back.");
    expect(BOOKING_QUEUED.title).toBe('Request received');
    expect(BOOKING_QUEUED.received('Consultation, Monday, November 23, 2026, 9:00 AM Central Time')).toBe(
      'We have your booking request for Consultation, Monday, November 23, 2026, 9:00 AM Central Time.',
    );
    expect(BOOKING_QUEUED.received('')).toBe('We have your booking request.');
    expect(BOOKING_QUEUED.notConfirmed(true)).toBe(
      "This time isn't confirmed yet: our booking system isn't answering right now. We'll email you once it's back, to confirm it or to find another time.",
    );
    expect(BOOKING_QUEUED.notConfirmed(false)).toMatch(/^It isn't confirmed yet: /);
    const text = strings(queued).join(' ').replace(/isn't confirmed yet/g, '').replace(/to confirm it/g, '');
    expect(text).not.toMatch(/book(ed)?\b|confirm|reference|number/i);
  });

  it('has the labels of the error summary of the booking form in its copy', () => {
    expect([BOOKING.kindLabel, BOOKING.dayLabel, BOOKING.timeLabel]).toEqual(['Appointment type', 'Day', 'Time']);
  });

  it('has a line for every kind of booking in the contract, and none for another', () => {
    expect(Object.keys(BOOKING.kindText).sort()).toEqual(BOOKING_KINDS.map((kind) => kind.value).sort());
  });

  it('promises no email, no reply time and no free service, and says a quote is a request unless priced at once', () => {
    const text = strings(all).join(' ');
    expect(text).not.toMatch(/within \d+|24 hours|check your inbox|we will email|free (consultation|quote)|no obligation|volume discount/i);
    expect(HOME.request.text).toMatch(/request/);
    expect(HOME.pricedAtOnce.text).toMatch(/price list/);
    expect(HOME.pricedAtOnce.text).toMatch(/we supply the parts/);
    // The API prices only when every chosen service has an entry for the vehicle, so no copy may say the vehicle alone is enough.
    expect(HOME.pricedAtOnce.text).toMatch(/every service/);
    expect(PRICE_LIST_FAQ.answer).toMatch(/every service/);
    expect(ABOUT.quoteLine).toMatch(/every service/);
  });

  // The site speaks as the business ("we", "our"), and the brand is always the full "Action Jackson Installs".
  it('never names Jackson on its own: every "Jackson" is part of "Action Jackson Installs"', () => {
    const everything = {
      all,
      PRICE_LIST_FAQ,
      WHO_FAQ,
      BOOKING_FAQ,
      services: SERVICES,
      siteMeta: SITE_META.car,
      structured: [localBusiness(), ...SERVICES.flatMap((s) => [serviceSchema(s), breadcrumbList(s), faqPage(s.faqs)]), faqPage(HOME_FAQS)],
    };
    const texts = strings(everything);
    expect(texts.length).toBeGreaterThan(50);
    for (const text of texts) {
      // The site's own web addresses (actionjacksoninstalls.com) are not text a visitor reads as a name.
      expect(text.replace(/https?:\/\/\S+/g, '').replaceAll('Action Jackson Installs', ''), text).not.toMatch(/jackson/i);
    }
    expect(strings(everything).join(' ')).not.toMatch(/\b(he|his|him)\b/i);
  });
});
