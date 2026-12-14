// The words of the booking form (/book). They are in a file of their own, not in form-copy.ts, because the route table imports the page
// titles from form-copy.ts and so the initial bundle holds that whole module: the booking form is a lazy page, and its text stays in
// its chunk. copy.spec.ts reads this file too (the site speaks as the business, the brand is the full name, nothing promises an email).

// The booking form. A consultation is one hour; an install's length is the API's answer for the quote, never worked out here, and
// the open days appear only once it is known. Nothing here promises an email, a reminder or a time: SMTP may be off (issue #15).
export const BOOKING = {
  title: 'Appointment request',
  quoteLegend: 'Your quote',
  quoteNumber: 'Quote number',
  quoteEmail: 'Email on the quote',
  kindLegend: 'What are you booking?',
  // The names of the fields the error summary lists.
  kindLabel: 'Appointment type',
  dayLabel: 'Day',
  timeLabel: 'Time',
  // One line on each kind, keyed by the contract's value (a spec checks every kind of the contract has one).
  kindText: {
    'car-consult': 'One hour to talk through the work with us.',
    'car-install': 'The install itself. How long it takes comes from your quote.',
  } as Readonly<Record<string, string>>,
  consultLength: 'A consultation takes 1 hour.',
  lengthAsk: 'Enter your quote number and email to see how long the install takes.',
  lengthWaiting: 'Checking how long the install takes…',
  lengthRejected: 'Check the quote number and email to see how long the install takes.',
  lengthUnavailable: "We can't tell how long the install takes right now.",
  lengthLimited: 'Too many requests just now.',
  length: (duration: string) => `This install takes about ${duration}.`,
  slotLegend: 'Choose a day and a time',
  slotChooseKind: 'Choose what you are booking to see the open days. All times are Central Time.',
  slotNeedLength: 'The open days show here once we know how long the install takes. All times are Central Time.',
  earlier: 'Earlier',
  later: 'Later',
  loadingTimes: 'Loading open times…',
  tooMany: 'Too many requests just now.',
  timesUnavailable: "Open times can't be shown right now.",
  // Next to open times the edge wrote from its snapshot while the PC is down (see QUOTE.snapshotNote in form-copy.ts).
  snapshotNote: (when: string | null) => `These open times are from our last update${when ? `, ${when},` : ''} because our booking system isn't answering right now.`,
  noTimes: 'No open times in this window.',
  tryLater: ' Try the later days.',
  retry: 'Try again',
  timesLegend: (day: string) => `Start times on ${day} (Central Time)`,
  moreLegend: 'Anything else',
  phone: 'Phone',
  notes: 'Notes',
  submit: 'Book my appointment',
  sending: 'Sending…',
  quoteNumberMessage: 'Enter the 8-digit quote number.',
  kindMessage: 'Choose a consultation or an install.',
  dayMessage: 'Choose a day.',
  timeMessage: 'Choose a start time.',
  sentTitle: 'Appointment booked',
  sentReference: 'Your reference is',
  sentWithoutReference: 'Your appointment was booked.',
  sentKeep: 'Keep it, with the day and time.',
  starts: 'Starts',
  ends: 'Ends',
  home: 'Back to the home page',
} as const;
