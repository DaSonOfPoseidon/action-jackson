import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { projectBySlug } from '../data/projects';
import { ProjectDetail } from './project-detail';

// The route component of /projects/:slug. The route only matches a slug that is a project (app.routes.ts, canMatch), so
// a path for another slug never gets here: it falls to the not-found route. The slug is bound from the address by the
// router (withComponentInputBinding), and the page follows it when the visitor goes from one project to another.
@Component({
  selector: 'aj-project-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ProjectDetail],
  template: `
    @if (project(); as project) {
      <aj-project-detail [project]="project" />
    }
  `,
})
export class ProjectPage {
  readonly slug = input.required<string>();
  protected readonly project = computed(() => projectBySlug(this.slug()));
}
