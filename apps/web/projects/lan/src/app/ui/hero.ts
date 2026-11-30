import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { RouterLink } from '@angular/router';

export interface HeroLink {
  readonly label: string;
  readonly path: string;
  readonly fragment?: string;
}

// The big opening of the home and about pages: an oversized, left-aligned headline over two deep-green glows, one line
// under it and one or two buttons. What a page puts inside the tag (the home page's network path) sits under the
// buttons, still in the hero.
@Component({
  selector: 'aj-hero',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink],
  template: `
    <section class="hero">
      <div class="wrap">
        <h1>{{ title() }}</h1>
        <p class="hero-sub">{{ subtitle() }}</p>
        <div class="hero-cta">
          <a class="btn btn-primary btn-lg" [routerLink]="primary().path" [fragment]="primary().fragment">{{ primary().label }}</a>
          @if (secondary(); as link) {
            <a class="btn btn-outline btn-lg" [routerLink]="link.path" [fragment]="link.fragment">{{ link.label }}</a>
          }
        </div>
        <ng-content />
      </div>
    </section>
  `,
})
export class Hero {
  readonly title = input.required<string>();
  readonly subtitle = input.required<string>();
  readonly primary = input.required<HeroLink>();
  readonly secondary = input<HeroLink>();
}
