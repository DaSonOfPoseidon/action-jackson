import { TestBed } from '@angular/core/testing';
import { type CanMatchFn, type Route, type Routes, type UrlSegment } from '@angular/router';
import { PrerenderFallback, RenderMode } from '@angular/ssr';
import { ROUTE_DESCRIPTION, ROUTE_NOT_FOUND } from '@aj/shared';
import sites from '@contracts/sites.json';
import { routes } from './app.routes';
import { serverRoutes } from './app.routes.server';
import { POSTS } from './data/posts';

const segments = (...paths: string[]): UrlSegment[] => paths.map((path) => ({ path, parameters: {} }) as unknown as UrlSegment);
const framed = routes.find((r) => r.path === '' && r.children)!.children as Routes;
const postRoute = framed.find((r) => r.path === 'blog/:slug')!;

describe('the main routes', () => {
  it('has a title and a description for every page that is not the not-found page', () => {
    for (const route of [...routes.filter((r) => r.path === '' && !r.children), ...framed].filter((r) => r.path !== '**' && r.path !== '404')) {
      expect(route.title, route.path).toBeTruthy();
      const hasDescription = route.data?.[ROUTE_DESCRIPTION] !== undefined || route.resolve?.[ROUTE_DESCRIPTION] !== undefined;
      expect(hasDescription, route.path).toBe(true);
    }
  });

  it('has about, blog and blog/:slug inside the frame, and ends with the not-found route', () => {
    expect(framed.map((r) => r.path)).toEqual(['about', 'blog', 'blog/:slug', '404', '**']);
    const last = framed[framed.length - 1];
    expect(last.data?.[ROUTE_NOT_FOUND]).toBe(true);
    // The hub is its own whole screen: the first route, outside the frame.
    expect(routes[0].children).toBeUndefined();
    expect(routes[0].path).toBe('');
  });

  it('does not use a path the edge redirects away from the main host', () => {
    const prefixes = sites.pathRedirects.filter((r) => r.site === 'main').flatMap((r) => r.prefixes);
    expect(prefixes.length).toBeGreaterThan(0);
    for (const route of framed) {
      const first = '/' + (route.path ?? '').split('/')[0];
      expect(
        prefixes.some((prefix) => first === prefix || first.startsWith(prefix + '/')),
        route.path,
      ).toBe(false);
    }
  });

  it('matches /blog/:slug for the slug of a post only: any other falls through to the not-found route', async () => {
    const canMatch = postRoute.canMatch![0] as CanMatchFn;
    const matches = (slug: string) => TestBed.runInInjectionContext(() => canMatch(postRoute as Route, segments('blog', slug), undefined as never));
    expect(await matches(POSTS[0].slug)).toBe(true);
    for (const slug of ['no-such-post', POSTS[0].slug.toUpperCase(), `${POSTS[0].slug}/`, 'constructor', '__proto__', '']) {
      expect(await matches(slug), slug).toBe(false);
    }
  });

  it('resolves the title and the description of a post from the post', async () => {
    const run = <T>(resolver: unknown, slug: string): Promise<T> =>
      TestBed.runInInjectionContext(() =>
        (resolver as (route: unknown, state: unknown) => Promise<T>)({ paramMap: { get: () => slug } }, undefined),
      );
    expect(await run(postRoute.title, POSTS[0].slug)).toBe(POSTS[0].title);
    expect(await run(postRoute.resolve![ROUTE_DESCRIPTION], POSTS[0].slug)).toBe(POSTS[0].summary);
  });

  it('prerenders /blog/:slug once for each post, and for no other slug', async () => {
    const server = serverRoutes.find((r) => r.path === 'blog/:slug')!;
    expect(server.renderMode).toBe(RenderMode.Prerender);
    expect((server as { fallback?: PrerenderFallback }).fallback).toBe(PrerenderFallback.None);
    const params = await (server as { getPrerenderParams: () => Promise<Record<string, string>[]> }).getPrerenderParams();
    expect(params).toEqual(POSTS.map((p) => ({ slug: p.slug })));
    expect(serverRoutes[serverRoutes.length - 1]).toEqual({ path: '**', renderMode: RenderMode.Prerender });
  });
});
