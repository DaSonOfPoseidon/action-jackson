import { ChangeDetectionStrategy, Component } from '@angular/core';
import { RouterLink } from '@angular/router';
import { SERVICES } from '../data/services';
import { Text } from '../ui/text';

// The footer of every page, one slim band: the name, a placeholder for the service area, and one row of links.
@Component({
  selector: 'aj-site-footer',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, Text],
  template: `
    <footer class="site-footer wrap">
      <p class="footer-name">
        &copy; {{ year }} Action Jackson Installs. <aj-text value="PLACEHOLDER service area." />
      </p>
      <nav aria-label="Footer">
        <ul>
          @for (service of services; track service.value) {
            <li>
              <a [routerLink]="service.path">{{ service.label }}</a>
            </li>
          }
          <li><a routerLink="/about">About</a></li>
          <li><a routerLink="/get-started">Get started</a></li>
        </ul>
      </nav>
    </footer>
  `,
})
export class SiteFooter {
  protected readonly services = SERVICES;
  protected readonly year = new Date().getFullYear();
}
