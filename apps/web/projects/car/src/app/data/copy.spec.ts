import { ABOUT, ABOUT_META, HOLDING_PAGES, HOME, HOME_FAQS, HOME_META, NOT_FOUND, PLACEHOLDER } from './copy';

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
  const all = { HOME, HOME_META, HOME_FAQS, ABOUT, ABOUT_META, HOLDING_PAGES, NOT_FOUND };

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
    expect(HOLDING_PAGES.map((p) => p.path)).toEqual(['get-started', 'quote', 'book']);
    for (const page of HOLDING_PAGES) {
      expect(page.text).toMatch(/not ready yet/);
    }
  });

  it('promises no email, no reply time and no free service, and says a quote is a request unless priced at once', () => {
    const text = strings(all).join(' ');
    expect(text).not.toMatch(/within \d+|24 hours|check your inbox|we will email|free (consultation|quote)|no obligation|volume discount/i);
    expect(HOME.request.text).toMatch(/request/);
    expect(HOME.pricedAtOnce.text).toMatch(/price list/);
    expect(HOME.pricedAtOnce.text).toMatch(/we supply the parts/);
  });
});
