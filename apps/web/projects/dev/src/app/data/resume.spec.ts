import { RESUME, buildTimeline, currentRole, formatMonth, graduating, homeSkills, yearRange, type Resume } from './resume';

describe('resume', () => {
  it('formats a year and month as words, and passes "Present" through', () => {
    expect(formatMonth('2026-12')).toBe('December 2026');
    expect(formatMonth('2024-06')).toBe('June 2024');
    expect(formatMonth('Present')).toBe('Present');
  });

  it('writes a range as years: one year when both ends are in it, "to Present" for a role that goes on', () => {
    expect(yearRange('2026-02', 'Present')).toBe('2026 to Present');
    expect(yearRange('2024-06', '2025-07')).toBe('2024 to 2025');
    expect(yearRange('2023-06', '2023-12')).toBe('2023');
  });

  it('finds the current role: the newest role of the employer that has no end date', () => {
    expect(currentRole()).toEqual({ title: 'Operations Automation Engineer', company: 'Socket Fiber', location: 'Columbia, MO' });
  });

  it('finds the degree that is still going on, the one with the latest end date', () => {
    expect(graduating()).toEqual({
      degree: 'Bachelor of Science',
      field: 'Information Technology',
      institution: 'University of Missouri',
      endDate: '2026-12',
    });
  });

  it('has the skill categories, and leaves the non-technical one off the home page', () => {
    expect(RESUME.skills.map((s) => s.category)).toContain('Professional');
    expect(homeSkills().map((s) => s.category)).toEqual(['Languages', 'Frameworks', 'Infrastructure', 'Databases', 'Tools', 'Networking']);
  });

  it('has an email and the condensed lists the printed resume shows', () => {
    expect(RESUME.contact.email).toContain('@');
    expect(RESUME.pdfSkills?.length).toBeGreaterThan(0);
    expect(RESUME.pdfProjects?.length).toBeGreaterThan(0);
  });

  describe('the timeline', () => {
    it('lists the roles and the education entries together, newest start first', () => {
      expect(buildTimeline(RESUME).map((e) => `${e.kind}: ${e.title}`)).toEqual([
        'work: Operations Automation Engineer',
        'work: Senior Residential Dispatcher',
        'work: Technical Support Tier II',
        'work: AutoTech',
        'school: Bachelor of Science in Information Technology',
        'work: Consultation Agent',
        'school: Associate of Science in Computer Science',
      ]);
    });

    it('writes the place and the years of an entry', () => {
      const [first] = buildTimeline(RESUME);
      expect(first).toMatchObject({ place: 'Socket Fiber', years: '2026 to Present' });
    });

    it('renders no life event when there are none, and supports them when there are', () => {
      expect(RESUME.lifeEvents).toEqual([]);
      expect(buildTimeline(RESUME).some((e) => e.kind === 'life')).toBe(false);
      const withEvent: Resume = { ...RESUME, lifeEvents: [{ title: 'Moved to Columbia', date: '2024-05', icon: 'home', description: 'New town.' }] };
      const entries = buildTimeline(withEvent);
      expect(entries.find((e) => e.kind === 'life')).toMatchObject({ title: 'Moved to Columbia', years: '2024', note: 'New town.' });
      expect(entries.length).toBe(buildTimeline(RESUME).length + 1);
    });

    it('copes with a resume that has no lifeEvents field and an education entry with no description', () => {
      const bare: Resume = { ...RESUME, lifeEvents: undefined, education: [{ institution: 'A', degree: 'B', field: 'C', startDate: '2020-01', endDate: '2021-01' }] };
      const school = buildTimeline(bare).find((e) => e.kind === 'school');
      expect(school).toMatchObject({ title: 'B in C', place: 'A', years: '2020 to 2021' });
      expect(school?.note).toBeUndefined();
    });
  });
});
