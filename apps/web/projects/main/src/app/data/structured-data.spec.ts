import { serializeJsonLd } from '@aj/shared';
import { blogPosting, person } from './structured-data';

describe('the Person JSON-LD', () => {
  it('names Jackson, his job, his employer, his photo and his public profiles', () => {
    expect(person()).toEqual({
      '@context': 'https://schema.org',
      '@type': 'Person',
      name: 'Jackson Keithley',
      jobTitle: 'Operations Automation Engineer',
      url: 'https://actionjacksoninstalls.com/about',
      image: 'https://actionjacksoninstalls.com/jackson.jpg',
      sameAs: ['https://github.com/DaSonOfPoseidon', 'https://www.linkedin.com/in/jackson-keithley-115582213/', 'https://dev.actionjacksoninstalls.com/'],
      worksFor: { '@type': 'Organization', name: 'Socket Fiber' },
    });
  });

  it('has no phone number, no university address and no private detail', () => {
    const text = JSON.stringify(person());
    expect(text).not.toMatch(/555|umsystem|Emily|Oliver|Mae|mailto|[\w.]+@\w/);
  });
});

describe('the BlogPosting JSON-LD', () => {
  const post = { slug: 'a-post', title: 'Fish & "chips" <b>', date: '2026-12-03', summary: 'S & "T"', html: '<p>x</p>' };

  it('names the headline, summary, day, author and absolute address', () => {
    expect(blogPosting(post)).toEqual({
      '@context': 'https://schema.org',
      '@type': 'BlogPosting',
      headline: 'Fish & "chips" <b>',
      description: 'S & "T"',
      datePublished: '2026-12-03',
      author: { '@type': 'Person', name: 'Jackson Keithley', url: 'https://actionjacksoninstalls.com/about' },
      mainEntityOfPage: 'https://actionjacksoninstalls.com/blog/a-post',
      url: 'https://actionjacksoninstalls.com/blog/a-post',
    });
  });

  it('serializes a title with &, quotes and < so it cannot end the script element, and reads back the same', () => {
    const text = serializeJsonLd(blogPosting({ ...post, title: '</script><script>alert(1)</script> & "x"' }));
    expect(text).not.toContain('<');
    expect(JSON.parse(text).headline).toBe('</script><script>alert(1)</script> & "x"');
  });
});
