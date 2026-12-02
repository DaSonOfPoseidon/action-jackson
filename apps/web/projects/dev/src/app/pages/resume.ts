import { ChangeDetectionStrategy, Component } from '@angular/core';
import { SOCIALS } from '@aj/shared';
import { RESUME_PDF } from '../data/copy';
import { RESUME, type Role, formatMonth } from '../data/resume';

// The resume as a page, and, through its print stylesheet (styles.css, @media print), the PDF at /resume.pdf: scripts/resume-pdf.sh
// opens this page with print media and saves it. On paper the header, the footer and the download button are gone, the
// full skills give way to the condensed lists (pdfSkills, pdfProjects) and the page is dark ink on white. Which parts are for the
// screen and which for paper is only CSS (.screen-only, .print-only), so the page reads whole without script.
@Component({
  selector: 'aj-resume',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <article class="resume">
      <section class="wrap page-head resume-head">
        <h1>{{ resume.contact.name }}</h1>
        <p class="tag">{{ resume.contact.title }}</p>
        <ul class="contact-line">
          <li>
            <a [href]="mailto">{{ resume.contact.email }}</a>
          </li>
          <li>{{ resume.contact.location }}</li>
          <li>
            <a [href]="github" rel="noopener">github.com/{{ resume.contact.github }}</a>
          </li>
          <li>
            <a [href]="linkedin" rel="noopener">linkedin.com/in/{{ resume.contact.linkedin }}</a>
          </li>
        </ul>
        <div class="ctas screen-only">
          <a class="btn solid" [href]="pdf.href" [attr.download]="pdf.download">{{ pdf.label }}</a>
        </div>
      </section>

      <section class="wrap" aria-labelledby="summary">
        <h2 id="summary">Summary</h2>
        <p>{{ resume.summary }}</p>
      </section>

      <section class="wrap" aria-labelledby="experience">
        <h2 id="experience">Experience</h2>
        @for (job of resume.experience; track job.company) {
          <div class="job">
            <h3>{{ job.company }}</h3>
            @for (role of job.roles; track role.title) {
              <div class="role">
                <h4>{{ role.title }}</h4>
                <p class="when">{{ roleLine(role) }}</p>
                @if (role.highlights.length) {
                  <ul class="plain">
                    @for (highlight of role.highlights; track $index) {
                      <li>{{ highlight }}</li>
                    }
                  </ul>
                }
              </div>
            }
          </div>
        }
      </section>

      <section class="wrap" aria-labelledby="education">
        <h2 id="education">Education</h2>
        @for (entry of resume.education; track entry.institution) {
          <div class="job">
            <h3>{{ entry.degree }} in {{ entry.field }}, {{ entry.institution }}</h3>
            <p class="when">{{ months(entry.startDate, entry.endDate) }}</p>
            @if (entry.description) {
              <p>{{ entry.description }}</p>
            }
          </div>
        }
      </section>

      <section class="wrap screen-only" aria-labelledby="skills">
        <h2 id="skills">Skills</h2>
        <div class="skills">
          @for (group of resume.skills; track group.category) {
            <div>
              <h3>{{ group.category }}</h3>
              <p>{{ group.skills.join(', ') }}</p>
            </div>
          }
        </div>
      </section>

      @if (resume.pdfSkills?.length) {
        <section class="wrap print-only" aria-labelledby="skills-print">
          <h2 id="skills-print">Skills</h2>
          @for (line of resume.pdfSkills; track line.label) {
            <p class="skill-line">
              <strong>{{ line.label }}:</strong> {{ line.items.join(', ') }}
            </p>
          }
        </section>
      }

      @if (resume.pdfProjects?.length) {
        <section class="wrap print-only" aria-labelledby="projects-print">
          <h2 id="projects-print">Projects</h2>
          @for (project of resume.pdfProjects; track project.name) {
            <div class="job">
              <h3>{{ project.name }}</h3>
              <p class="when">{{ project.startDate }} to {{ project.endDate }}, {{ stack(project.tech) }}</p>
              <ul class="plain">
                @for (highlight of project.highlights; track $index) {
                  <li>{{ highlight }}</li>
                }
              </ul>
            </div>
          }
        </section>
      }

      @if (resume.certifications.length) {
        <section class="wrap" aria-labelledby="certifications">
          <h2 id="certifications">Certifications</h2>
          <ul class="plain">
            @for (certification of resume.certifications; track certification.name) {
              <li>{{ certification.name }}, {{ certification.issuer }}</li>
            }
          </ul>
        </section>
      }
    </article>
  `,
})
export class ResumePage {
  protected readonly resume = RESUME;
  protected readonly pdf = RESUME_PDF;
  protected readonly mailto = `mailto:${RESUME.contact.email}`;
  protected readonly github = SOCIALS.find((s) => s.key === 'github')!.href;
  protected readonly linkedin = SOCIALS.find((s) => s.key === 'linkedin')!.href;

  // "February 2026 to Present".
  protected months(start: string, end: string): string {
    return `${formatMonth(start)} to ${formatMonth(end)}`;
  }

  // "February 2026 to Present, Columbia, MO".
  protected roleLine(role: Role): string {
    const dates = this.months(role.startDate, role.endDate);
    return role.location ? `${dates}, ${role.location}` : dates;
  }

  // The data writes a stack as "Python · FastAPI"; the page writes it with commas.
  protected stack(tech: string): string {
    return tech.replaceAll(' · ', ', ');
  }
}
