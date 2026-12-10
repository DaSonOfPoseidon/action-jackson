import { SITE_META } from '@aj/shared';
import { ABOUT, ABOUT_META, BOOKING_FAQ, HOLDING_PAGES, HOME, HOME_FAQS, HOME_META, NOT_FOUND, PLACEHOLDER, PRICE_LIST_FAQ, WHO_FAQ } from './copy';
import { CONSULTATION, FIELDS, GET_STARTED_PAGE, MESSAGES, QUOTE, QUOTE_PAGE } from './form-copy';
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
  const forms = { GET_STARTED_PAGE, QUOTE_PAGE, FIELDS, messages, CONSULTATION, QUOTE };
  const all = { HOME, HOME_META, HOME_FAQS, ABOUT, ABOUT_META, HOLDING_PAGES, NOT_FOUND, forms };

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

  it('has a holding page for each of the three forms, each saying it is not ready', () => {
    expect(HOLDING_PAGES.map((p) => p.path)).toEqual(['quote', 'book']);
    for (const page of HOLDING_PAGES) {
      expect(page.text).toMatch(/not ready yet/);
    }
  });

  it('has no PLACEHOLDER in the words of the forms: they are written', () => {
    expect(strings(forms).filter((text) => text.includes(PLACEHOLDER))).toEqual([]);
  });

  it('says in the forms only what the API does: a number is made and we follow up, with no email, time or discount promised', () => {
    const text = strings({ CONSULTATION, QUOTE }).join(' ');
    expect(text).not.toMatch(/within|hours|days|inbox|e-?mail(ed)? (you|was|has been)|we('ll| will) email|confirmation|discount|free/i);
    expect(QUOTE.sentKeep).toMatch(/need it to book/);
    expect(QUOTE.priceOwnParts).toMatch(/always a request/);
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
