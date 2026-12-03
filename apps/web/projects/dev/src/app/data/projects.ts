import projectsJson from './projects.json';

// The portfolio's projects, from projects.json (copied from the original site's frontend/data/projects.json, which is
// frozen and deleted in the last unit of #1: nothing imports across from it). The accessors below are the one place that
// decides how a project is described, so the home page, the list, and a project's own page agree.

export interface ProjectLinks {
  readonly github?: string;
  readonly live?: string;
  readonly docs?: string;
}

export interface Project {
  readonly slug: string;
  readonly title: string;
  readonly tagline: string;
  readonly description: string;
  readonly stack: readonly string[];
  readonly features: readonly string[];
  readonly links: ProjectLinks;
  readonly tags: readonly string[];
  readonly highlighted: boolean;
  // The code is not public: no link to it is shown at all.
  readonly isPrivate?: boolean;
}

export const PROJECTS: readonly Project[] = projectsJson as readonly Project[];

// The kind of a project, in words, and the order the projects page groups them in.
export type Kind = 'Built at work' | 'Personal' | 'Homelab' | 'Coursework';
export const KIND_ORDER: readonly Kind[] = ['Built at work', 'Personal', 'Homelab', 'Coursework'];

// Exactly one of these tags is on every project; the others in `tags` (web, desktop, tool, mobile) say what it is made of.
const KIND_BY_TAG: Readonly<Record<string, Kind>> = {
  professional: 'Built at work',
  personal: 'Personal',
  infrastructure: 'Homelab',
  school: 'Coursework',
};

export function kindWord(project: Project): Kind {
  const kinds = project.tags.filter((tag) => Object.hasOwn(KIND_BY_TAG, tag)).map((tag) => KIND_BY_TAG[tag]);
  if (kinds.length !== 1) {
    throw new Error(`project "${project.slug}" needs exactly one kind tag (professional, personal, infrastructure or school), has ${kinds.length}`);
  }
  return kinds[0];
}

export type Access = 'Private code' | 'Live site and source' | 'Source on GitHub';

export function accessWord(project: Project): Access {
  if (project.isPrivate) {
    return 'Private code';
  }
  return project.links.live ? 'Live site and source' : 'Source on GitHub';
}

// A private project has no GitHub link at all, whatever its data holds.
export function githubUrl(project: Project): string | undefined {
  return project.isPrivate ? undefined : project.links.github;
}

export function liveUrl(project: Project): string | undefined {
  return project.links.live;
}

// A slug from the address is untrusted: only an own slug of the list is a project (never an inherited name).
export function projectBySlug(slug: string | null | undefined): Project | undefined {
  return slug ? PROJECTS.find((project) => project.slug === slug) : undefined;
}

export function highlighted(): readonly Project[] {
  return PROJECTS.filter((project) => project.highlighted);
}

export function others(): readonly Project[] {
  return PROJECTS.filter((project) => !project.highlighted);
}

export interface ProjectGroup {
  readonly kind: Kind;
  readonly projects: readonly Project[];
}

// The projects grouped by kind word, in KIND_ORDER, each group in file order; a kind with no project has no group.
export function groupedByKind(projects: readonly Project[] = PROJECTS): readonly ProjectGroup[] {
  return KIND_ORDER.map((kind) => ({ kind, projects: projects.filter((project) => kindWord(project) === kind) })).filter((group) => group.projects.length > 0);
}
