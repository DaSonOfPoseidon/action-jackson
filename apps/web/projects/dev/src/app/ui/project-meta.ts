import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { type Project, accessWord, kindWord } from '../data/projects';

// What a project is and where its code is, as two plain words ("Built at work", "Private code"). The kind word is the one
// the projects page groups by, so a row under that heading can leave it out. The two are separate spans so the style can set
// them in a row or a column: no separator character between them.
@Component({
  selector: 'aj-project-meta',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'meta' },
  template: `
    @if (showKind()) {
      <span class="kind">{{ kind() }}</span>
    }
    <span class="access">{{ access() }}</span>
  `,
})
export class ProjectMeta {
  readonly project = input.required<Project>();
  readonly showKind = input(true);
  protected readonly kind = computed(() => kindWord(this.project()));
  protected readonly access = computed(() => accessWord(this.project()));
}
