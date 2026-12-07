import { ChangeDetectionStrategy, Component, DestroyRef, ViewEncapsulation, computed, effect, inject, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import { JsonLd } from '@aj/shared';
import { formatPostDate, postBySlug } from '../data/posts';
import { blogPosting } from '../data/structured-data';

// The route component of /blog/:slug. The route only matches a slug that is a post (app.routes.ts, canMatch), so a path for
// another slug never gets here: it falls to the not-found route. The slug is bound from the address by the router
// (withComponentInputBinding), and the page follows it when the visitor goes from one post to another.
//
// The body is the post's HTML, made at build time from Markdown with raw HTML escaped, and given to [innerHTML]: Angular's
// sanitizer stays on, nothing bypasses it. Its look is post.css, which is not encapsulated (the styles must reach the
// elements inside the HTML) and so scopes every rule under aj-post.
@Component({
  selector: 'aj-post',
  changeDetection: ChangeDetectionStrategy.OnPush,
  encapsulation: ViewEncapsulation.None,
  imports: [RouterLink],
  styleUrl: './post.css',
  template: `
    @if (post(); as post) {
      <article>
        <a class="back" routerLink="/blog">All posts</a>
        <header>
          <h1>{{ post.title }}</h1>
          <p>
            <time [attr.datetime]="post.date">{{ when() }}</time>
          </p>
        </header>
        <div class="prose" [innerHTML]="post.html"></div>
      </article>
    }
  `,
})
export class PostPage {
  readonly slug = input.required<string>();
  protected readonly post = computed(() => postBySlug(this.slug()));
  protected readonly when = computed(() => {
    const post = this.post();
    return post ? formatPostDate(post.date) : '';
  });

  constructor() {
    const jsonLd = inject(JsonLd);
    effect(() => {
      const post = this.post();
      if (post) {
        jsonLd.set('post', blogPosting(post));
      } else {
        jsonLd.remove('post');
      }
    });
    inject(DestroyRef).onDestroy(() => jsonLd.remove('post'));
  }
}
