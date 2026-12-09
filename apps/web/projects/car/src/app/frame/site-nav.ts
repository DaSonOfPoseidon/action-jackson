import { ChangeDetectionStrategy, Component, ElementRef, inject } from '@angular/core';
import { RouterLink, RouterLinkActive } from '@angular/router';
import { SERVICES } from '../data/services';

// The header: the name, then Services (a menu), About, Book and the Get a quote button; on a narrow screen a Menu button whose panel
// holds every link.
//
// Both menus are <details>, so they open and close with a click, Enter or Space with no script at all, and their links are in the
// prerendered HTML. The script adds only what <details> lacks: Escape closes an open menu and returns the focus to its button, a
// click outside it closes it, and following a link in it closes it (the next page is a route change, not a reload, so the menu
// would otherwise stay open).
@Component({
  selector: 'aj-site-nav',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, RouterLinkActive],
  host: { '(document:keydown.escape)': 'onEscape()', '(document:click)': 'onClick($event)' },
  template: `
    <div class="site-bar wrap">
      <a class="brand" routerLink="/">Action Jackson <b>Installs</b></a>

      <nav class="nav-desktop" aria-label="Primary">
        <details class="services-menu">
          <summary class="services-toggle">Services</summary>
          <ul class="menu-panel">
            @for (service of services; track service.value) {
              <li>
                <a [routerLink]="service.path" routerLinkActive ariaCurrentWhenActive="page">{{ service.label }}</a>
              </li>
            }
          </ul>
        </details>
        <a routerLink="/about" routerLinkActive ariaCurrentWhenActive="page">About</a>
        <a routerLink="/book" routerLinkActive ariaCurrentWhenActive="page">Book</a>
        <a class="btn" routerLink="/quote" routerLinkActive ariaCurrentWhenActive="page">Get a quote</a>
      </nav>

      <nav class="nav-mobile" aria-label="Primary">
        <details class="mobile-menu">
          <summary class="menu-toggle">Menu</summary>
          <div class="mobile-panel">
            <a routerLink="/" routerLinkActive ariaCurrentWhenActive="page" [routerLinkActiveOptions]="{ exact: true }">Home</a>
            @for (service of services; track service.value) {
              <a [routerLink]="service.path" routerLinkActive ariaCurrentWhenActive="page">{{ service.label }}</a>
            }
            <a routerLink="/about" routerLinkActive ariaCurrentWhenActive="page">About</a>
            <a routerLink="/book" routerLinkActive ariaCurrentWhenActive="page">Book</a>
            <a routerLink="/get-started" routerLinkActive ariaCurrentWhenActive="page">Get started</a>
            <a class="btn" routerLink="/quote" routerLinkActive ariaCurrentWhenActive="page">Get a quote</a>
          </div>
        </details>
      </nav>
    </div>
  `,
})
export class SiteNav {
  private readonly root = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;
  protected readonly services = SERVICES;

  private openMenus(): HTMLDetailsElement[] {
    return [...this.root.querySelectorAll<HTMLDetailsElement>('details[open]')];
  }

  // Escape closes every open menu and puts the focus back on the button of the first one, where the keyboard user was.
  protected onEscape(): void {
    const open = this.openMenus();
    if (open.length === 0) {
      return;
    }
    const focused = this.root.ownerDocument.activeElement;
    const owner = open.find((menu) => focused && menu.contains(focused)) ?? open[0];
    open.forEach((menu) => (menu.open = false));
    owner.querySelector<HTMLElement>('summary')?.focus();
  }

  // A click outside a menu closes it; a click on a link inside it closes it too.
  protected onClick(event: Event): void {
    const target = event.target as Element | null;
    if (!target?.closest) {
      return;
    }
    const link = target.closest('a');
    for (const menu of this.openMenus()) {
      if (!menu.contains(target) || (link && menu.contains(link))) {
        menu.open = false;
      }
    }
  }
}
