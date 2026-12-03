import { ChangeDetectionStrategy, Component } from '@angular/core';
import { RouterLink } from '@angular/router';
import { BLOG_EMPTY, BLOG_LEDE } from '../data/copy';
import { POSTS, formatPostDate } from '../data/posts';

// The blog's list: every post, newest first (the order posts.generated.json has), each with its day, title, summary and a link
// to its page. Static: prerendered, no API call (invariant 6). With no posts it says so, and the RSS link still works.
@Component({
  selector: 'aj-blog',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink],
  styleUrl: './blog.css',
  template: `
    <section>
      <h1>Blog</h1>
      <p class="lede">
        {{ lede }}
        <a href="/rss.xml">Subscribe with RSS</a>.
      </p>
      @if (posts.length) {
        <ul>
          @for (post of posts; track post.slug) {
            <li>
              <article>
                <p class="date">
                  <time [attr.datetime]="post.date">{{ post.when }}</time>
                </p>
                <h2>
                  <a [routerLink]="post.path">{{ post.title }}</a>
                </h2>
                <p class="summary">{{ post.summary }}</p>
              </article>
            </li>
          }
        </ul>
      } @else {
        <p class="empty">{{ empty }}</p>
      }
    </section>
  `,
})
export class Blog {
  protected readonly lede = BLOG_LEDE;
  protected readonly empty = BLOG_EMPTY;
  protected readonly posts = POSTS.map((post) => ({ ...post, when: formatPostDate(post.date), path: ['/blog', post.slug] }));
}
