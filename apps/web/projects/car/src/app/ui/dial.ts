import { ChangeDetectionStrategy, Component } from '@angular/core';
import { RouterLink } from '@angular/router';
import { SERVICES } from '../data/services';

// The dial: the car site's signature. A gauge of four arcs, one for each service, with tick marks, a hub and a needle. Every
// shape is plain SVG made from numbers here, so the prerendered HTML has the whole dial and it needs no script. The needle
// sweeps once when the page loads, by a CSS animation (styles.css), which a visitor who asks for reduced motion never sees.
// The labels are links to the service pages; on a narrow screen they are hidden and the home page shows the same links as a list.
//
// The geometry is in the SVG's own units (the view box is 900 by 500), the hub at CX, CY, the sweep from 190 degrees to -10
// (a little over a half circle, open at the bottom), four arcs of 46 degrees with equal gaps. Angles are counted from the
// right, anticlockwise, as in mathematics; y grows downward, so a point is (CX + r cos a, CY - r sin a).
const CX = 450;
const CY = 430;
const START = 190;
const END = -10;
const ARC_DEGREES = 46;
const TICK_STEP = 4;
const MAJOR_EVERY = 5;

const point = (radius: number, degrees: number): { x: number; y: number } => {
  const radians = (degrees * Math.PI) / 180;
  return { x: CX + radius * Math.cos(radians), y: CY - radius * Math.sin(radians) };
};

// SVG numbers with two decimals, so the same geometry is the same text on the server and in the browser.
const n = (value: number): string => value.toFixed(2);

interface Arc {
  readonly d: string;
  readonly tone: number;
}

interface Tick {
  readonly x1: string;
  readonly y1: string;
  readonly x2: string;
  readonly y2: string;
  readonly major: boolean;
}

interface Label {
  readonly path: string;
  readonly name: string;
  readonly lines: readonly string[];
  readonly x: string;
  readonly y: string;
  readonly anchor: 'start' | 'middle' | 'end';
  // The box a pointer or a finger can hit: the text alone has gaps between its lines and letters, and a link should be one target.
  readonly hit: { readonly x: string; readonly y: string; readonly height: number };
}

const HIT_WIDTH = 280;
// The box holds the name and two lines; each further line adds its own height.
const HIT_HEIGHT = 84;
const LINE_HEIGHT = 20;

function arcPath(radius: number, from: number, to: number): string {
  const a = point(radius, from);
  const b = point(radius, to);
  const large = Math.abs(from - to) > 180 ? 1 : 0;
  return `M${n(a.x)} ${n(a.y)} A${radius} ${radius} 0 ${large} 1 ${n(b.x)} ${n(b.y)}`;
}

// The thin ring inside the ticks follows the same sweep, so the dial is open at the bottom and has no circle below it.
const RING = arcPath(300, START, END);

const GAP = (START - END - SERVICES.length * ARC_DEGREES) / (SERVICES.length - 1);

const ARCS: readonly Arc[] = SERVICES.map((_, index) => {
  const from = START - index * (ARC_DEGREES + GAP);
  return { d: arcPath(380, from, from - ARC_DEGREES), tone: index };
});

const TICKS: readonly Tick[] = Array.from({ length: Math.round((START - END) / TICK_STEP) + 1 }, (_, index) => {
  const major = index % MAJOR_EVERY === 0;
  const angle = START - index * TICK_STEP;
  const inner = point(major ? 322 : 336, angle);
  const outer = point(352, angle);
  return { x1: n(inner.x), y1: n(inner.y), x2: n(outer.x), y2: n(outer.y), major };
});

// The labels sit inside the dial: the outer two near their arcs, the middle two either side of the needle, which rests pointing
// straight up between them.
const LABELS: readonly Label[] = SERVICES.map((service, index) => {
  const middle = START - index * (ARC_DEGREES + GAP) - ARC_DEGREES / 2;
  const at = point(262, middle);
  const side = index === 0 ? { x: at.x - 24, y: at.y + 4, anchor: 'start' as const } : index === SERVICES.length - 1 ? { x: at.x + 24, y: at.y + 4, anchor: 'end' as const } : index === 1 ? { x: 420, y: 262, anchor: 'end' as const } : { x: 480, y: 262, anchor: 'start' as const };
  const hitX = side.anchor === 'end' ? side.x - HIT_WIDTH + 8 : side.x - 8;
  return { path: service.path, name: service.dial.name, lines: service.dial.lines, x: n(side.x), y: n(side.y), anchor: side.anchor, hit: { x: n(hitX), y: n(side.y - 30), height: HIT_HEIGHT + (service.dial.lines.length - 2) * LINE_HEIGHT } };
});

@Component({
  selector: 'aj-dial',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink],
  host: { class: 'dial-wrap' },
  template: `
    <svg class="dial" viewBox="0 0 900 500" focusable="false">
      <g aria-hidden="true">
        @for (arc of arcs; track arc.tone) {
          <path class="dial-arc" [attr.data-tone]="arc.tone" [attr.d]="arc.d" fill="none" stroke-width="30" />
        }
        @for (tick of ticks; track $index) {
          <line class="dial-tick" [class.major]="tick.major" [attr.x1]="tick.x1" [attr.y1]="tick.y1" [attr.x2]="tick.x2" [attr.y2]="tick.y2" />
        }
        <path class="dial-ring" [attr.d]="ring" fill="none" />
      </g>
      @for (label of labels; track label.path) {
        <a class="dial-label" [routerLink]="label.path">
          <rect class="dial-hit" [attr.x]="label.hit.x" [attr.y]="label.hit.y" [attr.width]="hitWidth" [attr.height]="label.hit.height" />
          <text class="dial-name" [attr.x]="label.x" [attr.y]="label.y" [attr.text-anchor]="label.anchor">{{ label.name }}</text>
          @for (line of label.lines; track $index) {
            <text class="dial-sub" [attr.x]="label.x" [attr.y]="y(label, 26 + $index * 20)" [attr.text-anchor]="label.anchor">{{ line }}</text>
          }
        </a>
      }
      <g class="dial-needle" aria-hidden="true">
        <polygon points="443,430 457,430 452,96 448,96" />
        <rect x="443" y="430" width="14" height="46" />
      </g>
      <g aria-hidden="true">
        <circle class="dial-hub" cx="450" cy="430" r="40" stroke-width="6" />
        <circle class="dial-pin" cx="450" cy="430" r="9" />
      </g>
    </svg>
  `,
})
export class Dial {
  protected readonly arcs = ARCS;
  protected readonly ring = RING;
  protected readonly ticks = TICKS;
  protected readonly labels = LABELS;
  protected readonly hitWidth = HIT_WIDTH;

  protected y(label: Label, offset: number): string {
    return n(Number(label.y) + offset);
  }
}
