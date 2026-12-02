import { TestBed } from '@angular/core/testing';
import { type CanMatchFn, type Route, type UrlSegment } from '@angular/router';
import { PrerenderFallback, RenderMode } from '@angular/ssr';
import { ROUTE_DESCRIPTION, ROUTE_NOT_FOUND } from '@aj/shared';
import { routes } from './app.routes';
import { serverRoutes } from './app.routes.server';
import { PROJECTS } from './data/projects';

const segments = (...paths: string[]): UrlSegment[] => paths.map((path) => ({ path, parameters: {} }) as unknown as UrlSegment);

describe('the dev routes', () => {
  const projectRoute = routes.find((r) => r.path === 'projects/:slug')!;

  it('has a title and a description for every page that is not the not-found page', () => {
    for (const route of routes.filter((r) => r.path !== '**' && r.path !== '404')) {
      expect(route.title, route.path).toBeTruthy();
      const hasDescription = route.data?.[ROUTE_DESCRIPTION] !== undefined || route.resolve?.[ROUTE_DESCRIPTION] !== undefined;
      expect(hasDescription, route.path).toBe(true);
    }
  });

  it('matches /projects/:slug for a project slug only: any other falls through to the not-found route', () => {
    const canMatch = projectRoute.canMatch![0] as CanMatchFn;
    const matches = (slug: string) =>
      TestBed.runInInjectionContext(() => canMatch(projectRoute as Route, segments('projects', slug), undefined as never));
    expect(matches('jobscraper')).toBe(true);
    expect(matches('no-such-project')).toBe(false);
    expect(matches('constructor')).toBe(false);
    expect(matches('')).toBe(false);
    const last = routes[routes.length - 1];
    expect(last.path).toBe('**');
    expect(last.data?.[ROUTE_NOT_FOUND]).toBe(true);
  });

  it('prerenders the project route once for each project, and for no other slug', async () => {
    const server = serverRoutes.find((r) => r.path === 'projects/:slug')!;
    expect(server.renderMode).toBe(RenderMode.Prerender);
    expect((server as { fallback?: PrerenderFallback }).fallback).toBe(PrerenderFallback.None);
    const params = await (server as { getPrerenderParams: () => Promise<Record<string, string>[]> }).getPrerenderParams();
    expect(params).toEqual(PROJECTS.map((p) => ({ slug: p.slug })));
    expect(params).toHaveLength(12);
    expect(serverRoutes[serverRoutes.length - 1]).toEqual({ path: '**', renderMode: RenderMode.Prerender });
  });
});
