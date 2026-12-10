import { DOCUMENT } from '@angular/common';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, provideRouter } from '@angular/router';
import { SERVICES } from '../data/services';
import { ServicePage } from './service-page';

async function render(value: unknown): Promise<HTMLElement> {
  TestBed.configureTestingModule({
    providers: [provideRouter([]), { provide: ActivatedRoute, useValue: { snapshot: { data: { serviceValue: value } } } }],
  });
  const fixture = TestBed.createComponent(ServicePage);
  await fixture.whenStable();
  return fixture.nativeElement as HTMLElement;
}

describe('ServicePage', () => {
  for (const service of SERVICES) {
    it(`shows ${service.value}: the contract label as the h1, what it covers, a ballpark placeholder and the other three services`, async () => {
      const root = await render(service.value);
      expect(root.querySelector('h1')!.textContent).toBe(service.label);
      expect([...root.querySelectorAll('ul.covers li')].map((li) => li.textContent)).toEqual([...service.includes]);
      expect(root.querySelector('.price-line .ph')!.textContent).toBe('PLACEHOLDER');
      expect(root.querySelectorAll('details.faq-item').length).toBe(service.faqs.length);
      const others = [...root.querySelectorAll('ul.others a')].map((a) => a.getAttribute('href'));
      expect(others).toEqual(SERVICES.filter((s) => s.value !== service.value).map((s) => s.path));
    });
  }

  it('writes the Service, breadcrumb and FAQ blocks into <head>', async () => {
    await render('security');
    const doc = TestBed.inject(DOCUMENT);
    const types = [...doc.head.querySelectorAll('script[type="application/ld+json"]')].map((s) => JSON.parse(s.textContent!)['@type']);
    expect(types.sort()).toEqual(['BreadcrumbList', 'FAQPage', 'Service']);
  });

  it('refuses a route whose service is not one of the contract', async () => {
    await expect(render('networking')).rejects.toThrow(/serviceValue/);
  });
});
