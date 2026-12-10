import { Injectable, inject } from '@angular/core';
import { type ApiProblem, ApiClient } from '@aj/shared';
import { firstValueFrom } from 'rxjs';
import { type ConsultationFailure, type Outcome, failureOf } from '../consultations/consultation-api';
import { type BuilderItem } from '../quotes/quote-models';
import { QuoteApi } from '../quotes/quote-api';
import {
  type VehiclePriceDetail,
  type VehiclePriceFilters,
  type VehiclePriceList,
  isVehiclePriceId,
  parseVehiclePriceDetail,
  parseVehiclePriceList,
} from './vehicle-price-models';

const UNREADABLE_ANSWER = 'The admin got an answer it could not read.';
const CHANGE_FAILED = 'This price changed since you opened it; reload it.';
const UNREADABLE_CHANGE = 'The change could not be read. Reload the price and try again.';
const PART_PATH = /^parts\[(\d+)\]\.(catalogItemId|quantity)$/;

// The JSON paths the entry form has a place for: each field, the parts list as a whole, and the version.
export const PRICE_FIELDS = ['make', 'model', 'yearFrom', 'yearTo', 'service', 'laborHours', 'installMinutesAdjust', 'parts', 'expectedUpdatedAt'] as const;

// The key a 400 about one part is said under (the part's catalog item, not its position, so an edit made while the save was out
// cannot move the message to another part).
export function partKey(catalogItemId: string): string {
  return `part:${catalogItemId}`;
}

// The admin's calls for the car site's vehicle price list. Every call is a user action in the browser (the admin is client-rendered).
// The id comes from the address bar: a value that cannot name an entry is "not found" without a call. The site is always car: the
// list belongs to it alone.
@Injectable({ providedIn: 'root' })
export class VehiclePriceApi {
  private readonly api = inject(ApiClient);
  private readonly quotes = inject(QuoteApi);

  async list(filters: VehiclePriceFilters): Promise<Outcome<VehiclePriceList>> {
    const params: Record<string, string> = {};
    if (filters.service !== '') {
      params['service'] = filters.service;
    }
    if (filters.active !== 'all') {
      params['active'] = filters.active;
    }
    if (filters.q.trim()) {
      params['q'] = filters.q.trim();
    }
    return this.call(() => this.api.get<unknown>('car/vehicle-prices', params), parseVehiclePriceList, []);
  }

  async get(id: string): Promise<Outcome<VehiclePriceDetail>> {
    if (!isVehiclePriceId(id)) {
      return { kind: 'not-found' };
    }
    return this.call(() => this.api.get<unknown>(`car/vehicle-prices/${id}`), parseVehiclePriceDetail, []);
  }

  // `sent` is the catalog item ids of the parts in the order sent, so a 400 about a part can say which part.
  async create(body: Readonly<Record<string, unknown>>, sent: readonly string[]): Promise<Outcome<VehiclePriceDetail>> {
    return this.call(() => this.api.post<unknown>('car/vehicle-prices', body), parseVehiclePriceDetail, sent);
  }

  async save(id: string, body: Readonly<Record<string, unknown>>, sent: readonly string[]): Promise<Outcome<VehiclePriceDetail>> {
    if (!isVehiclePriceId(id)) {
      return { kind: 'not-found' };
    }
    return this.call(() => this.api.put<unknown>(`car/vehicle-prices/${id}`, body), parseVehiclePriceDetail, sent);
  }

  async setActive(id: string, isActive: boolean, expectedUpdatedAt: string): Promise<Outcome<VehiclePriceDetail>> {
    if (!isVehiclePriceId(id)) {
      return { kind: 'not-found' };
    }
    return this.call(() => this.api.patch<unknown>(`car/vehicle-prices/${id}/active`, { isActive, expectedUpdatedAt }), parseVehiclePriceDetail, []);
  }

  async remove(id: string, expectedUpdatedAt: string): Promise<Outcome<true>> {
    if (!isVehiclePriceId(id)) {
      return { kind: 'not-found' };
    }
    return this.call(() => this.api.delete<unknown>(`car/vehicle-prices/${id}`, { expectedUpdatedAt }), () => true as const, []);
  }

  // The car catalog items that may be a part: active, not a deposit (the quote builder's own list, the same rule the API checks a
  // part against).
  async builderItems(): Promise<Outcome<readonly BuilderItem[]>> {
    const result = await this.quotes.builder('car');
    return result.kind === 'ok' ? { kind: 'ok', value: result.value.items } : result;
  }

  private async call<T>(request: () => ReturnType<ApiClient['get']>, parse: (body: unknown) => T | null, sent: readonly string[]): Promise<Outcome<T>> {
    let body: unknown;
    try {
      body = await firstValueFrom(request());
    } catch (error) {
      const problem = error as ApiProblem;
      if (problem.status === 400) {
        return invalidFailure(problem, sent);
      }
      const failed = failureOf(problem, []);
      // The default sentence of a 409 talks about a request; this is a price.
      return failed.kind === 'conflict' && problem.detail === undefined ? { kind: 'conflict', detail: CHANGE_FAILED } : failed;
    }
    const value = parse(body);
    return value === null ? { kind: 'failed', detail: UNREADABLE_ANSWER } : { kind: 'ok', value };
  }
}

// A 400 said field by field: the API's messages are fixed sentences keyed by the JSON path of the field ("yearFrom",
// "parts[2].quantity"). A field of the form keeps its messages; a part's go under that part (by the item that was sent at that
// position) and anything the page has no place for is said once in general words. A part the sent list does not have is said with
// its position, never dropped.
function invalidFailure(problem: ApiProblem, sent: readonly string[]): ConsultationFailure {
  const byField: Record<string, string[]> = {};
  const other: string[] = [];
  const put = (key: string, message: string): void => {
    const list = (byField[key] ??= []);
    if (!list.includes(message)) {
      list.push(message);
    }
  };
  let unplaced = false;
  for (const [path, messages] of Object.entries(problem.errors ?? {})) {
    const part = PART_PATH.exec(path);
    if (part) {
      const catalogItemId = sent[Number(part[1])];
      for (const message of messages) {
        if (catalogItemId === undefined) {
          const text = `${path}: ${message}`;
          if (!other.includes(text)) {
            other.push(text);
          }
        } else {
          put(partKey(catalogItemId), message);
        }
      }
    } else if ((PRICE_FIELDS as readonly string[]).includes(path)) {
      for (const message of messages) {
        put(path, message);
      }
    } else {
      unplaced = true;
    }
  }
  if (unplaced || (Object.keys(byField).length === 0 && other.length === 0)) {
    other.push(UNREADABLE_CHANGE);
  }
  return { kind: 'invalid', byField, other };
}
