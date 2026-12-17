import { type Routes } from '@angular/router';
import { NotFound } from '@aj/shared';
import { signedInGuard, signedOutGuard } from './session/guards';
import { Home } from './pages/home';

const SUFFIX = 'Action Jackson Admin';

// The admin is client-rendered, and every page but the sign-in page needs a session. An unknown path is no exception: a
// visitor with no session is sent to sign in first, so the admin's paths are not told to anyone who is not signed in.
// The sign-in page is loaded when opened: it brings Angular's forms package, which the home page does not need.
export const routes: Routes = [
  {
    path: 'login',
    canActivate: [signedOutGuard],
    loadComponent: () => import('./pages/login').then((m) => m.Login),
    title: `Sign in · ${SUFFIX}`,
  },
  {
    path: '',
    canActivate: [signedInGuard],
    children: [
      { path: '', component: Home, title: `Home · ${SUFFIX}` },
      {
        path: 'consultations',
        loadComponent: () => import('./consultations/consultation-list').then((m) => m.ConsultationList),
        title: `Consultations · ${SUFFIX}`,
      },
      {
        path: 'consultations/:site/:requestNumber',
        loadComponent: () => import('./consultations/consultation-detail').then((m) => m.ConsultationDetailPage),
        title: `Consultation request · ${SUFFIX}`,
      },
      {
        path: 'quotes',
        loadComponent: () => import('./quotes/quote-list').then((m) => m.QuoteList),
        title: `Quotes · ${SUFFIX}`,
      },
      {
        path: 'quotes/:site/:quoteNumber',
        loadComponent: () => import('./quotes/quote-detail').then((m) => m.QuoteDetailPage),
        title: `Quote · ${SUFFIX}`,
      },
      {
        path: 'invoices',
        loadComponent: () => import('./invoices/invoice-list').then((m) => m.InvoiceList),
        title: `Invoices · ${SUFFIX}`,
      },
      {
        path: 'invoices/:site/:invoiceNumber',
        loadComponent: () => import('./invoices/invoice-detail').then((m) => m.InvoiceDetailPage),
        title: `Invoice · ${SUFFIX}`,
      },
      {
        path: 'appointments',
        loadComponent: () => import('./appointments/appointment-list').then((m) => m.AppointmentList),
        title: `Appointments · ${SUFFIX}`,
      },
      {
        path: 'appointments/:site/:id',
        loadComponent: () => import('./appointments/appointment-detail').then((m) => m.AppointmentDetailPage),
        title: `Appointment · ${SUFFIX}`,
      },
      {
        path: 'refused-requests',
        loadComponent: () => import('./refusals/refusal-list').then((m) => m.RefusalList),
        title: `Refused requests · ${SUFFIX}`,
      },
      {
        path: 'refused-requests/:site/:id',
        loadComponent: () => import('./refusals/refusal-detail').then((m) => m.RefusalDetailPage),
        title: `Refused request · ${SUFFIX}`,
      },
      {
        path: 'availability',
        loadComponent: () => import('./availability/availability-page').then((m) => m.AvailabilityPage),
        title: `Availability · ${SUFFIX}`,
      },
      {
        path: 'catalog',
        loadComponent: () => import('./catalog/catalog-list').then((m) => m.CatalogList),
        title: `Catalog · ${SUFFIX}`,
      },
      // `new` is a literal segment, so it is never taken for an item's id.
      {
        path: 'catalog/:site/new',
        loadComponent: () => import('./catalog/catalog-item').then((m) => m.CatalogItemPage),
        title: `New catalog item · ${SUFFIX}`,
      },
      {
        path: 'catalog/:site/:id',
        loadComponent: () => import('./catalog/catalog-item').then((m) => m.CatalogItemPage),
        title: `Catalog item · ${SUFFIX}`,
      },
      {
        path: 'vehicle-prices',
        loadComponent: () => import('./vehicle-prices/vehicle-price-list').then((m) => m.VehiclePriceListPage),
        title: `Vehicle prices · ${SUFFIX}`,
      },
      // `new` is a literal segment, so it is never taken for an entry's id.
      {
        path: 'vehicle-prices/new',
        loadComponent: () => import('./vehicle-prices/vehicle-price-page').then((m) => m.VehiclePricePage),
        title: `New vehicle price · ${SUFFIX}`,
      },
      {
        path: 'vehicle-prices/:id',
        loadComponent: () => import('./vehicle-prices/vehicle-price-page').then((m) => m.VehiclePricePage),
        title: `Vehicle price · ${SUFFIX}`,
      },
      {
        path: 'settings',
        loadComponent: () => import('./settings/settings-page').then((m) => m.SettingsPage),
        title: `Settings · ${SUFFIX}`,
      },
      {
        path: 'visits',
        loadComponent: () => import('./telemetry/visits-page').then((m) => m.VisitsPage),
        title: `Visits · ${SUFFIX}`,
      },
      {
        path: 'performance',
        loadComponent: () => import('./telemetry/performance-page').then((m) => m.PerformancePage),
        title: `Performance · ${SUFFIX}`,
      },
      {
        path: 'errors',
        loadComponent: () => import('./telemetry/error-list').then((m) => m.ErrorList),
        title: `Errors · ${SUFFIX}`,
      },
      {
        path: 'errors/:source/:id',
        loadComponent: () => import('./telemetry/error-detail').then((m) => m.ErrorDetailPage),
        title: `Error · ${SUFFIX}`,
      },
      { path: '**', component: NotFound, title: `Page not found · ${SUFFIX}` },
    ],
  },
];
