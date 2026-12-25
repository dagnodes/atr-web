---
paths:
  - src/**/Endpoints/**
  - src/ATR.Web.Platform/Paging/**
  - src/ATR.Web.Platform/Configure/OpenApi.cs
---

# Routing: addresses, parameters and paging

Every rule in this file is wire-visible.

## ROUTE-1: An operation has one REST address under `/api`

- **Rule:** The address names a resource: `/api/reports/{report}/records`. Do not map operation names
  (`/api/GetAtrReport`), and do not use one as a path segment, so that they can be added later.

## ROUTE-2: The HTTP verb says what the operation does

- **Rule:**

  | Verb | Operation |
  |---|---|
  | `GET` | read |
  | `POST` | create |
  | `PUT` | replace |
  | `PATCH` | change a part |
  | `DELETE` | delete |

## ROUTE-3: A parameter is named after a property of the request class

- **Rule:** This holds for route variables and query parameters, ignoring case: `{report}` is `GetAtrReport.Report`.

## ROUTE-4: A value comes from one place

- **Rule:** An identifier comes from the path, a filter from the query string, and a command's data from the body.

## ROUTE-5: An invalid query parameter is rejected, not ignored

- **Rule:** Bind parameters as `string` and validate them, so that the error names the field
  ([ERR-6](errors.rule.md#err-6)).

  | Parameter | Result |
  |---|---|
  | invalid | 400 |
  | empty (`?limit=`) | 400 |
  | given twice | 400 |
  | unknown to the operation | ignored |

- **Test:** `EndpointTests`

## QUERY-1: A paged list uses `limit` and `cursor`

- **Rule:** A list without paging returns only `Items`.

  | | Property | Meaning |
  |---|---|---|
  | request | `Limit` | page size, 1–100 |
  | | `Cursor` | `NextCursor` of the previous page; absent for the first |
  | response | `Items` | the page |
  | | `Limit` | the page size used |
  | | `HasMore` | whether another page follows |
  | | `NextCursor` | the cursor of the next page |

  A cursor is opaque and stays on the snapshot of the first page.
- **Why:** A new snapshot can appear between two pages. Paging by offset would then skip or repeat rows.
- **Test:** `EndpointTests`
