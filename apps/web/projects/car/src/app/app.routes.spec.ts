import { ROUTE_DESCRIPTION, ROUTE_NOT_FOUND } from '@aj/shared';
import { routes } from './app.routes';
import { SERVICES } from './data/services';

describe('the car routes', () => {
  const paths = routes.map((route) => route.path);

  it('are the home page, about, the four services, the three form pages, 404 and the catch-all, in that order', () => {
    expect(paths).toEqual([
      '',
      'about',
      ...SERVICES.map((s) => `services/${s.value}`),
      'get-started',
      'quote',
      'book',
      '404',
      '**',
    ]);
  });

  it('give every route a title, and every real page a description of its own', () => {
    for (const route of routes) {
      expect(typeof route.title, String(route.path)).toBe('string');
      expect((route.title as string).trim(), String(route.path)).not.toBe('');
    }
    for (const route of routes.filter((r) => r.path !== '404' && r.path !== '**')) {
      expect(route.data?.[ROUTE_DESCRIPTION], String(route.path)).toEqual(expect.stringMatching(/^\S+( \S+){4,}/));
    }
  });

  it('title each service page with the contract label and carry its value, so a page for any other value cannot exist', () => {
    for (const service of SERVICES) {
      const route = routes.find((r) => r.path === `services/${service.value}`)!;
      expect(route.title).toBe(service.label);
      expect(route.data?.['serviceValue']).toBe(service.value);
    }
  });

  it('marks the 404 and catch-all routes as not found, and no other', () => {
    for (const route of routes) {
      expect(route.data?.[ROUTE_NOT_FOUND] === true, String(route.path)).toBe(route.path === '404' || route.path === '**');
    }
  });
});
