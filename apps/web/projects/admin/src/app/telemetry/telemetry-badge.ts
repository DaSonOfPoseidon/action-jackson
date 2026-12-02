import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { errorSourceLabel, telemetrySiteLabel } from './telemetry-models';

// Which of the four public sites a row belongs to, by name. The word is always on it; lan and car also wear their colour, as the
// site badge of the business lists does, and the other two have the plain outline.
@Component({
  selector: 'aj-telemetry-site',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<span class="badge badge-site" [class]="tone()">{{ label() }}</span>`,
})
export class TelemetrySiteBadge {
  readonly site = input.required<string>();

  protected readonly label = computed(() => telemetrySiteLabel(this.site()));
  protected readonly tone = computed(() => (this.site() === 'lan' ? 'badge-lan' : this.site() === 'car' ? 'badge-car' : ''));
}

// Where an error came from, in words: the API's own handler, or a visitor's browser.
@Component({
  selector: 'aj-error-source',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<span class="badge badge-active">{{ label() }}</span>`,
})
export class ErrorSourceBadge {
  readonly source = input.required<string>();

  protected readonly label = computed(() => errorSourceLabel(this.source()));
}
