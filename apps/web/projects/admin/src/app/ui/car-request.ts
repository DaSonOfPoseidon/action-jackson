// What a car customer sent, as the admin API gives it (the car part of a consultation's details or of a quote's request). It is
// only parsed and put into words here: the labels of the services and the equipment are the API's (the contract's), and the
// vehicle is joined into one line the way the customer would say it.

export interface CarVehicle {
  readonly year: number | null;
  readonly make: string | null;
  readonly model: string | null;
  readonly trim: string | null;
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

export function text(value: unknown): string | null {
  return typeof value === 'string' ? value : null;
}

// Only the strings of a list; anything else is none.
export function textList(value: unknown): readonly string[] {
  return Array.isArray(value) ? value.filter((entry): entry is string => typeof entry === 'string') : [];
}

export function parseCarVehicle(value: unknown): CarVehicle | null {
  if (!isRecord(value)) {
    return null;
  }
  const year = value['year'];
  return {
    year: typeof year === 'number' && Number.isFinite(year) ? year : null,
    make: text(value['make']),
    model: text(value['model']),
    trim: text(value['trim']),
  };
}

// "2019 Ford F-150 XLT": only what was given, or null when nothing was.
export function vehicleText(vehicle: CarVehicle | null): string | null {
  if (!vehicle) {
    return null;
  }
  const parts = [vehicle.year === null ? null : String(vehicle.year), vehicle.make, vehicle.model, vehicle.trim].filter(
    (part): part is string => part !== null && part.trim() !== '',
  );
  return parts.length > 0 ? parts.join(' ') : null;
}

export interface CarConsultationRequest {
  readonly vehicle: CarVehicle | null;
  readonly interestedServices: readonly string[];
  readonly message: string | null;
}

export interface CarQuoteRequest {
  readonly vehicle: CarVehicle | null;
  readonly services: readonly string[];
  readonly equipment: string | null;
  readonly description: string | null;
}

// A lan record has no car part (null), and a car part of another shape is none, never a page that renders undefined.
export function parseCarConsultation(value: unknown): CarConsultationRequest | null {
  if (!isRecord(value)) {
    return null;
  }
  return {
    vehicle: parseCarVehicle(value['vehicle']),
    interestedServices: textList(value['interestedServices']),
    message: text(value['message']),
  };
}

export function parseCarQuote(value: unknown): CarQuoteRequest | null {
  if (!isRecord(value)) {
    return null;
  }
  return {
    vehicle: parseCarVehicle(value['vehicle']),
    services: textList(value['services']),
    equipment: text(value['equipment']),
    description: text(value['description']),
  };
}
