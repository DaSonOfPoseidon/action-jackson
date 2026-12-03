import { type Routes } from '@angular/router';
import { NotFound, ROUTE_DESCRIPTION, ROUTE_NOT_FOUND, SITE_META } from '@aj/shared';
import { ABOUT_META } from './data/copy';
import { Hub } from './hub/hub';

// The main site's pages. The hub is a whole screen with no header or footer, so it sits outside the page frame; every other
// page of the site is inside it (frame/main-frame.ts). The frame and the pages are lazy-loaded, so the hub's own bundle holds
// none of them. "404" is a real route only so the build can prerender the not-found page (scripts/seo.mjs moves it to
// 404.html, which the edge serves with a 404); "**" shows it for any other path. The paths here must not be ones the edge
// redirects away from the main host (contracts/sites.json: /services, /get-started, /admin).
const notFound = { component: NotFound, title: 'Page not found', data: { [ROUTE_NOT_FOUND]: true } };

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
      { path: '404', ...notFound },
      { path: '**', ...notFound },
    ],
  },
];
