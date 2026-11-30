import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { RouterLink } from '@angular/router';

// The call to action that ends every page: a panel with a headline, one line and a button to /get-started. It promises
// no reply time (the original's "custom proposal within 24 hours" is gone, as the owner decided).
@Component({
  selector: 'aj-cta-band',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink],
  template: `
    <section class="cta-band">
      <div class="wrap">
        <div class="cta-panel">
          <h2>{{ headline() }}</h2>
          <p>{{ subtext() }}</p>
          <a class="btn btn-primary btn-lg" routerLink="/get-started">{{ label() }}</a>
        </div>
      </div>
    </section>
  `,
})
export class CtaBand {
  readonly headline = input('Ready to upgrade your network?');
  readonly subtext = input('Schedule a consultation and get a custom proposal.');
  readonly label = input('Schedule Consultation');
}
