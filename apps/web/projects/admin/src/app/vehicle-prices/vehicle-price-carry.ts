import { Injectable } from '@angular/core';
import { type PartDraft, type PriceDraft } from './vehicle-price-draft';

// What the admin typed into a new entry's form while its POST was out. The page for the entry just made is a new page (another
// route), so the answer carries the newer fields and parts across the navigation, and that page puts them back over what it loads.
// Only what changed after the POST was sent is kept: a field the admin left alone shows what the API stored.
export interface PriceCarry {
  readonly draft?: PriceDraft;
  readonly parts?: readonly PartDraft[];
}

@Injectable({ providedIn: 'root' })
export class VehiclePriceCarry {
  private held: { readonly id: string; readonly carry: PriceCarry } | null = null;

  put(id: string, carry: PriceCarry): void {
    this.held = { id, carry };
  }

  // Taken once, and only by the page of the entry it was held for.
  take(id: string): PriceCarry | null {
    const held = this.held;
    if (held === null || held.id !== id) {
      return null;
    }
    this.held = null;
    return held.carry;
  }

  clear(): void {
    this.held = null;
  }
}
