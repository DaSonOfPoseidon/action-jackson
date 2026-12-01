import { STANDARD_PAIRS, type SiteTokens } from './tokens';

// The admin's own theme, "graphite", set in unit 15a. It shares nothing with the public sites' palettes: lan is green, dev purple
// and car orange, and the admin is none of those, nor the sites' near-black set. It is a calm, dense working tool: a true neutral
// charcoal page and surfaces, off-white ink and one soft sky blue as its only accent (dark text on the blue, and a lighter blue
// on hover). Not slate with petrol blue, which was turned down. Error is a light red.
// The one place a site's colour appears is the site badge on a row, always with the site's word on it: lanAccent and carAccent
// are those two colours, AAA on the surface the badge sits on. devAccent is unused here (no admin row belongs to dev) and is the
// accent. Every pair is checked by tokens.spec.ts. The light palette ("paper") is in issue #51, with the light/dark toggle.
export const ADMIN_TOKENS: SiteTokens = {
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
