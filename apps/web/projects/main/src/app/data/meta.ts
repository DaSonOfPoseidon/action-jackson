// The title and description of each lazy page of the main site. They are the route table's (app.routes.ts), so they live apart from
// copy.ts, which holds the pages' text: importing that module from the route table would put the About text in the hub's own bundle
// (scripts/build-output.dist-test.mjs checks the hub's scripts hold none of it).

export const ABOUT_META = {
  title: 'About',
  description: 'Jackson Keithley: an automation engineer in Columbia, MO, who builds apps, runs a homelab and installs home networks.',
} as const;

export const BLOG_META = {
  title: 'Blog',
  description: 'Notes from Jackson Keithley on building the Action Jackson sites and the things around them.',
} as const;
