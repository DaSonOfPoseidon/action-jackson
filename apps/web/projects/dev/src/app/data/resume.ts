import resumeJson from './resume.json';

// The resume, from resume.json (copied from the original site's frontend/data/resume.json, frozen and deleted in the
// last unit of #1). The same file feeds the home page, the about page, the resume page and, through
// scripts/resume-pdf.mjs, the PDF at /resume.pdf: change it, then run scripts/resume-pdf.sh.

export interface Contact {
  readonly name: string;
  readonly title: string;
  readonly email: string;
  readonly location: string;
  readonly github: string;
  readonly linkedin: string;
  readonly website: string;
}

export interface Stat {
  readonly label: string;
  readonly value: string;
}

export interface Role {
  readonly title: string;
  readonly startDate: string;
  readonly endDate: string;
  readonly location?: string;
  readonly highlights: readonly string[];
  readonly stats?: readonly Stat[];
  readonly notableProjects?: readonly string[];
}

export interface Experience {
  readonly company: string;
  readonly companyDescription?: string;
  readonly startDate: string;
  readonly endDate: string;
  readonly description: string;
  readonly tech: readonly string[];
  readonly type: 'work' | 'education';
  readonly roles: readonly Role[];
}

export interface Education {
  readonly institution: string;
  readonly degree: string;
  readonly field: string;
  readonly startDate: string;
  readonly endDate: string;
  readonly description?: string;
}

export interface SkillCategory {
  readonly category: string;
  readonly icon: string;
  readonly color: string;
  readonly skills: readonly string[];
}

export interface Certification {
  readonly name: string;
  readonly issuer: string;
}

export interface PdfSkillLine {
  readonly label: string;
  readonly items: readonly string[];
}

export interface PdfProject {
  readonly name: string;
  readonly startDate: string;
  readonly endDate: string;
  readonly highlights: readonly string[];
  readonly tech: string;
}

export interface LifeEvent {
  readonly title: string;
  readonly date: string;
  readonly icon: string;
  readonly description?: string;
}

export interface Resume {
  readonly contact: Contact;
  readonly summary: string;
  readonly experience: readonly Experience[];
  readonly education: readonly Education[];
  readonly skills: readonly SkillCategory[];
  readonly certifications: readonly Certification[];
  readonly pdfSkills?: readonly PdfSkillLine[];
  readonly pdfProjects?: readonly PdfProject[];
  readonly lifeEvents?: readonly LifeEvent[];
}

export const RESUME: Resume = resumeJson as Resume;

const MONTHS = ['January', 'February', 'March', 'April', 'May', 'June', 'July', 'August', 'September', 'October', 'November', 'December'];

// "2026-12" is "December 2026". "Present" (the data's word for no end date) and anything else that is not a year and a month are kept.
export function formatMonth(date: string): string {
  const match = /^(\d{4})-(0[1-9]|1[0-2])$/.exec(date);
  return match ? `${MONTHS[Number(match[2]) - 1]} ${match[1]}` : date;
}

const yearOf = (date: string): string => /^\d{4}/.exec(date)?.[0] ?? date;

// "2024 to 2025", "2026 to Present", and just "2023" when both ends are in one year.
export function yearRange(start: string, end: string): string {
  const from = yearOf(start);
  const to = yearOf(end);
  return from === to ? from : `${from} to ${to}`;
}

export interface CurrentRole {
  readonly title: string;
  readonly company: string;
  readonly location: string | undefined;
}

// The newest role of an employer that has no end date. Written from the data, never hard-coded.
export function currentRole(resume: Resume = RESUME): CurrentRole | undefined {
  for (const job of resume.experience) {
    const role = job.roles.find((r) => r.endDate === 'Present');
    if (role) {
      return { title: role.title, company: job.company, location: role.location };
    }
  }
  return undefined;
}

export interface Graduating {
  readonly degree: string;
  readonly field: string;
  readonly institution: string;
  readonly endDate: string;
}

// The education entry with the latest end date: the degree being finished.
export function graduating(resume: Resume = RESUME): Graduating | undefined {
  const latest = [...resume.education].sort((a, b) => b.endDate.localeCompare(a.endDate))[0];
  return latest && { degree: latest.degree, field: latest.field, institution: latest.institution, endDate: latest.endDate };
}

// The categories the home page lists: the technical ones. "Professional" (Agile, Office, Workspace) is for the about and resume pages.
export function homeSkills(resume: Resume = RESUME): readonly SkillCategory[] {
  return resume.skills.filter((skill) => skill.category !== 'Professional');
}

export interface TimelineEntry {
  readonly kind: 'work' | 'school' | 'life';
  readonly title: string;
  readonly place: string | undefined;
  readonly years: string;
  readonly note: string | undefined;
  // For sorting: the entry's start (a life event's date).
  readonly start: string;
}

// The roles of every employer, the education entries and the life events (none today), newest start first.
export function buildTimeline(resume: Resume = RESUME): readonly TimelineEntry[] {
  const entries: TimelineEntry[] = [
    ...resume.experience.flatMap((job) =>
      job.roles.map((role): TimelineEntry => ({
        kind: 'work',
        title: role.title,
        place: job.company,
        years: yearRange(role.startDate, role.endDate),
        note: undefined,
        start: role.startDate,
      })),
    ),
    ...resume.education.map((entry): TimelineEntry => ({
      kind: 'school',
      title: `${entry.degree} in ${entry.field}`,
      place: entry.institution,
      years: yearRange(entry.startDate, entry.endDate),
      note: entry.description || undefined,
      start: entry.startDate,
    })),
    ...(resume.lifeEvents ?? []).map((event): TimelineEntry => ({
      kind: 'life',
      title: event.title,
      place: undefined,
      years: yearOf(event.date),
      note: event.description,
      start: event.date,
    })),
  ];
  return entries.sort((a, b) => b.start.localeCompare(a.start));
}
