import carOptions from '@contracts/car-options.json';

// The car forms' option lists and limits, from the file the API embeds too (contracts/car-options.json). They exist only there:
// a value, label or limit edited in this app would drift from what the API accepts (docs/pitfalls.md, "Status lists that
// disagree"). `value` is what the API takes, `label` is what the page shows.
export interface Option {
  readonly value: string;
  readonly label: string;
}

// The four services, in the contract's order. The quote and the consultation list the same four.
export const CAR_SERVICES: readonly Option[] = carOptions.quote.services;

// The services a consultation request may name (the contract lists them apart from the quote's, with the same four today).
export const CONSULTATION_SERVICES: readonly Option[] = carOptions.consultation.interestedServices;

// Who supplies the parts: the quote's equipment answer.
export const CAR_EQUIPMENT: readonly Option[] = carOptions.quote.equipment;

// The one kind of car quote.
export const CAR_QUOTE_KIND: string = carOptions.quote.kinds[0].value;

// The equipment answer that can be priced at once. Any other answer is always a request (the API's rule, Core's VehiclePricing);
// a spec checks the contract still lists this value.
export const WE_SUPPLY = 'we-supply';

// What can be booked, in the contract's order: a consultation and an install. A spec checks the two values below are in it.
export const BOOKING_KINDS: readonly Option[] = carOptions.booking.kinds;
export const CAR_CONSULT = 'car-consult';
export const CAR_INSTALL = 'car-install';

export const CAR_LIMITS = carOptions.limits;
