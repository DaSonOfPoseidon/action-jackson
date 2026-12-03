import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import { type Project } from '../data/projects';
import { ProjectMeta } from './project-meta';

// One row of a project index (the home page's "More projects", and the projects page): the title in the display face, the
// tagline and stack, and the kind and access words, the whole row one link to the project's page. Used as
// <li ajProjectRow [project]="p">.
@Component({
  selector: 'li[ajProjectRow]',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ProjectMeta, RouterLink],
  host: { class: 'row' },
  template: `
    <a [routerLink]="['/projects', project().slug]">
      <span class="t">{{ project().title }}</span>
      <span class="d">
        <span class="tag">{{ project().tagline }}</span>
        @if (project().stack.length) {
          <span class="st">{{ project().stack.join(', ') }}</span>
        }
      </span>
      <aj-project-meta [project]="project()" [showKind]="showKind()" />
    </a>
  `,
})
export class ProjectRow {
  readonly project = input.required<Project>();
  readonly showKind = input(true);
}
