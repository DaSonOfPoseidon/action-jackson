import { type CanMatchFn, type ResolveFn, type Routes } from '@angular/router';
import { NotFound, ROUTE_DESCRIPTION, ROUTE_NOT_FOUND, SITE_META } from '@aj/shared';
import { ABOUT_META, BLOG_META } from './data/meta';
import { Hub } from './hub/hub';

// The main site's pages. The hub is a whole screen with no header or footer, so it sits outside the page frame; every other
// page of the site is inside it (frame/main-frame.ts). The frame and the pages are lazy-loaded, so the hub's own bundle holds
// none of them. "404" is a real route only so the build can prerender the not-found page (scripts/seo.mjs moves it to
// 404.html, which the edge serves with a 404); "**" shows it for any other path. The paths here must not be ones the edge
// redirects away from the main host (contracts/sites.json: /services, /get-started, /admin).
const notFound = { component: NotFound, title: 'Page not found', data: { [ROUTE_NOT_FOUND]: true } };

// /blog/:slug matches only a slug that is a post. Any other (an address typed by hand, a client-side navigation) falls through
// to the not-found route, with its noindex, and the page is never built for it. The slug is untrusted. The posts are imported
// when the route is tried, so their text is in a chunk of its own and not in the hub's.
const isPost: CanMatchFn = async (_route, segments) => (await import('./data/posts')).isPostSlug(segments[1]?.path);

const postTitle: ResolveFn<string> = async (route) => (await import('./data/posts')).postBySlug(route.paramMap.get('slug'))?.title ?? 'Post';
const postDescription: ResolveFn<string> = async (route) =>
  (await import('./data/posts')).postBySlug(route.paramMap.get('slug'))?.summary ?? BLOG_META.description;

export const routes: Routes = [
  { path: '', pathMatch: 'full', component: Hub, title: 'Home', data: { [ROUTE_DESCRIPTION]: SITE_META['main'].description } },
  {
    path: '',
    loadComponent: () => import('./frame/main-frame').then((m) => m.MainFramedPage),
    children: [
      {
        path: 'about',
        loadComponent: () => import('./pages/about').then((m) => m.About),
        title: ABOUT_META.title,
        data: { [ROUTE_DESCRIPTION]: ABOUT_META.description },
      },
      {
        path: 'blog',
        loadComponent: () => import('./pages/blog').then((m) => m.Blog),
        title: BLOG_META.title,
        data: { [ROUTE_DESCRIPTION]: BLOG_META.description },
      },
      {
        path: 'blog/:slug',
        loadComponent: () => import('./pages/post').then((m) => m.PostPage),
        canMatch: [isPost],
        title: postTitle,
        resolve: { [ROUTE_DESCRIPTION]: postDescription },
      },
      { path: '404', ...notFound },
      { path: '**', ...notFound },
    ],
  },
];
