import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { API_ROOT_URL, unwrap } from '@dagnodes/atr-web-platform';
import { Observable } from 'rxjs';
import { getAtrOverview, getAtrReport, queryAtrReportRecords } from '../../api/functions';
import {
  AtrRecordSeverity,
  GetAtrOverviewResponse,
  GetAtrReportResponse,
  QueryAtrReportRecordsResponse,
} from '../../api/models';

/** The generated API functions of the reports, each unwrapped to its `result`; `API_ROOT_URL` is their address. */
@Injectable({ providedIn: 'root' })
export class ReportsApi {
  private readonly http = inject(HttpClient);
  private readonly rootUrl = inject(API_ROOT_URL);

  overview(): Observable<GetAtrOverviewResponse> {
    return getAtrOverview(this.http, this.rootUrl).pipe(unwrap<GetAtrOverviewResponse>());
  }

  report(report: string): Observable<GetAtrReportResponse> {
    return getAtrReport(this.http, this.rootUrl, { report }).pipe(unwrap<GetAtrReportResponse>());
  }

  records(
    report: string,
    page: { limit: number; snapshot?: string; severity?: AtrRecordSeverity; cursor?: string },
  ): Observable<QueryAtrReportRecordsResponse> {
    return queryAtrReportRecords(this.http, this.rootUrl, { report, ...page }).pipe(
      unwrap<QueryAtrReportRecordsResponse>(),
    );
  }
}
