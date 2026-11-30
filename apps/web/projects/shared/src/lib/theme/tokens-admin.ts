import { STANDARD_PAIRS, type SiteTokens } from './tokens';

// Placeholder palette for the admin app until its design unit (20). Every pair is checked by tokens.spec.ts.
export const ADMIN_TOKENS: SiteTokens = {
  key: 'admin',
  colors: {
    bg: '#ffffff',
    surface: '#f2f4f7',
    text: '#101828',
    textMuted: '#344054',
    link: '#1b3a6b',
    accent: '#1b3a6b',
    onAccent: '#ffffff',
    focus: '#1d4ed8',
    bannerBg: '#fff3bf',
    bannerText: '#3b2f00',
    lanAccent: '#1b3a6b',
    carAccent: '#1b3a6b',
    devAccent: '#1b3a6b',
    surfaceRaised: '#f2f4f7',
    accentDeep: '#1b3a6b',
    // A dark red: the sign-in's error messages and invalid-field edges (8.7:1 on the page, 7.9:1 on the surface).
    error: '#912018',
  },
  pairs: STANDARD_PAIRS,
};
