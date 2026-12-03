import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import { type Project, githubUrl, liveUrl } from '../data/projects';
import { ProjectMeta } from '../ui/project-meta';

// One project's page: the title as the h1 in the display face, the tagline, the kind and access words, the description, the
// features as a list, the stack, and the links (the GitHub link only for a project whose code is public, the live site when
// it has one) with one back to all projects. A list that is empty is not drawn, nor is a link the project has no address for.
@Component({
  selector: 'aj-project-detail',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ProjectMeta, RouterLink],
  template: `
    <article>
      <section class="wrap page-head">
        <h1>{{ project().title }}</h1>
        <p class="tag">{{ project().tagline }}</p>
        <aj-project-meta [project]="project()" />
      </section>
      <div class="wrap detail">
        <section aria-labelledby="overview">
          <h2 id="overview">Overview</h2>
          <p>{{ project().description }}</p>
        </section>
        <div>
          @if (project().features.length) {
            <section aria-labelledby="features">
              <h2 id="features">What it does</h2>
              <ul class="plain">
                @for (feature of project().features; track $index) {
                  <li>{{ feature }}</li>
                }
              </ul>
            </section>
          }
          @if (project().stack.length) {
            <section aria-labelledby="stack">
              <h2 id="stack">Built with</h2>
              <p>{{ project().stack.join(', ') }}</p>
            </section>
          }
        </div>
      </div>
      <section class="wrap project-links" aria-label="Links">
        <div class="ctas">
          @if (live(); as href) {
            <a class="btn solid" [href]="href" rel="noopener">Visit the live site</a>
          }
          @if (github(); as href) {
            <a class="btn line" [href]="href" rel="noopener">View the source on GitHub</a>
          }
        </div>
        <a class="more" routerLink="/projects">All projects</a>
      </section>
    </article>
  `,
})
export class ProjectDetail {
  readonly project = input.required<Project>();
  protected readonly github = computed(() => githubUrl(this.project()));
  protected readonly live = computed(() => liveUrl(this.project()));
}
