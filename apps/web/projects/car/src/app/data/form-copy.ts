// The words of the three car forms and their pages (/get-started, /quote and /book; the booking form's own words are in booking-copy.ts). They live here, with the rest of the car copy, so
// copy.spec.ts reads all of them: the site speaks as the business (we, us, our), the brand is only ever the full "Action Jackson
// Installs", and nothing here promises an email, a reply time or a free service. The success copy says only what the API does: a
// number is made, and we follow up. SMTP may be off (issue #15), so no sentence says an email was sent.

export const GET_STARTED_PAGE = {
  title: 'Get started',
  description: 'Ask Action Jackson Installs a question about a car audio, remote start, security or lighting install.',
  headline: 'Get started.',
  lede: "Tell us about your vehicle and what you're looking for.",
  aside: 'Know what you want done?',
  asideLink: 'Get a quote',
} as const;

export const QUOTE_PAGE = {
  title: 'Get a quote',
  description: 'Ask for a quote for a car audio, remote start, security or lighting install from Action Jackson Installs.',
  headline: 'Get a quote.',
  lede: 'Tell us about your vehicle and what you want done. If we can price it, you see the price as you go. If not, it comes to us as a request, and we price it.',
  aside: 'Not sure what you need?',
  asideLink: 'Ask us a question',
} as const;

// The labels the two forms share.
export const FIELDS = {
  requiredStart: 'Fields marked',
  requiredEnd: 'are required.',
  asterisk: 'with an asterisk',
  optional: '(optional)',
  name: 'Name',
  email: 'Email',
  phone: 'Phone',
  year: 'Year',
  make: 'Make',
  model: 'Model',
  trim: 'Trim',
  contactLegend: 'Contact information',
  vehicleLegend: 'Your vehicle',
  yearHint: 'Four digits.',
  honeypot: 'Leave this field blank',
  needsScript: 'This form switches on once the page has loaded, and it needs JavaScript. Without it, email',
} as const;

export const MESSAGES = {
  // The one sentence for an error that belongs to no field of the form (an unreadable body, the trap field, a path this page
  // doesn't have). The API's own text for it, and its key, are never shown.
  otherError: 'Part of your request could not be accepted. Check your answers and send it again.',
  name: 'Enter your name.',
  email: 'Enter your email address.',
  emailShape: 'Enter a valid email address.',
  make: 'Enter the make.',
  model: 'Enter the model.',
  service: 'Choose at least one service.',
  equipment: 'Tell us who supplies the parts.',
  year: (min: number, max: number) => `Enter a year from ${min} to ${max}.`,
  length: (max: number) => `Use at most ${max} characters.`,
  contact: (address: string) => `You can also email ${address}.`,
} as const;

export const CONSULTATION = {
  title: 'Consultation request',
  servicesLegend: 'Services you are interested in',
  servicesHint: 'Choose at least one.',
  messageLegend: 'Anything else we should know',
  messageLabel: 'Your message',
  submit: 'Send my request',
  sending: 'Sending…',
  sentTitle: 'Request received',
  sentNumber: 'Your request number is',
  sentKeep: 'Keep it for your records.',
  sentWithoutNumber: 'Your request was received.',
  sentNext: "We'll look over your request and be in touch.",
  quoteLine: 'Know what you want done?',
  quoteLink: 'Get a quote',
  home: 'Back to the home page',
} as const;

// What a form says when the edge kept the request while the PC is down (an answer queued with X-Queued: true). It is the one place the car copy
// promises an email, and only for the day the booking system is back: copy.spec.ts holds these words, and the other copy to its own rule.
export const QUEUED = {
  consultation: "We have your request. Our booking system isn't answering right now, so we'll email you once it's back.",
} as const;

export const QUOTE = {
  title: 'Quote request',
  servicesLegend: 'What do you want done?',
  servicesHint: 'Choose one to four services.',
  equipmentLegend: 'Who supplies the parts?',
  descriptionLegend: 'Tell us more',
  descriptionLabel: 'What you want installed',
  submit: 'Get my quote',
  sending: 'Sending…',
  priceHeading: 'Your price',
  priceNone: 'Enter your vehicle, choose a service and tell us who supplies the parts to see the price.',
  priceUpdating: 'Updating the price…',
  priceUnavailable: "The price can't be shown right now.",
  priceRetry: 'Try again',
  priceRequest: 'This one comes to us as a request, and we price it. Send it and we will follow up.',
  priceOwnParts: 'A quote with your own parts, or with parts you are not sure about, is always a request.',
  // Under an answer the edge wrote from its snapshot while the PC is down: `when` is the snapshot's time as the customer reads it
  // (Chicago, "... Central Time"), or null when the edge's header was not in its form. It says nothing else about the answer.
  snapshotNote: (when: string | null) => `This answer is from our last update${when ? `, ${when},` : ''} because our booking system wasn't answering when we checked.`,
  subtotal: 'Subtotal',
  total: 'Total',
  deposit: 'Deposit',
  sentTitle: 'Quote created',
  sentNumber: 'Your quote number is',
  sentKeep: 'Keep it: you need it to book an appointment.',
  sentWithoutNumber: 'Your quote was created.',
  sentRequest: 'Your quote is a request. We price it, and will follow up.',
  book: 'Book an appointment',
  home: 'Back to the home page',
} as const;

export const BOOK_PAGE = {
  title: 'Book an appointment',
  description: 'Book a consultation or an install with Action Jackson Installs, with the number of your quote.',
  headline: 'Book an appointment.',
  lede: 'Pick a day and a time for a consultation or your install. You need the number of your quote.',
  aside: "Don't have a quote number yet?",
  asideLink: 'Get a quote',
} as const;
