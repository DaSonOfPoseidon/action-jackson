import { ChangeDetectionStrategy, Component, input } from '@angular/core';

// A titled block of a detail page: the title is a heading of the page's outline, and the body is whatever the page
// projects (usually a <dl class="facts"> or a form). Pages stack these.
@Component({
  selector: 'aj-detail-panel',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section class="panel" [attr.aria-labelledby]="titleId()">
      <h2 class="section-title" [id]="titleId()">{{ heading() }}</h2>
      <ng-content />
    </section>
  `,
  styles: `
    :host {
      display: block;
      margin-bottom: 1.25rem;
    }
  `,
})
export class DetailPanel {
  readonly heading = input.required<string>();
  // Distinct per panel on a page; the page gives each one.
  readonly titleId = input.required<string>();
}
