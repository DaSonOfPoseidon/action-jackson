import { type Routes } from '@angular/router';
import { ROUTE_DESCRIPTION, ROUTE_NOT_FOUND } from '@aj/shared';
import { ABOUT_META, HOME_META } from './data/copy';
import { BOOK_PAGE, GET_STARTED_PAGE, QUOTE_PAGE } from './data/form-copy';
import { SERVICES } from './data/services';
import { About } from './pages/about';
import { Home } from './pages/home';
import { NotFoundPage } from './pages/not-found';

// The car pages. "404" is a real route only so the build can prerender the not-found page (scripts/seo.mjs moves it to 404.html,
// which the edge serves with a 404); "**" shows it for any other path. Every route is prerendered (app.routes.server.ts), so
// they are all in the sitemap.
const notFound = { component: NotFoundPage, title: 'Page not found', data: { [ROUTE_NOT_FOUND]: true } };

export const routes: Routes = [
  { path: '', component: Home, title: 'Home', data: { [ROUTE_DESCRIPTION]: HOME_META.description } },
  { path: 'about', component: About, title: ABOUT_META.title, data: { [ROUTE_DESCRIPTION]: ABOUT_META.description } },
  // The service pages share one component and carry their service's value, so they are loaded only when one is opened (the
  // prerendered page has it already; the other pages do not carry it). The path is the contract's service value.
  ...SERVICES.map((service) => ({
    path: service.path.slice(1),
    loadComponent: () => import('./pages/service-page').then((m) => m.ServicePage),
    title: service.label,
    data: { [ROUTE_DESCRIPTION]: service.seoDescription, serviceValue: service.value },
  })),
  // The form pages (get-started, quote and book) are lazy, like the service pages: the prerendered page has its form already, and no other page carries it.
  {
    path: 'get-started',
    loadComponent: () => import('./pages/get-started').then((m) => m.GetStarted),
    title: GET_STARTED_PAGE.title,
    data: { [ROUTE_DESCRIPTION]: GET_STARTED_PAGE.description },
  },
  {
    path: 'quote',
    loadComponent: () => import('./pages/quote').then((m) => m.Quote),
    title: QUOTE_PAGE.title,
    data: { [ROUTE_DESCRIPTION]: QUOTE_PAGE.description },
  },
  {
    path: 'book',
    loadComponent: () => import('./pages/book').then((m) => m.Book),
    title: BOOK_PAGE.title,
    data: { [ROUTE_DESCRIPTION]: BOOK_PAGE.description },
  },
  { path: '404', ...notFound },
  { path: '**', ...notFound },
];
