import { ChangeDetectionStrategy, Component } from '@angular/core';
import { RouterLink } from '@angular/router';
import { ABOUT } from '../data/copy';
import { Text } from '../ui/text';

// The about page: who does the work and where. Jackson has not written it yet, so most of it is a visible PLACEHOLDER.
@Component({
  selector: 'aj-about',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, Text],
  template: `
    <section class="hero hero-short wrap">
      <h1>{{ about.headline }}</h1>
    </section>
    <section class="prose wrap">
      @for (paragraph of about.paragraphs; track paragraph) {
        <p><aj-text [value]="paragraph" /></p>
      }
      <p>{{ about.quoteLine }}</p>
      <div class="actions">
        <a class="btn" routerLink="/quote">Get a quote</a>
        <a class="btn ghost" routerLink="/get-started">Ask a question</a>
      </div>
    </section>
  `,
})
export class About {
  protected readonly about = ABOUT;
}
