import { RESUME } from './resume';
import { person } from './structured-data';

describe('the Person JSON-LD', () => {
  it('names Jackson, his job title, his site, his email, his profiles, his employer and his university', () => {
    expect(person()).toEqual({
      '@context': 'https://schema.org',
      '@type': 'Person',
      name: 'Jackson Keithley',
      jobTitle: 'Full-Stack Developer & Automation Engineer',
      url: 'https://dev.actionjacksoninstalls.com',
      email: RESUME.contact.email,
      sameAs: ['https://github.com/DaSonOfPoseidon', 'https://www.linkedin.com/in/jackson-keithley-115582213/'],
      worksFor: { '@type': 'Organization', name: 'Socket Fiber' },
      alumniOf: { '@type': 'CollegeOrUniversity', name: 'University of Missouri' },
    });
  });

  it('leaves out an employer or a university the data does not have', () => {
    const bare = person({ ...RESUME, experience: [], education: [] });
    expect(bare).not.toHaveProperty('worksFor');
    expect(bare).not.toHaveProperty('alumniOf');
  });
});
