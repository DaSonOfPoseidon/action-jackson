import { ChangeDetectionStrategy, Component } from '@angular/core';
import { RouterLink } from '@angular/router';
import { SOCIALS, useJsonLd } from '@aj/shared';
import { INTRO, RESUME_PDF } from '../data/copy';
import { highlighted, others } from '../data/projects';
import { RESUME, currentRole, formatMonth, graduating, homeSkills } from '../data/resume';
import { person } from '../data/structured-data';
import { ProjectMeta } from '../ui/project-meta';
import { ProjectRow } from '../ui/project-row';

const DEGREES: Readonly<Record<string, string>> = { 'Bachelor of Science': 'B.S.', 'Associate of Science': 'A.S.' };

// The home page: the name set huge in two lines, one sentence, the two buttons and the two facts (the current role and the
// degree being finished, written from resume.json); the four highlighted projects as alternating two-column rows; the other
// projects as an index; the skills; and who to write to. Prerendered, makes no API call.
@Component({
  selector: 'aj-home',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ProjectMeta, ProjectRow, RouterLink],
  template: `
    <section class="wrap hero">
      <h1>{{ firstName }} <span>{{ lastName }}</span></h1>
      <div class="intro">
        <div>
          <p class="lede">{{ intro }}</p>
          <div class="ctas">
            <a class="btn solid" [href]="pdf.href" [attr.download]="pdf.download">{{ pdf.label }}</a>
            <a class="btn line" [href]="mailto">Email me</a>
          </div>
        </div>
        <dl class="facts">
          @if (now) {
            <div>
              <dt>Now</dt>
              <dd>{{ now }}</dd>
            </div>
          }
          @if (soon) {
            <div>
              <dt>Graduating</dt>
              <dd>{{ soon }}</dd>
            </div>
          }
        </dl>
      </div>
    </section>

    <section class="wrap" aria-labelledby="selected-work">
      <h2 id="selected-work">Selected work</h2>
      @for (project of featured; track project.slug; let odd = $odd) {
        <article class="feat" [class.flip]="odd">
          <div class="head">
            <h3>{{ project.title }}</h3>
            <p class="tag">{{ project.tagline }}</p>
            <aj-project-meta [project]="project" />
          </div>
          <div class="body">
            <p>{{ project.description }}</p>
            @if (project.stack.length) {
              <p class="st">{{ project.stack.join(', ') }}</p>
            }
            <a [routerLink]="['/projects', project.slug]">Read about {{ project.title }}</a>
          </div>
        </article>
      }
    </section>

    <section class="wrap" aria-labelledby="more-projects">
      <h2 id="more-projects">More projects</h2>
      <ul class="index">
        @for (project of rest; track project.slug) {
          <li ajProjectRow [project]="project"></li>
        }
      </ul>
      <a class="more" routerLink="/projects">All projects</a>
    </section>

    <section class="wrap" aria-labelledby="skills">
      <h2 id="skills">What I work with</h2>
      <div class="skills">
        @for (group of skills; track group.category) {
          <div>
            <h3>{{ group.category }}</h3>
            <p>{{ group.skills.join(', ') }}</p>
          </div>
        }
      </div>
    </section>

    <section class="wrap contact" aria-labelledby="contact">
      <h2 id="contact">Hiring for automation or full-stack work?</h2>
      <div class="ctas">
        <a class="btn solid" [href]="mailto">Email me</a>
        <a class="btn line" [href]="linkedin" rel="noopener">LinkedIn</a>
        <a class="btn line" [href]="github" rel="noopener">GitHub</a>
      </div>
    </section>
  `,
})
export class Home {
  protected readonly intro = INTRO;
  protected readonly pdf = RESUME_PDF;
  protected readonly featured = highlighted();
  protected readonly rest = others();
  protected readonly skills = homeSkills();
  protected readonly mailto = `mailto:${RESUME.contact.email}`;
  protected readonly github = SOCIALS.find((s) => s.key === 'github')!.href;
  protected readonly linkedin = SOCIALS.find((s) => s.key === 'linkedin')!.href;

  // "Jackson Keithley": the first word is violet, the rest is the text colour.
  protected readonly firstName = RESUME.contact.name.split(' ')[0];
  protected readonly lastName = RESUME.contact.name.split(' ').slice(1).join(' ');

  // "Operations Automation Engineer at Socket Fiber, Columbia, Missouri."
  protected readonly now = ((): string | undefined => {
    const role = currentRole();
    if (!role) {
      return undefined;
    }
    const place = role.location?.replace(/, MO$/, ', Missouri');
    return `${role.title} at ${role.company}${place ? `, ${place}` : ''}.`;
  })();

  // "B.S. in Information Technology, University of Missouri, December 2026."
  protected readonly soon = ((): string | undefined => {
    const degree = graduating();
    return degree && `${DEGREES[degree.degree] ?? degree.degree} in ${degree.field}, ${degree.institution}, ${formatMonth(degree.endDate)}.`;
  })();

  constructor() {
    useJsonLd('person', person());
  }
}
