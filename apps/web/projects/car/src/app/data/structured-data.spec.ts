import { serializeJsonLd } from '@aj/shared';
import { SERVICES } from './services';
import { breadcrumbList, faqPage, localBusiness, serviceSchema } from './structured-data';

describe('the car structured data', () => {
  it('names the business at the site\'s canonical address and lists the contract\'s services', () => {
    const business = localBusiness();
    expect(business['@type']).toBe('LocalBusiness');
    expect(business['name']).toBe('Action Jackson Installs');
    expect(business['url']).toBe('https://car.actionjacksoninstalls.com/');
    expect(business['serviceType']).toEqual(SERVICES.map((s) => s.label));
  });

  it('gives each service a Service block and breadcrumbs at its canonical address', () => {
    for (const service of SERVICES) {
      expect(serviceSchema(service)['url']).toBe(`https://car.actionjacksoninstalls.com${service.path}`);
      const crumbs = breadcrumbList(service)['itemListElement'] as { item?: string }[];
      expect(crumbs.at(-1)?.item).toBe(`https://car.actionjacksoninstalls.com${service.path}`);
      // Google needs an item address on every crumb but the last, so a crumb with no page of its own is left out.
      expect(crumbs.every((crumb) => typeof crumb.item === 'string')).toBe(true);
    }
  });

  it('has a question for each FAQ, and reads back the same through the serializer', () => {
    const page = faqPage(SERVICES[0].faqs);
    expect((page['mainEntity'] as unknown[]).length).toBe(SERVICES[0].faqs.length);
    expect(JSON.parse(serializeJsonLd(page))).toEqual(page);
  });
});
