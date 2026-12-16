import { withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { provideSite } from '@aj/shared';
import { adminUnauthorizedInterceptor } from '../session/unauthorized.interceptor';
import { OTHER_ID, item, problem } from './refusal-fixtures';
import { RefusalQueues } from './refusal-queues';

const turn = () => new Promise((resolve) => setTimeout(resolve, 0));
const LIST = (r: { url: string }) => r.url === '/api/admin/offline-refusals';

async function setup() {
  TestBed.configureTestingModule({
    providers: [provideSite('admin', withInterceptors([adminUnauthorizedInterceptor])), provideHttpClientTesting(), provideRouter([])],
  });
  const http = TestBed.inject(HttpTestingController);
  const fixture = TestBed.createComponent(RefusalQueues);
  document.body.appendChild(fixture.nativeElement);
  await fixture.whenStable();
  const root = fixture.nativeElement as HTMLElement;
  const settle = async () => {
    await turn();
    await fixture.whenStable();
  };
  const lines = () => [...root.querySelectorAll('.queues li')].map((li) => li.textContent!.replace(/\s+/g, ' ').trim());
  const lan = () => http.expectOne((r) => LIST(r) && r.params.get('site') === 'lan');
  const car = () => http.expectOne((r) => LIST(r) && r.params.get('site') === 'car');
  return { root, http, settle, lines, lan, car };
}

describe('RefusalQueues', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('is the panel "Refused after an outage", and counts each site with its own call of 100', async () => {
    const { root, settle, lines, lan, car } = await setup();
    const [first, second] = [lan(), car()];
    for (const request of [first, second]) {
      expect(request.request.params.get('limit')).toBe('100');
      expect(request.request.params.has('before')).toBe(false);
    }
    first.flush({ items: [item(), item({ id: OTHER_ID })], next: null });
    second.flush({ items: [item({ site: 'car' })], next: null });
    await settle();

    expect(root.querySelector('h2')!.textContent).toBe('Refused after an outage');
    expect(lines()).toEqual(['2 refused requests Networking', '1 refused request Car audio']);
  });

  it('links each count to the list filtered to that site, and the last link to the whole list', async () => {
    const { root, settle, lan, car } = await setup();
    lan().flush({ items: [], next: null });
    car().flush({ items: [], next: null });
    await settle();

    expect([...root.querySelectorAll('.queues a')].map((a) => a.getAttribute('href'))).toEqual(['/refused-requests?site=lan', '/refused-requests?site=car']);
    expect(root.querySelector('.all a')!.getAttribute('href')).toBe('/refused-requests');
    expect(root.querySelector('.count')!.textContent).toBe('0');
  });

  it('shows 100+ when a site has more than a page of them', async () => {
    const { root, settle, lan, car } = await setup();
    lan().flush({ items: Array.from({ length: 100 }, () => item()), next: 'MORE' });
    car().flush({ items: [], next: null });
    await settle();

    expect(root.querySelector('.count')!.textContent).toBe('100+');
  });

  it('says it could not count, and Try again counts again, when the API fails', async () => {
    const { root, settle, lines, lan, car } = await setup();
    lan().flush(problem(503), { status: 503, statusText: 'Unavailable' });
    car().flush({ items: [], next: null });
    await settle();

    expect(root.querySelector('.queues')).toBeNull();
    expect(root.querySelector('[role="alert"]')!.textContent).toContain("can't reach its server");
    root.querySelector<HTMLButtonElement>('[role="alert"] button')!.click();
    await settle();
    lan().flush({ items: [item()], next: null });
    car().flush({ items: [], next: null });
    await settle();

    expect(lines()).toHaveLength(2);
  });

  it('says it could not read the answer when a site answers with something it cannot read', async () => {
    const { root, settle, lan, car } = await setup();
    lan().flush({ items: 'nope' });
    car().flush({ items: [], next: null });
    await settle();

    expect(root.querySelector('.queues')).toBeNull();
    expect(root.querySelector('[role="alert"]')!.textContent).toContain('could not read');
  });
});
