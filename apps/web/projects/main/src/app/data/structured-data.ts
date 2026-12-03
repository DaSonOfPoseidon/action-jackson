import { SOCIALS, siteByKey, siteUrl } from '@aj/shared';
import { ABOUT_PHOTO } from './copy';
import { absolutePostUrl } from './post-url';
import type { Post } from './posts';

const NAME = 'Jackson Keithley';
const mainUrl = (path: string): string => siteUrl(siteByKey('main'), path);

// The About page's JSON-LD: Jackson as a Person. Only public facts the page itself shows: his name, role and employer, the
// photo, and his public profiles and portfolio. `<` is escaped by useJsonLd, so none of it can end the script element.
export function person(): Record<string, unknown> {
  const profiles = SOCIALS.filter((social) => social.key !== 'email').map((social) => social.href);
  return {
    '@context': 'https://schema.org',
    '@type': 'Person',
    name: NAME,
    jobTitle: 'Operations Automation Engineer',
    url: mainUrl('/about'),
    image: mainUrl(ABOUT_PHOTO.src),
    sameAs: [...profiles, siteUrl(siteByKey('dev'))],
    worksFor: { '@type': 'Organization', name: 'Socket Fiber' },
  };
}

// A post's JSON-LD. The dates are the post's day (YYYY-MM-DD, which schema.org accepts), never a time that a zone could move.
export function blogPosting(post: Post): Record<string, unknown> {
  const url = absolutePostUrl(post.slug);
  return {
    '@context': 'https://schema.org',
    '@type': 'BlogPosting',
    headline: post.title,
    description: post.summary,
    datePublished: post.date,
    author: { '@type': 'Person', name: NAME, url: mainUrl('/about') },
    mainEntityOfPage: url,
    url,
  };
}
