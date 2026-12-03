import { SOCIALS } from '@aj/shared';
import { RESUME, currentRole, graduating, type Resume } from './resume';

// The home page's JSON-LD: Jackson as a Person. All of it comes from resume.json and the shared public profiles; the URLs
// are public facts. `<` is escaped by useJsonLd, so none of it can end the script element.
export function person(resume: Resume = RESUME): Record<string, unknown> {
  const role = currentRole(resume);
  const degree = graduating(resume);
  const profiles = SOCIALS.filter((social) => social.key !== 'email').map((social) => social.href);
  return {
    '@context': 'https://schema.org',
    '@type': 'Person',
    name: resume.contact.name,
    jobTitle: resume.contact.title,
    url: `https://${resume.contact.website}`,
    email: resume.contact.email,
    sameAs: profiles,
    ...(role ? { worksFor: { '@type': 'Organization', name: role.company } } : {}),
    ...(degree ? { alumniOf: { '@type': 'CollegeOrUniversity', name: degree.institution } } : {}),
  };
}
