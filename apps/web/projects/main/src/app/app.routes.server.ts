import { PrerenderFallback, RenderMode, type ServerRoute } from '@angular/ssr';

// Every route is prerendered at build time. Nothing renders on a request. /blog/:slug is prerendered once for each post of
// posts.generated.json (the same file the pages read), and for no other slug: a path without a file gets the edge's 404.html.
export const serverRoutes: ServerRoute[] = [
  {
    path: 'blog/:slug',
    renderMode: RenderMode.Prerender,
    fallback: PrerenderFallback.None,
    getPrerenderParams: async () => (await import('./data/posts')).POSTS.map((post) => ({ slug: post.slug })),
  },
  { path: '**', renderMode: RenderMode.Prerender },
];
