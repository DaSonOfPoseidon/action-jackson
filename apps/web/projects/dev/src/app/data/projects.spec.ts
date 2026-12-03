import { KIND_ORDER, PROJECTS, accessWord, githubUrl, groupedByKind, highlighted, kindWord, liveUrl, others, projectBySlug, type Project } from './projects';

const project = (over: Partial<Project>): Project => ({
  slug: 'x',
  title: 'X',
  tagline: 't',
  description: 'd',
  stack: [],
  features: [],
  links: { github: 'https://github.com/o/x' },
  tags: ['personal'],
  highlighted: false,
  ...over,
});

describe('projects', () => {
  it('has the 14 projects, each with a unique slug', () => {
    expect(PROJECTS).toHaveLength(14);
    expect(new Set(PROJECTS.map((p) => p.slug)).size).toBe(14);
  });

  it('gives every project exactly one kind word, from its tags', () => {
    const kinds = Object.fromEntries(PROJECTS.map((p) => [p.slug, kindWord(p)]));
    expect(kinds).toEqual({
      jobscraper: 'Built at work',
      terptracker: 'Personal',
      'action-jackson-installs': 'Built at work',
      'cloudflare-tunnel-manager': 'Homelab',
      'repo-manager': 'Homelab',
      'developer-portfolio': 'Personal',
      calendarbuddy: 'Built at work',
      assigner: 'Built at work',
      browseshield: 'Coursework',
      maybemap: 'Built at work',
      pokedex: 'Coursework',
      'debt-calculator': 'Coursework',
      obdcracker: 'Personal',
      techavailfeed: 'Built at work',
    });
    for (const p of PROJECTS) {
      expect(KIND_ORDER).toContain(kindWord(p));
    }
  });

  it('refuses a project with no kind tag or with two', () => {
    expect(() => kindWord(project({ tags: ['web'] }))).toThrow(/exactly one kind/);
    expect(() => kindWord(project({ tags: ['personal', 'school'] }))).toThrow(/exactly one kind/);
  });

  it('says "Private code" for a private project and gives it no GitHub link at all', () => {
    const jobscraper = projectBySlug('jobscraper')!;
    expect(accessWord(jobscraper)).toBe('Private code');
    expect(githubUrl(jobscraper)).toBeUndefined();
    // Even a private project that has a live site has no GitHub link.
    const both = project({ isPrivate: true, links: { github: 'https://github.com/o/x', live: 'https://x.example' } });
    expect(accessWord(both)).toBe('Private code');
    expect(githubUrl(both)).toBeUndefined();
    expect(liveUrl(both)).toBe('https://x.example');
  });

  it('says "Live site and source" with a live link and "Source on GitHub" without one', () => {
    expect(accessWord(projectBySlug('terptracker')!)).toBe('Live site and source');
    expect(githubUrl(projectBySlug('terptracker')!)).toBe('https://github.com/DaSonOfPoseidon/TerpTracker');
    expect(accessWord(projectBySlug('pokedex')!)).toBe('Source on GitHub');
    expect(liveUrl(projectBySlug('pokedex')!)).toBeUndefined();
  });

  it('keeps no GitHub link for any private project', () => {
    for (const p of PROJECTS.filter((x) => x.isPrivate)) {
      expect(githubUrl(p), p.slug).toBeUndefined();
    }
    expect(PROJECTS.filter((p) => p.isPrivate).map((p) => p.slug)).toEqual(['calendarbuddy', 'jobscraper', 'assigner']);
  });

  it('has the 4 featured projects in the order Jackson chose, and the other 10 after them in file order', () => {
    expect(highlighted().map((p) => p.slug)).toEqual(['browseshield', 'calendarbuddy', 'obdcracker', 'techavailfeed']);
    expect(others().map((p) => p.slug)).toEqual([
      'jobscraper',
      'terptracker',
      'action-jackson-installs',
      'cloudflare-tunnel-manager',
      'repo-manager',
      'developer-portfolio',
      'assigner',
      'maybemap',
      'pokedex',
      'debt-calculator',
    ]);
  });

  it('has the two newer projects, with public code, written from their READMEs', () => {
    for (const slug of ['obdcracker', 'techavailfeed']) {
      const p = projectBySlug(slug)!;
      expect(p.isPrivate, slug).toBeUndefined();
      expect(githubUrl(p), slug).toBe(`https://github.com/DaSonOfPoseidon/${p.title}`);
      expect(accessWord(p), slug).toBe('Source on GitHub');
      expect(p.features, slug).toHaveLength(5);
      expect(p.stack.length, slug).toBeGreaterThan(0);
    }
  });

  it('finds a project by slug, and nothing for an unknown or missing one', () => {
    expect(projectBySlug('maybemap')?.title).toBe('MaybeMap');
    expect(projectBySlug('nope')).toBeUndefined();
    expect(projectBySlug('')).toBeUndefined();
    expect(projectBySlug(undefined)).toBeUndefined();
    // Not an object-key lookup: a prototype name is not a project.
    expect(projectBySlug('constructor')).toBeUndefined();
    expect(projectBySlug('__proto__')).toBeUndefined();
  });

  it('groups by kind in the order Built at work, Personal, Homelab, Coursework, keeping file order inside a group', () => {
    const groups = groupedByKind();
    expect(groups.map((g) => g.kind)).toEqual(['Built at work', 'Personal', 'Homelab', 'Coursework']);
    expect(groups.map((g) => g.projects.map((p) => p.slug))).toEqual([
      ['calendarbuddy', 'techavailfeed', 'jobscraper', 'action-jackson-installs', 'assigner', 'maybemap'],
      ['obdcracker', 'terptracker', 'developer-portfolio'],
      ['cloudflare-tunnel-manager', 'repo-manager'],
      ['browseshield', 'pokedex', 'debt-calculator'],
    ]);
    expect(groups.flatMap((g) => g.projects)).toHaveLength(14);
  });

  it('leaves a group with no project out', () => {
    expect(groupedByKind([project({ tags: ['school'] })]).map((g) => g.kind)).toEqual(['Coursework']);
  });
});
