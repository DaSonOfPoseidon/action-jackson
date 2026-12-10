import { ChangeDetectionStrategy, Component } from '@angular/core';
import { RouterLink } from '@angular/router';
import { GET_STARTED_PAGE } from '../data/form-copy';
import { ConsultationForm } from '../forms/consultation-form';

// The page every "Get started" and "Ask a question" button points to: the consultation request form. The page is prerendered with
// the form in it (disabled until the app runs, see ConsultationForm), and makes no API call to render.
@Component({
  selector: 'aj-get-started',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ConsultationForm, RouterLink],
  template: `
    <section class="hero hero-short wrap">
      <h1>{{ page.headline }}</h1>
      <p class="lede">{{ page.lede }}</p>
      <p class="form-aside">{{ page.aside }} <a class="cf-link" routerLink="/quote">{{ page.asideLink }}</a>.</p>
    </section>

    <section class="form-section wrap">
      <div class="form-card">
        <aj-consultation-form />
      </div>
    </section>
  `,
})
export class GetStarted {
  protected readonly page = GET_STARTED_PAGE;
}
