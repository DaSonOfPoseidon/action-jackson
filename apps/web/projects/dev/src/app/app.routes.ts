import { type CanMatchFn, type ResolveFn, type Routes } from '@angular/router';
import { ROUTE_DESCRIPTION, ROUTE_NOT_FOUND } from '@aj/shared';
import { ABOUT_META, HOME_META, PROJECTS_META, RESUME_META } from './data/copy';
import { projectBySlug } from './data/projects';
import { About } from './pages/about';
import { Home } from './pages/home';
import { NotFoundPage } from './pages/not-found';
import { ProjectPage } from './pages/project-page';
import { Projects } from './pages/projects';
import { ResumePage } from './pages/resume';

// The portfolio's pages, at the original site's paths. "404" is a real route only so the build can prerender the not-found page
// (scripts/seo.mjs moves it to 404.html, which the edge serves with a 404); "**" shows it for any other path. Every route is
// prerendered (app.routes.server.ts), so they are all in the sitemap.
const notFound = { component: NotFoundPage, title: 'Page not found', data: { [ROUTE_NOT_FOUND]: true } };

// /projects/:slug matches only a slug that is a project. Any other (an address typed by hand, a client-side navigation) falls
// through to the not-found route, with its noindex, and the page is never built for it. The slug is untrusted.
const isProject: CanMatchFn = (_route, segments) => projectBySlug(segments[1]?.path) !== undefined;

const projectTitle: ResolveFn<string> = (route) => projectBySlug(route.paramMap.get('slug'))?.title ?? 'Project';
const projectDescription: ResolveFn<string> = (route) => {
  const project = projectBySlug(route.paramMap.get('slug'));
  return project ? `${project.title}: ${project.tagline}. A project by Jackson Keithley.` : PROJECTS_META.description;
};

export const routes: Routes = [
  { path: '', component: Home, title: HOME_META.title, data: { [ROUTE_DESCRIPTION]: HOME_META.description } },
  { path: 'projects', component: Projects, title: PROJECTS_META.title, data: { [ROUTE_DESCRIPTION]: PROJECTS_META.description } },
  {
    path: 'projects/:slug',
    component: ProjectPage,
    canMatch: [isProject],
    title: projectTitle,
    resolve: { [ROUTE_DESCRIPTION]: projectDescription },
  },
  { path: 'about', component: About, title: ABOUT_META.title, data: { [ROUTE_DESCRIPTION]: ABOUT_META.description } },
  { path: 'resume', component: ResumePage, title: RESUME_META.title, data: { [ROUTE_DESCRIPTION]: RESUME_META.description } },
  { path: '404', ...notFound },
  { path: '**', ...notFound },
];
