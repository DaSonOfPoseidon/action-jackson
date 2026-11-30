import { STANDARD_PAIRS, type SiteTokens } from './tokens';

// The lan site's palette, taken from the original site (frontend/tailwind.config.ts) with the fixes AAA needs: near-black
// page, slightly lighter surface, and green as the only accent (the "Signal Path" design: no purple, orange or cyan).
// - textMuted is #a3a3b8, not the original #8888a0 (5.7:1 on the page colour).
// - surfaceRaised is #181825, a hair darker than the original #1c1c2a, which gave muted text only 6.8:1.
// - A green button is solid #22c55e (#1eb257 on hover) with dark text: the original's #16a34a to #15803d gradient gives dark
//   text 6.0:1 and 3.9:1.
// - Normal-size text uses the vivid green #22c55e. The deeper greens (#16a34a, #14532d) are for edges and glows only, which
//   carry no text and are plain values in the CSS.
// - error is a light red, #fca5a5: 9.3:1 on the raised surface and higher on the page and the panel. It is the one colour that is
//   not green, used only for form errors (the message, its bar and the edge of an invalid field).
// - lanAccent, carAccent and devAccent are the main hub's icon colours; here they are the link green, as on every site but main.
// - focus is the text colour, #f0f0f5: a white ring (with a dark gap, drawn by the CSS) shows on the page, on a surface and on
//   the green card, which no coloured ring does.
// Every pair is checked by tokens.spec.ts.
export const LAN_TOKENS: SiteTokens = {
  key: 'lan',
  colors: {
    bg: '#0a0a0f',
    surface: '#12121c',
    text: '#f0f0f5',
    textMuted: '#a3a3b8',
    link: '#22c55e',
    accent: '#22c55e',
    onAccent: '#0a0a0f',
    focus: '#f0f0f5',
    bannerBg: '#fff3bf',
    bannerText: '#3b2f00',
    lanAccent: '#22c55e',
    carAccent: '#22c55e',
    devAccent: '#22c55e',
    surfaceRaised: '#181825',
    accentDeep: '#1eb257',
    error: '#fca5a5',
  },
  pairs: STANDARD_PAIRS,
};
