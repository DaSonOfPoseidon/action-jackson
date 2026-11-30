// The icons the frame draws, as SVG paths on a 24-unit grid (stroke 1.75, round caps), in place of the original's
// FontAwesome kit (a third-party script, which this site does not load). Each icon is a list of path "d" strings, drawn
// by Icon (ui/icon.ts) as decoration: aria-hidden, never the only carrier of a meaning.

export const ICONS = {
  'chevron-down': ['M6 9l6 6 6-6'],
  menu: ['M4 6h16', 'M4 12h16', 'M4 18h16'],
  close: ['M6 6l12 12', 'M18 6L6 18'],
} as const satisfies Record<string, readonly string[]>;

export type IconName = keyof typeof ICONS;
