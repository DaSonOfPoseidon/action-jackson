import carOptions from '@contracts/car-options.json';

// The car forms' option lists, from the file the API embeds too (contracts/car-options.json). The services exist only there:
// a value or label edited in this app would drift from what the API accepts (docs/pitfalls.md, "Status lists that
// disagree"). `value` is what the API takes, `label` is what the page shows.
export interface Option {
  readonly value: string;
  readonly label: string;
}

// The four services, in the contract's order. The quote and the consultation list the same four.
export const CAR_SERVICES: readonly Option[] = carOptions.quote.services;
