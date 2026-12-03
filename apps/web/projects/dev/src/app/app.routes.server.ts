import { PrerenderFallback, RenderMode, type ServerRoute } from '@angular/ssr';
import { PROJECTS } from './data/projects';

// Every route is prerendered at build time. Nothing renders on a request. /projects/:slug is prerendered once for each
// project of projects.json (the same file the pages read), and for no other slug: a path without a file gets the edge's 404.html.
export const serverRoutes: ServerRoute[] = [
  {
    path: 'projects/:slug',
    renderMode: RenderMode.Prerender,
    fallback: PrerenderFallback.None,
    getPrerenderParams: async () => PROJECTS.map((project) => ({ slug: project.slug })),
  },
  { path: '**', renderMode: RenderMode.Prerender },
];
