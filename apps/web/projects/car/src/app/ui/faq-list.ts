import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import type { Faq } from '../data/services';
import { Text } from './text';

// The questions, as disclosures: <details> opens and closes with a click, Enter or Space with no script, and the answers are in
// the prerendered HTML.
@Component({
  selector: 'aj-faq-list',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Text],
  template: `
    <div class="faq-list">
      @for (faq of faqs(); track faq.question) {
        <details class="faq-item">
          <summary>{{ faq.question }}</summary>
          <p><aj-text [value]="faq.answer" /></p>
        </details>
      }
    </div>
  `,
})
export class FaqList {
  readonly faqs = input.required<readonly Faq[]>();
}
