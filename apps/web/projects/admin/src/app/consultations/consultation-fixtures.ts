// Answers of the consultation API, for the specs of this folder and the pages.
import { type ConsultationDetail, type ConsultationListItem, type ConsultationStatus } from './consultation-models';

// The updatedAt of the fixtures' detail: the version a save is made against.
export const UPDATED = '2026-11-20T21:30:00+00:00';

export function listItem(overrides: Partial<ConsultationListItem> = {}): ConsultationListItem {
  return {
    site: 'lan',
    requestNumber: '12345678',
    name: 'Jane Smith',
    email: 'jane@example.test',
    phone: '(555) 123-4567',
    status: 'New',
    createdAt: '2026-11-20T21:30:00+00:00',
    ...overrides,
  };
}

export function detail(overrides: Partial<ConsultationDetail> = {}): ConsultationDetail {
  return {
    site: 'lan',
    requestNumber: '12345678',
    name: 'Jane Smith',
    email: 'jane@example.test',
    phone: '(555) 123-4567',
    status: 'New',
    message: null,
    adminNotes: null,
    createdAt: '2026-11-20T21:30:00+00:00',
    updatedAt: '2026-11-20T21:30:00+00:00',
    details: {
      squareFootage: '1,500 - 2,500 sq ft',
      isp: 'Cox',
      currentIssues: ['Weak WiFi', 'Dead zones'],
      interestedServices: ['Networking', 'Cameras'],
      interestedPackage: null,
      car: null,
    },
    allowedStatuses: ['Contacted', 'ConsultationScheduled', 'Quoted', 'Booked', 'Completed', 'Closed'],
    ...overrides,
  };
}

// A car customer's request: the lan parts are none and the car part has the vehicle, the services and the message.
export function carDetail(overrides: Partial<ConsultationDetail> = {}): ConsultationDetail {
  return detail({
    site: 'car',
    requestNumber: '87654321',
    name: 'Keisha Whitfield',
    details: {
      squareFootage: null,
      isp: null,
      currentIssues: [],
      interestedServices: [],
      interestedPackage: null,
      car: {
        vehicle: { year: 2019, make: 'Ford', model: 'F-150', trim: 'XLT' },
        interestedServices: ['Car audio', 'Remote start'],
        message: 'Two subs <b>please</b>',
      },
    },
    ...overrides,
  });
}

export const problem = (status: number, extra: object = {}) => ({ type: 'about:blank', title: 'Problem', status, ...extra });

export const ALL: readonly ConsultationStatus[] = ['New', 'Contacted', 'ConsultationScheduled', 'Quoted', 'Booked', 'Completed', 'Closed'];
