import { ChangeDetectionStrategy, Component } from '@angular/core';
import { RouterOutlet } from '@angular/router';
import { useJsonLd } from '@aj/shared';
import { localBusiness } from './data/structured-data';
import { CarFrame } from './frame/car-frame';

@Component({
  selector: 'aj-root',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [CarFrame, RouterOutlet],
  template: `
    <aj-car-frame>
      <router-outlet />
    </aj-car-frame>
  `,
})
export class App {
  constructor() {
    // The business, on every page.
    useJsonLd('local-business', localBusiness());
  }
}
