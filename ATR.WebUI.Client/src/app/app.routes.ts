import { Routes } from '@angular/router';
import { ErrorPage } from './pages/error';
import { OverviewPage } from './pages/overview';
import { ReportPage } from './pages/report';

export const routes: Routes = [
  { path: '', component: OverviewPage, title: 'ATR Web' },
  { path: 'report/:name', component: ReportPage, title: 'ATR Web — report' },
  { path: 'error/:code', component: ErrorPage, title: 'ATR Web — error' },
  // Input binding sets an input the route does not name to undefined, so the code comes from data.
  { path: '**', component: ErrorPage, title: 'ATR Web — not found', data: { code: '404' } },
];
