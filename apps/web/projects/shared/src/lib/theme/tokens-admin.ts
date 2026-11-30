import { STANDARD_PAIRS, type SiteTokens } from './tokens';

// The admin's own theme, set in unit 15a. It shares nothing with the public sites' palettes: lan is green, dev purple and car
// orange, and the admin is none of those, nor the sites' near-black set. It is a calm, dense working tool: neutral surfaces
// and one blue accent family. (Not slate with petrol blue, which was turned down.) The one place a site's colour appears
// is the site badge on a row, always with the site's word on it: lanAccent and carAccent are those two colours, AAA on the
// surface the badge sits on. devAccent is unused here (no admin row belongs to dev) and is the accent.
// Two variants were drawn with the same layout; the one chosen is ADMIN_TOKENS. Every pair of both is checked by tokens.spec.ts.
//
// paper: light, "ledger paper". A warm grey page, white surfaces, near-black ink and a deep cobalt that carries 7:1 text on
//   white and white text on itself. Error is a dark red.
// graphite: dark. A true neutral charcoal page and surfaces, off-white ink and a soft sky blue (dark text on it, and a lighter
//   blue on hover). Error is a light red.
const PAPER: SiteTokens = {
  key: 'admin',
  colors: {
    bg: '#f3f2ee',
    surface: '#fdfdfb',
    text: '#1a1a1c',
    textMuted: '#4a4a50',
    link: '#163d9f',
    accent: '#163d9f',
    onAccent: '#fdfdfb',
    focus: '#1a1a1c',
    bannerBg: '#dde6fb',
    bannerText: '#0f2557',
    lanAccent: '#0d5a2a',
    carAccent: '#8f3508',
    devAccent: '#163d9f',
    surfaceRaised: '#ecebe6',
    accentDeep: '#10307f',
    error: '#8f1010',
  },
  pairs: STANDARD_PAIRS,
};

const GRAPHITE: SiteTokens = {
  key: 'admin',
  colors: {
    bg: '#181818',
    surface: '#1e1e1e',
    text: '#f2f2f0',
    textMuted: '#c0c0bc',
    link: '#8cbcff',
    accent: '#8cbcff',
    onAccent: '#10131a',
    focus: '#f2f2f0',
    bannerBg: '#1e3358',
    bannerText: '#e3eeff',
    lanAccent: '#22c55e',
    carAccent: '#fb923c',
    devAccent: '#8cbcff',
    surfaceRaised: '#272727',
    accentDeep: '#a9cdff',
    error: '#ffb3a8',
  },
  pairs: STANDARD_PAIRS,
};

export const ADMIN_VARIANTS = { paper: PAPER, graphite: GRAPHITE } as const;

export const ADMIN_TOKENS: SiteTokens = ADMIN_VARIANTS.paper;
