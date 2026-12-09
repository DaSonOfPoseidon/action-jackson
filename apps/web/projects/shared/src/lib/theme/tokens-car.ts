import { STANDARD_PAIRS, type SiteTokens } from './tokens';

// The car site's palette, the "Dash" design: the lan page colour (a near-black) with orange as the only accent. One orange,
// #fb923c, is the link, the accent and the solid panel; the hover is the paler #fdba74. Every button and panel that is filled
// with the accent has dark text (#0a0a0f), never white.
// - textMuted is #bbb3ab, a warm grey: 9.5:1 on the page colour and still 7:1 on the raised surface.
// - The dial and its edges use four oranges (#fed7aa, #fbbf24, #fb923c, #ea580c). They are shapes, never text, so they are plain
//   values in the CSS and carry no pair here.
// - focus is the text colour, #f4efe9: a light ring with a dark gap shows on the page, on both surfaces and on the orange panel.
// - error is #fca5a5, the same light red as lan: the one colour that is not orange, used only for form errors, which also carry the
//   word "Error:" so the colour is never the only sign. The forms (unit 20d) may revisit it.
// - lanAccent, carAccent and devAccent are the main hub's icon colours; here they are the link orange, as on every site but main.
// Every pair is checked by tokens.spec.ts.
export const CAR_TOKENS: SiteTokens = {
  key: 'car',
  colors: {
    bg: '#0a0a0f',
    surface: '#13111a',
    text: '#f4efe9',
    textMuted: '#bbb3ab',
    link: '#fb923c',
    accent: '#fb923c',
    onAccent: '#0a0a0f',
    focus: '#f4efe9',
    bannerBg: '#fff3bf',
    bannerText: '#3b2f00',
    lanAccent: '#fb923c',
    carAccent: '#fb923c',
    devAccent: '#fb923c',
    surfaceRaised: '#1b1823',
    accentDeep: '#fdba74',
    error: '#fca5a5',
  },
  pairs: STANDARD_PAIRS,
};
