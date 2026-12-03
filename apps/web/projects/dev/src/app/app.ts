import { ChangeDetectionStrategy, Component } from '@angular/core';
import { RouterOutlet } from '@angular/router';
import { DevFrame } from './frame/dev-frame';

@Component({
  selector: 'aj-root',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [DevFrame, RouterOutlet],
  template: `
    <aj-dev-frame>
      <router-outlet />
    </aj-dev-frame>
  `,
})
export class App {}
