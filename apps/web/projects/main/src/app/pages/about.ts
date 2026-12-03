import { ChangeDetectionStrategy, Component } from '@angular/core';
import { SOCIALS, siteByKey, siteUrl, useJsonLd } from '@aj/shared';
import { ABOUT_HEADING, ABOUT_PARAGRAPHS, ABOUT_PHOTO } from '../data/copy';
import { person } from '../data/structured-data';

// The About page: Jackson in his own words, with his photo, and one link out, to the developer portfolio where the resume and
// the work history live (this page does not copy them). Personal and static: it makes no API call (invariant 6). The text
// is in data/copy.ts; where Jackson has not decided what to say, a visible PLACEHOLDER marks the gap.
@Component({
  selector: 'aj-about',
  changeDetection: ChangeDetectionStrategy.OnPush,
  styleUrl: './about.css',
  template: `
    <article>
      <div class="text">
        <h1>{{ heading }}</h1>
        @for (paragraph of paragraphs; track $index) {
          <p [class.lede]="$first">{{ paragraph }}</p>
        }
        <p>
          My resume, work history and projects are on my <a [href]="portfolio">developer portfolio</a>.
        </p>
        <ul aria-label="Find me elsewhere">
          @for (social of socials; track social.key) {
            <li>
              <a [href]="social.href" rel="noopener">{{ social.label }}</a>
            </li>
          }
        </ul>
      </div>
      <img class="photo" [src]="photo.src" [alt]="photo.alt" [attr.width]="photo.width" [attr.height]="photo.height" />
    </article>
  `,
})
export class About {
  protected readonly heading = ABOUT_HEADING;
  protected readonly paragraphs = ABOUT_PARAGRAPHS;
  protected readonly photo = ABOUT_PHOTO;
  protected readonly socials = SOCIALS;
  protected readonly portfolio = siteUrl(siteByKey('dev'));

  constructor() {
    useJsonLd('about', person());
  }
}
