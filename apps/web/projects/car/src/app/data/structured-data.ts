import { canonicalUrl } from '@aj/shared';
import type { Faq, Service } from './services';
import { SERVICES } from './services';

// The structured data (schema.org JSON-LD), built from the same constants as the visible pages. The business has no street
// address or service area to name yet (Jackson has not written them), so none is invented.

const url = (path: string): string => canonicalUrl('car', path);

const BUSINESS_NAME = 'Action Jackson Car Audio & Remote Start';

export function localBusiness(): Record<string, unknown> {
  return {
    '@context': 'https://schema.org',
    '@type': 'LocalBusiness',
    name: BUSINESS_NAME,
    description: 'Car audio, remote start, security and lighting installs.',
    url: url('/'),
    serviceType: SERVICES.map((service) => service.label),
  };
}

export function serviceSchema(service: Service): Record<string, unknown> {
  return {
    '@context': 'https://schema.org',
    '@type': 'Service',
    name: service.label,
    description: `${service.seoDescription} Covers: ${service.includes.join(', ').toLowerCase()}.`,
    url: url(service.path),
    provider: { '@type': 'LocalBusiness', name: BUSINESS_NAME, url: url('/') },
  };
}

export function breadcrumbList(service: Service): Record<string, unknown> {
  return {
    '@context': 'https://schema.org',
    '@type': 'BreadcrumbList',
    itemListElement: [
      { '@type': 'ListItem', position: 1, name: 'Home', item: url('/') },
      { '@type': 'ListItem', position: 2, name: 'Services' },
      { '@type': 'ListItem', position: 3, name: service.label, item: url(service.path) },
    ],
  };
}

export function faqPage(faqs: readonly Faq[]): Record<string, unknown> {
  return {
    '@context': 'https://schema.org',
    '@type': 'FAQPage',
    mainEntity: faqs.map((faq) => ({
      '@type': 'Question',
      name: faq.question,
      acceptedAnswer: { '@type': 'Answer', text: faq.answer },
    })),
  };
}
