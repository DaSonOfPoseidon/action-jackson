import { readFileSync } from 'node:fs';
import { ALL_SITE_TOKENS, contrastRatio } from '@aj/shared';

const ADMIN_TOKENS = ALL_SITE_TOKENS.find((t) => t.key === 'admin')!;

// The global link colour (--aj-link) is declared against the page and the surfaces, never against the notice's banner.
// A link inside a notice (the error summary's links) therefore takes the banner's own text colour, which is a declared
// AAA pair, and keeps its underline so the colour is not the only sign that it is a link.
const css = readFileSync('projects/admin/src/styles.css', 'utf8').replace(/\/\*[\s\S]*?\*\//g, '');

function declarations(selector: string): Record<string, string> {
  const found: Record<string, string> = {};
  for (const rule of css.matchAll(/([^{}]+)\{([^{}]*)\}/g)) {
    if (
      rule[1]
        .split(',')
        .map((s) => s.trim())
        .includes(selector)
    ) {
      for (const decl of rule[2].split(';')) {
        const m = /^\s*([a-z-]+)\s*:\s*(.*?)\s*$/s.exec(decl);
        if (m) {
          found[m[1]] = m[2];
        }
      }
    }
  }
  return found;
}

describe('links inside a notice', () => {
  it('take the banner text colour, underlined', () => {
    const link = declarations('.notice a');

    expect(link['color']).toBe('var(--aj-banner-text)');
    expect(link['text-decoration']).toBe('underline');
  });

  it('show their focus ring in the banner text colour, since the page ring is not declared on the banner', () => {
    const ring = declarations('.notice a:focus-visible');

    expect(ring['outline']).toContain('var(--aj-banner-text)');
  });

  it('use a declared AAA pair: the banner text on the banner', () => {
    const { colors, pairs } = ADMIN_TOKENS;

    expect(pairs.some((p) => p.text === 'bannerText' && p.background === 'bannerBg')).toBe(true);
    expect(contrastRatio(colors.bannerText, colors.bannerBg)).toBeGreaterThanOrEqual(7);
  });

  it('would not be one with the global link colour: link on the banner is not a declared pair', () => {
    expect(ADMIN_TOKENS.pairs.some((p) => p.text === 'link' && p.background === 'bannerBg')).toBe(false);
  });
});
