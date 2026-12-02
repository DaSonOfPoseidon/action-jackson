import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { PROJECTS } from '../data/projects';
import { Home } from './home';

async function render(): Promise<HTMLElement> {
  TestBed.configureTestingModule({ providers: [provideRouter([])] });
  const fixture = TestBed.createComponent(Home);
  await fixture.whenStable();
  return fixture.nativeElement as HTMLElement;
}

describe('Home', () => {
  it('has the name as the one h1, in two lines', async () => {
    const root = await render();
    expect([...root.querySelectorAll('h1')].map((h) => h.textContent!.replace(/\s+/g, ' ').trim())).toEqual(['Jackson Keithley']);
    expect(root.querySelector('h1 span')!.textContent).toBe('Keithley');
  });

  it('shows only the 4 highlighted projects, alternating, and no index of the others', async () => {
    const root = await render();
    const titles = [...root.querySelectorAll('article.feat h3')].map((h) => h.textContent);
    expect(titles).toEqual(['JobScraper', 'TerpTracker', 'Action Jackson Installs', 'CalendarBuddy']);
    expect([...root.querySelectorAll('article.feat')].map((a) => a.classList.contains('flip'))).toEqual([false, true, false, true]);
    expect(root.querySelector('ul.index')).toBeNull();
    expect(root.textContent).not.toContain('More projects');
    // The projects that are not highlighted have no link on the page.
    for (const project of PROJECTS.filter((p) => !p.highlighted)) {
      expect(root.querySelector(`a[href="/projects/${project.slug}"]`), project.slug).toBeNull();
    }
  });

  it('ends the selected work with a link to all the projects, the count from the data', async () => {
    const root = await render();
    const link = root.querySelector('a.more')!;
    expect(link.textContent!.trim()).toBe(`See all ${PROJECTS.length} projects`);
    expect(link.getAttribute('href')).toBe('/projects');
  });

  it('writes the two facts from the resume data', async () => {
    const text = (await render()).querySelector('.facts')!.textContent!.replace(/\s+/g, ' ');
    expect(text).toContain('Operations Automation Engineer at Socket Fiber, Columbia, Missouri.');
    expect(text).toContain('B.S. in Information Technology, University of Missouri, December 2026.');
  });
});
