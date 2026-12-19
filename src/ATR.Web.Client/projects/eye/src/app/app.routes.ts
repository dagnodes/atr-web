import { Routes } from '@angular/router';
import { ErrorPage, SignInPage } from '@dagnodes/atr-web-platform';
import { OverviewPage, ReportPage } from '@dagnodes/atr-web-reports';

/** The home page, the key page and the error page are at the paths of the platform's default `PLATFORM_ROUTES`. */
export const routes: Routes = [
  { path: '', component: OverviewPage, title: 'ATR Web Eye' },
  { path: 'report/:name', component: ReportPage, title: 'ATR Web Eye — report' },
  { path: 'sign-in', component: SignInPage, title: 'ATR Web Eye — sign in' },
  { path: 'error/:code', component: ErrorPage, title: 'ATR Web Eye — error' },
  // Input binding sets an input the route does not name to undefined, so the code comes from data.
  { path: '**', component: ErrorPage, title: 'ATR Web Eye — not found', data: { code: '404' } },
];
