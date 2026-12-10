import { ChangeDetectionStrategy, Component } from '@angular/core';
import { RouterLink } from '@angular/router';
import { BOOK_PAGE } from '../data/form-copy';
import { BookingForm } from '../forms/booking-form';

// The booking page: an appointment for a quote the visitor already has. It is prerendered with the form in it (disabled until the
// app runs, see BookingForm), and makes no API call to render: the install's length and the open times are asked for in the browser.
@Component({
  selector: 'aj-book',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [BookingForm, RouterLink],
  template: `
    <section class="hero hero-short wrap">
      <h1>{{ page.headline }}</h1>
      <p class="lede">{{ page.lede }}</p>
      <p class="form-aside">{{ page.aside }} <a class="cf-link" routerLink="/quote">{{ page.asideLink }}</a>.</p>
    </section>

    <section class="form-section wrap">
      <div class="form-card">
        <aj-booking-form />
      </div>
    </section>
  `,
})
export class Book {
  protected readonly page = BOOK_PAGE;
}
