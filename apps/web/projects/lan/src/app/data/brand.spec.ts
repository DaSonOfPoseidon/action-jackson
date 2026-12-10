import { SITE_META } from '@aj/shared';
import * as about from './about';
import * as home from './home';
import { SERVICE_LINKS } from './service-links';
import { SERVICES } from './services';
import { breadcrumbList, faqPage, localBusiness } from './structured-data';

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

describe('the lan brand', () => {
  it('names the site as the full brand in its title suffix and description', () => {
    expect(SITE_META.lan.titleSuffix).toBe('Action Jackson Installs');
    expect(SITE_META.lan.description).toMatch(/^Home networking installs by Action Jackson Installs:/);
  });

  // The site speaks as the business ("we", "our"), and the brand is always the full "Action Jackson Installs".
  // The page templates keep their own inline text (home's "Why Action Jackson Installs?", about's difference band),
  // which e2e/lan.spec.ts checks by its headings.
  it('never names Jackson on its own: every "Jackson" is part of "Action Jackson Installs"', () => {
    const everything = {
      home,
      about,
      services: SERVICES,
      links: SERVICE_LINKS,
      siteMeta: SITE_META.lan,
      structured: [localBusiness(), ...SERVICE_LINKS.map(breadcrumbList), ...SERVICES.map((service) => faqPage(service))],
    };
    const texts = strings(everything);
    expect(texts.length).toBeGreaterThan(50);
    for (const text of texts) {
      // The site's own web addresses (actionjacksoninstalls.com) are not text a visitor reads as a name.
      expect(text.replace(/https?:\/\/\S+/g, '').replaceAll('Action Jackson Installs', ''), text).not.toMatch(/jackson/i);
    }
    expect(texts.join(' ')).not.toMatch(/\b(he|his|him)\b/i);
  });
});
