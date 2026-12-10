import { CAR_SERVICES, type Option } from './options';

// The four services. Which services exist, their order, their labels and the slug of their page (/services/<value>) are the
// contract's (data/options.ts); this file only adds the copy the contract has no place for. A service the contract lists with
// no copy here throws when the module loads, and the spec says which one, so a new service cannot be half added.

export interface Faq {
  readonly question: string;
  readonly answer: string;
}

interface ServiceCopy {
  // What the job covers: the dial's lines under the name, the page's list and the structured data's description.
  readonly includes: readonly string[];
  // The short name and two or three lines the dial prints on the service's arc (the label itself is too long for it).
  readonly dial: { readonly name: string; readonly lines: readonly [string, string] | readonly [string, string, string] };
  // The one sentence of the page's description (<meta name="description">).
  readonly seoDescription: string;
  readonly faqs: readonly Faq[];
}

export interface Service extends ServiceCopy, Option {
  // The page of the service, /services/<value>.
  readonly path: string;
}

// The two answers every service page and the home page give about how a quote is made. They say only what the API does: a car
// quote is a request we price, unless the vehicle and every chosen service are on our price list and the customer says we supply the parts.
export const QUOTE_FAQ: Faq = {
  question: 'How is a quote priced?',
  answer:
    'If your vehicle and every service you choose are on our price list, and we supply the parts, the quote shows a price at once. Otherwise your quote is a request, and we price it.',
};

export const OWN_PARTS_FAQ: Faq = {
  question: 'Can I bring my own parts?',
  answer: 'Yes. Choose "I have the parts" on the quote form. That quote is a request, and we price it.',
};

const COPY: Readonly<Record<string, ServiceCopy>> = {
  'car-audio': {
    includes: ['Head units', 'Speakers', 'Amps', 'Subwoofers', 'Sound treatment'],
    dial: { name: 'Car audio', lines: ['Head units, speakers,', 'amps, subwoofers and', 'sound treatment'] },
    seoDescription: 'Car audio installs by Action Jackson Installs: head units, speakers, amps, subwoofers and sound treatment.',
    faqs: [QUOTE_FAQ, OWN_PARTS_FAQ],
  },
  'remote-start': {
    includes: ['Remote start', 'Keyless entry'],
    dial: { name: 'Remote start', lines: ['Plus keyless', 'entry'] },
    seoDescription: 'Remote start and keyless entry installs by Action Jackson Installs.',
    faqs: [QUOTE_FAQ, OWN_PARTS_FAQ],
  },
  security: {
    includes: ['Alarms', 'Trackers', 'Dash cams'],
    dial: { name: 'Security', lines: ['Alarms, trackers', 'and dash cams'] },
    seoDescription: 'Car alarm, tracker and dash cam installs by Action Jackson Installs.',
    faqs: [QUOTE_FAQ, OWN_PARTS_FAQ],
  },
  lighting: {
    includes: ['Interior lighting', 'Exterior lighting', 'Backup cameras'],
    dial: { name: 'Lighting', lines: ['Interior, exterior', 'and backup cameras'] },
    seoDescription: 'Interior and exterior lighting and backup camera installs by Action Jackson Installs.',
    faqs: [QUOTE_FAQ, OWN_PARTS_FAQ],
  },
};

export const SERVICES: readonly Service[] = CAR_SERVICES.map((option) => {
  const copy = COPY[option.value];
  if (!copy) {
    throw new Error(`contracts/car-options.json lists the service "${option.value}", which has no copy in data/services.ts`);
  }
  return { ...option, ...copy, path: `/services/${option.value}` };
});

// What a service covers as a sentence: "Head units, speakers, amps, subwoofers and sound treatment."
export function includesSentence(service: Service): string {
  const items = service.includes.map((item, index) => (index === 0 ? item : item.charAt(0).toLowerCase() + item.slice(1)));
  const text = items.length > 1 ? `${items.slice(0, -1).join(', ')} and ${items[items.length - 1]}` : items[0];
  return `${text}.`;
}

export function serviceByValue(value: unknown): Service | undefined {
  return SERVICES.find((service) => service.value === value);
}
