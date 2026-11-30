import { ChangeDetectionStrategy, Component } from '@angular/core';
import { RouterOutlet } from '@angular/router';
import { AdminFrame } from './frame/admin-frame';

// The admin app is client-rendered: no prerender, no hydration, and noindex in index.html. Every page sits in the
// admin's frame; the router decides which one (see app.routes.ts).
@Component({
  selector: 'aj-root',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [AdminFrame, RouterOutlet],
  template: `
    <aj-admin-frame>
      <router-outlet />
    </aj-admin-frame>
  `,
})
export class App {}
