import { STANDARD_PAIRS, type SiteTokens } from './tokens';

// The dev site's palette, the portfolio design Jackson chose: a near-black page with violet as its one colour.
// - link is the light violet #c4b5fd, the colour of the first name, the links and the outline buttons: 9.6:1 or more on every
//   surface. accent is the solid violet #b9a3ff of the pill buttons (dark text on it, 9.2:1); accentDeep, #a78bfa, is its hover.
// - textMuted is #a3a3b8 (the lan site's): 7.1:1 on the raised surface and more on the others. It is never put on a
//   violet-tinted plate (#a3a3b8 on #241b3d is 6.5:1): a tinted background carries text colour or link only.
// - surface is #12101c (the row under the pointer); surfaceRaised, #1a1628, is a step lighter, and muted text on it is still AAA.
// - The rule colour #2a2540 is a border and never sits behind text, so it is a plain value in the CSS, not a token.
// - focus is the text colour, #f0f0f5: the ring shows on the page, on a surface and on the violet button.
// - error is a light red, #fca5a5, AAA on the page and both surfaces; the site has no form, so it is declared and unused.
// - lanAccent, carAccent and devAccent are the main hub's icon colours; here they are the link violet, as on every site but main.
// Every pair is checked by tokens.spec.ts.
export const DEV_TOKENS: SiteTokens = {
  key: 'dev',
  colors: {
    bg: '#0a0a0f',
    surface: '#12101c',
    text: '#f0f0f5',
    textMuted: '#a3a3b8',
    link: '#c4b5fd',
    accent: '#b9a3ff',
    onAccent: '#0a0a0f',
    focus: '#f0f0f5',
    bannerBg: '#fff3bf',
    bannerText: '#3b2f00',
    lanAccent: '#c4b5fd',
    carAccent: '#c4b5fd',
    devAccent: '#c4b5fd',
    surfaceRaised: '#1a1628',
    accentDeep: '#a78bfa',
    error: '#fca5a5',
  },
  pairs: STANDARD_PAIRS,
};
