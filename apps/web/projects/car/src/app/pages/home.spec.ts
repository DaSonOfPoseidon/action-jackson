import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { SERVICES } from '../data/services';
import { Home } from './home';

async function render(): Promise<HTMLElement> {
  TestBed.configureTestingModule({ providers: [provideRouter([])] });
  const fixture = TestBed.createComponent(Home);
  await fixture.whenStable();
  return fixture.nativeElement as HTMLElement;
}

describe('Home', () => {
  it('has the one h1, the dial and, for a narrow screen, the same four service links as a list', async () => {
    const root = await render();
    expect(root.querySelectorAll('h1').length).toBe(1);
    expect(root.querySelector('h1')!.textContent).toBe('Make the drive yours.');
    expect(root.querySelector('svg.dial')).not.toBeNull();
    const list = [...root.querySelectorAll('ul.dial-list a')];
    expect(list.map((a) => [a.textContent!.trim(), a.getAttribute('href')])).toEqual(SERVICES.map((s) => [s.label, s.path]));
  });

  it('lists the services as disclosures with the first one open, each with a ballpark placeholder, and the questions', async () => {
    const root = await render();
    const jobs = [...root.querySelectorAll('details.job')] as HTMLDetailsElement[];
    expect(jobs.map((j) => j.querySelector('.job-name')!.textContent)).toEqual(SERVICES.map((s) => s.label));
    expect(jobs.map((j) => j.hasAttribute('open'))).toEqual([true, false, false, false]);
    for (const job of jobs) {
      expect(job.querySelector('.job-price .ph')!.textContent).toBe('PLACEHOLDER');
      // A narrow screen hides the row's price, so the opened panel carries it too.
      expect(job.querySelector('.job-more .job-price-inline .ph')!.textContent).toBe('PLACEHOLDER');
    }
    expect(root.querySelectorAll('details.faq-item').length).toBe(4);
  });

  it('says a quote is a request unless it is priced at once, and promises no email or time', async () => {
    const root = await render();
    const text = root.textContent!.replace(/\s+/g, ' ');
    expect(text).toContain('Priced at once');
    expect(text).toContain('A request');
    expect(text).not.toMatch(/within \d+|24 hours|inbox|we will email/i);
    // Every link stays on the site.
    const hrefs = [...root.querySelectorAll('a[href]')].map((a) => a.getAttribute('href') ?? '');
    expect(hrefs.every((href) => href.startsWith('/'))).toBe(true);
  });
});
