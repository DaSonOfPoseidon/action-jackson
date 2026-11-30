import { ChangeDetectionStrategy, Component } from '@angular/core';
import { DIAGRAM_STEPS } from '../data/home';

// The solution diagram of the home page: the path from the internet to the devices as an ordered list, with a green
// line through six ringed nodes and a white pulse that travels along it (a row on a wide screen, a column on a narrow
// one; the one list does both). The line and the pulse are decoration, so they sit beside the list, not in it.
@Component({
  selector: 'aj-network-diagram',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="path">
      <span class="pulse" aria-hidden="true"></span>
      <ol class="path-steps" aria-label="From the internet to your devices">
        @for (step of steps; track step.label) {
          <li class="node">
            <b>{{ step.label }}</b>
            <span>{{ step.description }}</span>
          </li>
        }
      </ol>
    </div>
  `,
})
export class NetworkDiagram {
  protected readonly steps = DIAGRAM_STEPS;
}
