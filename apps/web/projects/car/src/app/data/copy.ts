import { OWN_PARTS_FAQ, type Faq } from './services';

// The words of the home, about and holding pages. Where Jackson has not written the text, a visible PLACEHOLDER marks it: the
// page shows the word PLACEHOLDER (as a chip) where this file has the marker below. Nothing here is computed, and nothing
// promises an email or a time: a car quote is a request Jackson prices, unless the vehicle is on his price list and we supply
// the parts, and then it is priced at once.

// What stands in for a piece of text Jackson has not written yet. Templates split on it to show it as a chip.
export const PLACEHOLDER = 'PLACEHOLDER';

export const HOME_META = {
  description: 'Car audio, remote start, security and lighting installs by Action Jackson.',
} as const;

export const HOME = {
  headline: 'Make the drive yours.',
  lede: `Car audio, remote start, security and lighting for your vehicle. ${PLACEHOLDER} one line on where Jackson works.`,
  servicesHeading: 'What we install',
  ballpark: 'Ballpark price, before parts.',
  quoteHeading: 'Start with the car.',
  pricedAtOnce: {
    title: 'Priced at once',
    text: "Your vehicle is on Jackson's price list and we supply the parts. The quote shows a price right away.",
  },
  request: {
    title: 'A request',
    text: 'Anything else. Your quote goes to Jackson as a request, and he prices it. With a quote number you can book a consultation or the install.',
  },
  faqHeading: 'Questions',
} as const;

export const BOOKING_FAQ: Faq = {
  question: 'Do I need a quote before I book?',
  answer: 'Yes. Booking a consultation or an install asks for your quote number, so start with a quote.',
};

export const WHO_FAQ: Faq = {
  question: 'Who does the work?',
  answer: `${PLACEHOLDER} A short line about Jackson and the shop.`,
};

export const PRICE_LIST_FAQ: Faq = {
  question: 'Is my vehicle on the price list?',
  answer:
    'The quote form tells you. If it is, and we supply the parts, you see the price right away. If it is not, the quote goes to Jackson as a request.',
};

export const HOME_FAQS: readonly Faq[] = [OWN_PARTS_FAQ, PRICE_LIST_FAQ, BOOKING_FAQ, WHO_FAQ];

export const ABOUT_META = {
  title: 'About',
  description: 'About Action Jackson Car Audio & Remote Start: who does the work and where.',
} as const;

export const ABOUT = {
  headline: 'About the shop.',
  paragraphs: [
    `${PLACEHOLDER} A few lines about Jackson: who he is, and how he came to install car audio and remote start.`,
    `${PLACEHOLDER} Where the work is done and which areas he serves.`,
  ],
  quoteLine: "A quote is a request Jackson prices, unless your vehicle is on his price list and we supply the parts: then it is priced at once.",
} as const;

// The three form pages are holding pages until the forms are built (unit 20d): each says so and links to the others.
export interface HoldingPage {
  readonly path: string;
  readonly title: string;
  readonly description: string;
  readonly headline: string;
  readonly text: string;
}

export const HOLDING_PAGES: readonly HoldingPage[] = [
  {
    path: 'get-started',
    title: 'Get started',
    description: 'Ask Action Jackson a question about a car audio, remote start, security or lighting install.',
    headline: 'Get started.',
    text: `The consultation request form is not ready yet. ${PLACEHOLDER} the form comes in a later update.`,
  },
  {
    path: 'quote',
    title: 'Get a quote',
    description: 'Ask for a quote for a car audio, remote start, security or lighting install from Action Jackson.',
    headline: 'Get a quote.',
    text: `The quote form is not ready yet. ${PLACEHOLDER} the form comes in a later update.`,
  },
  {
    path: 'book',
    title: 'Book an appointment',
    description: 'Book a consultation or an install with Action Jackson, with the number of your quote.',
    headline: 'Book an appointment.',
    text: `The booking page is not ready yet. ${PLACEHOLDER} the page comes in a later update.`,
  },
];

export const NOT_FOUND = { headline: 'Page not found', text: 'That page does not exist on this site.' } as const;
