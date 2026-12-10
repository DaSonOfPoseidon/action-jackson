import { provideHttpClient, withFetch } from '@angular/common/http';
import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { SITE_KEY } from '@aj/shared';
import { SERVICES } from '../data/services';
import { CarFrame } from './car-frame';

@Component({ imports: [CarFrame], template: '<aj-car-frame><p id="content">Hello</p></aj-car-frame>' })
class Host {}

async function render(): Promise<HTMLElement> {
  TestBed.configureTestingModule({
    providers: [provideRouter([]), provideHttpClient(withFetch()), { provide: SITE_KEY, useValue: 'car' }],
  });
  const fixture = TestBed.createComponent(Host);
  await fixture.whenStable();
  return fixture.nativeElement as HTMLElement;
}

describe('CarFrame', () => {
  it('has the skip link first, a header, the offline banner, main#main and a footer, and no strip of links to other sites', async () => {
    const root = await render();
    expect(root.querySelector('a, button, summary')!.classList.contains('skip-link')).toBe(true);
    expect(root.querySelector('header')).not.toBeNull();
    expect(root.querySelector('[role="status"]')).not.toBeNull();
    expect(root.querySelector('main#main')!.querySelector('#content')!.textContent).toBe('Hello');
    expect(root.querySelectorAll('main').length).toBe(1);
    expect(root.querySelector('footer')).not.toBeNull();
    const hrefs = [...root.querySelectorAll('a[href]')].map((a) => a.getAttribute('href') ?? '');
    expect(hrefs.filter((href) => /^https?:/.test(href))).toEqual([]);
  });

  it('names the business Action Jackson Installs in the header, with no "Car" in the name', async () => {
    const root = await render();
    const brand = root.querySelector('header a.brand')!;
    expect(brand.textContent!.replace(/\s+/g, ' ').trim()).toBe('Action Jackson Installs');
    expect(brand.getAttribute('href')).toBe('/');
  });

  it('has the primary navigation with the services menu, About, Book and Get a quote, and a mobile menu with every link', async () => {
    const root = await render();
    const desktop = root.querySelector('nav.nav-desktop')!;
    expect(desktop.querySelector('summary')!.textContent!.trim()).toBe('Services');
    const serviceLinks = [...desktop.querySelectorAll('details.services-menu a')];
    expect(serviceLinks.map((a) => [a.textContent!.trim(), a.getAttribute('href')])).toEqual(SERVICES.map((s) => [s.label, s.path]));
    for (const [text, href] of [['About', '/about'], ['Book', '/book'], ['Get a quote', '/quote']]) {
      const link = [...desktop.querySelectorAll(':scope > a')].find((a) => a.textContent!.trim() === text)!;
      expect(link.getAttribute('href'), text).toBe(href);
    }
    const mobile = [...root.querySelectorAll('nav.nav-mobile a')].map((a) => a.getAttribute('href'));
    expect(mobile).toEqual(['/', ...SERVICES.map((s) => s.path), '/about', '/book', '/get-started', '/quote']);
  });

  it('has a slim footer with the year, the placeholder service area and the links', async () => {
    const root = await render();
    const footer = root.querySelector('footer')!;
    expect(footer.textContent!.replace(/\s+/g, ' ')).toContain(`© ${new Date().getFullYear()} Action Jackson Installs. PLACEHOLDER service area.`);
    expect(footer.querySelectorAll('.ph').length).toBe(1);
    expect([...footer.querySelectorAll('nav a')].map((a) => a.getAttribute('href'))).toEqual([...SERVICES.map((s) => s.path), '/about', '/get-started']);
  });
});
