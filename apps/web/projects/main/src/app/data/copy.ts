// The main site's own words outside the hub: each page's title and description, and the About page's text. Typed constants,
// not prose in templates, so the pages and the route table (app.routes.ts) agree. The About text says only what is true
// today: where Jackson has not decided what to say, the visible PLACEHOLDER marks the gap.

export const ABOUT_META = {
  title: 'About',
  description: 'Jackson Keithley: an automation engineer in Columbia, MO, who builds apps, runs a homelab and installs home networks.',
} as const;

export const BLOG_META = {
  title: 'Blog',
  description: 'Notes from Jackson Keithley on building the Action Jackson sites and the things around them.',
} as const;

export const BLOG_LEDE = 'Notes on building these sites and what I learn along the way.';
export const BLOG_EMPTY = 'No posts yet.';

// The About page. Paragraphs are plain text; the page adds the links. The age is a fact of the day this was written
// (2026-12-03), so it is the one line to look at on a birthday.
export const ABOUT_HEADING = "Hi, I'm Jackson.";

export const ABOUT_PARAGRAPHS: readonly string[] = [
  "I'm Jackson Keithley, 22, from Columbia, MO. My degree is in Information Technology, from the University of Missouri – Columbia. PLACEHOLDER: where school stands today (graduated, or still a senior).",
  "I build Python and C-family apps for the desktop and the web. I'm an Operations Automation Engineer at Socket Fiber, where I wrote and maintain CalendarBuddy and give field technicians advanced networking, provisioning and other technical support.",
  'Action Jackson is my home networking installs business, and this site is where it sits next to my other work.',
  'Away from work I like all things technology: writing software, video games, TV, my homelab and my smart home. I live with my fiancé, Emily, and our two cats, Oliver and Mae, who are quite over my smart home experiments.',
];

export const ABOUT_PHOTO = {
  src: '/jackson.jpg',
  alt: 'Jackson Keithley, smiling, in a blue polo shirt',
  width: 450,
  height: 800,
} as const;

// The one place the About page sends a reader to another site: the resume and the work history live there, not here.
export const PORTFOLIO_LINK_TEXT = 'My resume, work history and projects are on my developer portfolio.';
