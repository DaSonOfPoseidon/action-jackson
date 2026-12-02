import { ChangeDetectionStrategy, Component } from '@angular/core';
import { PROJECTS_LEDE } from '../data/copy';
import { groupedByKind } from '../data/projects';
import { ProjectRow } from '../ui/project-row';

// Every project, grouped by kind word (Built at work, Personal, Homelab, Coursework), each as an index row that links to
// its page. No filter: twelve projects read fine grouped, and the page works without script.
@Component({
  selector: 'aj-projects',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ProjectRow],
  template: `
    <section class="wrap page-head">
      <h1>Projects</h1>
      <p class="lede">{{ lede }}</p>
    </section>
    @for (group of groups; track group.kind) {
      <section class="wrap" [attr.aria-labelledby]="'group-' + $index">
        <h2 [id]="'group-' + $index">{{ group.kind }}</h2>
        <ul class="index">
          @for (project of group.projects; track project.slug) {
            <li ajProjectRow [project]="project" [showKind]="false"></li>
          }
        </ul>
      </section>
    }
  `,
})
export class Projects {
  protected readonly lede = PROJECTS_LEDE;
  protected readonly groups = groupedByKind();
}
