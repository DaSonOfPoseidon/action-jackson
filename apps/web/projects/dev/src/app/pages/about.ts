import { ChangeDetectionStrategy, Component } from '@angular/core';
import { RouterLink } from '@angular/router';
import { SOCIALS } from '@aj/shared';
import { ABOUT_BIO } from '../data/copy';
import { RESUME, buildTimeline } from '../data/resume';

// The about page: the bio in first person, a timeline of the roles and the education (newest first; life events would join
// it, there are none today), the certifications and every skill. All of it from copy.ts and resume.json.
@Component({
  selector: 'aj-about',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink],
  template: `
    <section class="wrap page-head">
      <h1>About</h1>
    </section>

    <section class="wrap bio" aria-label="Bio">
      @for (paragraph of bio; track $index) {
        <p [class.lede]="$first">{{ paragraph }}</p>
      }
      <div class="ctas">
        <a class="btn solid" [href]="github" rel="noopener">GitHub</a>
        <a class="btn line" [href]="linkedin" rel="noopener">LinkedIn</a>
        <a class="btn line" [href]="mailto">Email me</a>
      </div>
    </section>

    <section class="wrap" aria-labelledby="timeline">
      <h2 id="timeline">Work and education</h2>
      <ol class="index timeline">
        @for (entry of timeline; track $index) {
          <li>
            <span class="years">{{ entry.years }}</span>
            <span class="what">
              <span class="t">{{ entry.title }}</span>
              @if (entry.place) {
                <span class="place">{{ entry.place }}</span>
              }
              @if (entry.note) {
                <span class="note">{{ entry.note }}</span>
              }
            </span>
          </li>
        }
      </ol>
      <a class="more" routerLink="/resume">Read the full resume</a>
    </section>

    @if (certifications.length) {
      <section class="wrap" aria-labelledby="certifications">
        <h2 id="certifications">Certifications</h2>
        <ul class="plain">
          @for (certification of certifications; track certification.name) {
            <li>{{ certification.name }}, {{ certification.issuer }}</li>
          }
        </ul>
      </section>
    }

    <section class="wrap" aria-labelledby="skills">
      <h2 id="skills">Skills and tools</h2>
      <div class="skills">
        @for (group of skills; track group.category) {
          <div>
            <h3>{{ group.category }}</h3>
            <p>{{ group.skills.join(', ') }}</p>
          </div>
        }
      </div>
    </section>
  `,
})
export class About {
  protected readonly bio = ABOUT_BIO;
  protected readonly timeline = buildTimeline();
  protected readonly certifications = RESUME.certifications;
  protected readonly skills = RESUME.skills;
  protected readonly mailto = `mailto:${RESUME.contact.email}`;
  protected readonly github = SOCIALS.find((s) => s.key === 'github')!.href;
  protected readonly linkedin = SOCIALS.find((s) => s.key === 'linkedin')!.href;
}
