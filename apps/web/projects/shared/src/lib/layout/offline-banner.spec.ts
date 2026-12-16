import { provideHttpClient, withFetch } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { firstValueFrom } from 'rxjs';
import { ApiClient } from '../api/api-client';
import { SITE_KEY } from '../sites/site-key';
import { SOCIALS } from '../sites/socials';
import { OFFLINE_BANNER_TEXT, OFFLINE_COPY, OfflineBanner } from './offline-banner';

async function setup() {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(withFetch()), provideHttpClientTesting(), { provide: SITE_KEY, useValue: 'lan' }],
  });
  const fixture = TestBed.createComponent(OfflineBanner);
  await fixture.whenStable();
  const root = fixture.nativeElement as HTMLElement;
  const api = TestBed.inject(ApiClient);
  const http = TestBed.inject(HttpTestingController);
  const call = async (status: number | 'ok') => {
    const result = firstValueFrom(api.get('quotes/pricing')).catch(() => undefined);
    const req = http.expectOne('/api/lan/quotes/pricing');
    if (status === 'ok') {
      req.flush({});
    } else {
      req.flush({ title: 'x' }, { status, statusText: 'x' });
    }
    await result;
    await fixture.whenStable();
  };
  return { fixture, root, call };
}

describe('OfflineBanner', () => {
  it('shows nothing by default, but the polite live region is already in the page', async () => {
    const { root } = await setup();
    const region = root.querySelector('[role="status"]');
    expect(region).not.toBeNull();
    expect(region!.getAttribute('aria-live')).toBe('polite');
    expect(region!.textContent!.trim()).toBe('');
  });

  it('shows the notice after a 503 problem', async () => {
    const { root, call } = await setup();
    await call(503);
    expect(root.querySelector('[role="status"]')!.textContent!.trim()).toBe(OFFLINE_BANNER_TEXT);
  });

  it('says what is true with or without a snapshot: a consultation request is kept, other requests may not go, browsing works, try later or email', () => {
    expect(OFFLINE_BANNER_TEXT).toBe(
      "We can't reach our booking system right now. You can still browse and send us a consultation request, and we'll answer once it's back. Other requests may not go through, so please try again later, or email us at jackson@actionjacksoninstalls.com.",
    );
  });

  it('keeps the short sentence the forms print in their own slots', () => {
    expect(OFFLINE_COPY).toBe(
      "We can't reach our booking system right now. You can still browse; please try again later.",
    );
  });

  it('links the address from the socials list, as a mailto, and never promises a phone or a booking', async () => {
    const { root, call } = await setup();
    await call(503);
    const links = root.querySelectorAll<HTMLAnchorElement>('[role="status"] a');
    expect(links).toHaveLength(1);
    const email = SOCIALS.find((s) => s.key === 'email')!;
    expect(links[0].getAttribute('href')).toBe(email.href);
    expect(links[0].textContent).toBe(email.label);
    const text = root.querySelector('[role="status"]')!.textContent!;
    expect(text).not.toMatch(/phone|call us|\d{3}[-. ]\d{4}|booked|confirmed/i);
  });

  it('hides the notice again after a later success', async () => {
    const { root, call } = await setup();
    await call(503);
    await call('ok');
    expect(root.querySelector('[role="status"]')!.textContent!.trim()).toBe('');
  });

  it('stays hidden after a 409, because the API did answer', async () => {
    const { root, call } = await setup();
    await call(409);
    expect(root.querySelector('[role="status"]')!.textContent!.trim()).toBe('');
  });
});
