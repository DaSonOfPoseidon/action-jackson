import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { type Project, PROJECTS } from '../data/projects';
import { ProjectDetail } from './project-detail';

const base: Project = {
  slug: 'x',
  title: 'Xylophone',
  tagline: 'Plays notes',
  description: 'It plays notes.',
  stack: ['C#', 'WPF'],
  features: ['First feature', 'Second feature'],
  links: { github: 'https://github.com/o/x' },
  tags: ['personal'],
  highlighted: false,
};

async function render(project: Project): Promise<HTMLElement> {
  TestBed.configureTestingModule({ providers: [provideRouter([])] });
  const fixture = TestBed.createComponent(ProjectDetail);
  fixture.componentRef.setInput('project', project);
  await fixture.whenStable();
  return fixture.nativeElement as HTMLElement;
}

const hrefs = (root: HTMLElement): string[] => [...root.querySelectorAll('a')].map((a) => a.getAttribute('href') ?? '');

describe('ProjectDetail', () => {
  it('has the title as the one h1, the tagline, the kind and access words, the description, the features and the stack', async () => {
    const root = await render(base);
    expect([...root.querySelectorAll('h1')].map((h) => h.textContent)).toEqual(['Xylophone']);
    const text = root.textContent!.replace(/\s+/g, ' ');
    for (const expected of ['Plays notes', 'Personal', 'Source on GitHub', 'It plays notes.', 'First feature', 'Second feature', 'C#, WPF']) {
      expect(text, expected).toContain(expected);
    }
    expect(root.querySelectorAll('ul.plain li')).toHaveLength(2);
  });

  it('links to the GitHub source and back to all projects, and to no live site when there is none', async () => {
    const root = await render(base);
    expect(hrefs(root)).toEqual(['https://github.com/o/x', '/projects']);
    expect(root.textContent).not.toContain('live site');
  });

  it('links the live site when there is one, before the source', async () => {
    const root = await render({ ...base, links: { github: 'https://github.com/o/x', live: 'https://x.example' } });
    expect(hrefs(root)).toEqual(['https://x.example', 'https://github.com/o/x', '/projects']);
    expect(root.textContent).toContain('Live site and source');
  });

  it('has no GitHub link at all for a private project, whatever its data holds', async () => {
    const root = await render({ ...base, isPrivate: true });
    expect(hrefs(root)).toEqual(['/projects']);
    expect(root.textContent).toContain('Private code');
    expect(root.innerHTML).not.toContain('github.com');
  });

  it('draws no list and no heading for empty features or an empty stack', async () => {
    const root = await render({ ...base, features: [], stack: [] });
    expect(root.querySelector('ul')).toBeNull();
    expect(root.textContent).not.toContain('What it does');
    expect(root.textContent).not.toContain('Built with');
  });

  it('has no GitHub link on any private project of the data', async () => {
    for (const project of PROJECTS.filter((p) => p.isPrivate)) {
      const root = await render(project);
      expect(root.innerHTML, project.slug).not.toContain('github.com');
      TestBed.resetTestingModule();
    }
  });
});
