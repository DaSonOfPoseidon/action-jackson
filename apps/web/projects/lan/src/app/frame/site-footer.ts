import { ChangeDetectionStrategy, Component } from '@angular/core';
import { RouterLink } from '@angular/router';
import { SERVICE_LINKS } from '../data/service-links';

// The footer of every page, one slim band: the wordmark, tagline and place on the left, the services and the quick links
// as two short labelled rows on the right, and the copyright under them. The two link groups are navigation landmarks.
@Component({
  selector: 'aj-site-footer',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink],
  template: `
    <footer class="site-footer">
      <div class="footer-inner">
        <div class="footer-brand-block">
          <p class="footer-brand">Action Jackson Installs</p>
          <p class="footer-tagline">Engineered home networking &amp; smart infrastructure.</p>
          <p class="footer-place">Columbia, MO &middot; Precision infrastructure</p>
        </div>

        <div class="footer-links-block">
          <nav aria-labelledby="footer-services">
            <p id="footer-services" class="footer-title">Services</p>
            <ul class="footer-links">
              @for (service of services; track service.id) {
                <li>
                  <a [routerLink]="service.path">{{ service.navLabel }}</a>
                </li>
              }
            </ul>
          </nav>

          <nav aria-labelledby="footer-links">
            <p id="footer-links" class="footer-title">Quick Links</p>
            <ul class="footer-links">
              <li><a routerLink="/get-started">Schedule Consultation</a></li>
              <li><a routerLink="/quote">Get a Quote</a></li>
              <li><a routerLink="/book">Book an Appointment</a></li>
              <li><a routerLink="/about">About</a></li>
            </ul>
          </nav>
        </div>

        <p class="copyright">&copy; {{ year }} Action Jackson Installs. All rights reserved.</p>
      </div>
    </footer>
  `,
})
export class SiteFooter {
  protected readonly services = SERVICE_LINKS;
  protected readonly year = new Date().getFullYear();
}
