// The portfolio's own words: the intro sentence, each page's title and description, and the about page's bio. Typed
// constants, not prose in templates, so the pages and the route table (app.routes.ts) agree.

export const INTRO = "I build web and desktop apps, data pipelines and self-hosted infrastructure, mostly to take repetitive work off people's hands.";

export const HOME_META = {
  title: 'Home',
  description:
    "Jackson Keithley's developer portfolio: web and desktop apps, data pipelines and self-hosted infrastructure, with his projects, skills and resume.",
} as const;

export const PROJECTS_META = {
  title: 'Projects',
  description: 'Every project Jackson Keithley has built, grouped by where it came from: work, personal projects, his homelab and coursework.',
} as const;

export const ABOUT_META = {
  title: 'About',
  description: 'Full-stack developer and automation engineer based in Columbia, MO. Building web apps, infrastructure tools, and home networking solutions.',
} as const;

export const RESUME_META = {
  title: 'Resume',
  description:
    "Jackson Keithley's resume: operations automation engineer at Socket Fiber, a B.S. in Information Technology from the University of Missouri, skills and certifications.",
} as const;

// The projects page's one sentence under its heading.
export const PROJECTS_LEDE = 'Grouped by where they came from. Each project has a page of its own.';

// The about page's bio, in first person: the original about page's, with the same facts. Paragraphs, in order.
export const ABOUT_BIO: readonly string[] = [
  "Hello! My name is Jackson. I'm a senior in Information Technology at Mizzou. I have experience building and deploying Python and C family applications, both desktop and web.",
  'I currently work for Socket Fiber, where I wrote and maintain CalendarBuddy. I also provide advanced networking, provisioning, and other technical support to field technicians as needed.',
  'In my free time, I enjoy all things technology: writing software, playing video games, watching TV, building my homelab, and kitting out my “smart” home. I live with my fiancée, Emily, and our two children (cats), Oliver and Mae, who, quite frankly, are over my smart home shenanigans.',
];

// The resume as a download: the PDF is made by scripts/resume-pdf.sh from the resume page and committed
// (projects/dev/public/resume.pdf), and the build copies it to the site's root.
export const RESUME_PDF = {
  href: '/resume.pdf',
  download: 'Jackson_Keithley_Resume.pdf',
  label: 'Download resume (PDF)',
} as const;
