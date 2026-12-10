import { ApplicationRef, Component } from '@angular/core';
import { ViewportScroller } from '@angular/common';
import { TestBed } from '@angular/core/testing';
import { RouterOutlet } from '@angular/router';
import { appConfig } from './app.config';

@Component({ selector: 'aj-config-host', imports: [RouterOutlet], template: '<router-outlet />' })
class ConfigHost {}

describe('the car app config', () => {
  // Like main, lan and dev: a navigation inside the app starts at the top of the page, and Back returns to where the visitor was.
  // The router's scroller turns the browser's own restoration off ("manual") only when restoration is enabled.
  it('restores the scroll position when the visitor navigates', () => {
    const setHistoryScrollRestoration = vi.fn();
    TestBed.configureTestingModule({
      providers: [
        ...appConfig.providers,
        { provide: ViewportScroller, useValue: { setHistoryScrollRestoration, setOffset: vi.fn(), getScrollPosition: () => [0, 0], scrollToPosition: vi.fn(), scrollToAnchor: vi.fn() } },
      ],
    });
    document.body.appendChild(document.createElement('aj-config-host'));
    TestBed.inject(ApplicationRef).bootstrap(ConfigHost);
    expect(setHistoryScrollRestoration).toHaveBeenCalledWith('manual');
  });
});
