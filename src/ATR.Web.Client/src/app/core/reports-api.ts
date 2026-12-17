import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { ApiConfiguration } from '../../api/api-configuration';
import { getAtrOverview, getAtrReport, queryAtrReportRecords } from '../../api/functions';
import {
  AtrSeverity,
  GetAtrOverviewResponse,
  GetAtrReportResponse,
  QueryAtrReportRecordsResponse,
} from '../../api/models';
import { unwrap } from './api-error';

/** The generated API functions, each unwrapped to its `result`. */
@Injectable({ providedIn: 'root' })
export class ReportsApi {
  private readonly http = inject(HttpClient);
  private readonly rootUrl = inject(ApiConfiguration).rootUrl;

  overview(): Observable<GetAtrOverviewResponse> {
    return getAtrOverview(this.http, this.rootUrl).pipe(unwrap<GetAtrOverviewResponse>());
  }

  report(report: string): Observable<GetAtrReportResponse> {
    return getAtrReport(this.http, this.rootUrl, { report }).pipe(unwrap<GetAtrReportResponse>());
  }

  records(
    report: string,
    page: { limit: number; snapshot?: string; severity?: AtrSeverity; cursor?: string },
  ): Observable<QueryAtrReportRecordsResponse> {
    return queryAtrReportRecords(this.http, this.rootUrl, { report, ...page }).pipe(
      unwrap<QueryAtrReportRecordsResponse>(),
    );
  }
}
