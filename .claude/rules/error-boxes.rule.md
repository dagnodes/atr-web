---
paths:
  - src/ATR.Web.Client/projects/*/src/lib/core/*error*
  - src/ATR.Web.Client/projects/*/src/lib/shared/error-boxes*
  - src/ATR.Web.Client/projects/*/src/lib/pages/error*
---

# Error boxes: how the client shows errors

## BOX-1: Errors are shown as boxes at the top of the page

- **Rule:** The newest box is on top. A box stays until the user closes it or signs out. A repeated error moves its
  box to the top and increases its count.

## BOX-2: Server and client errors share one list

- **Rule:** `ErrorList` holds both, and `ErrorBoxes` shows them.

  | Source | Added by | In production |
  |---|---|---|
  | server: a failed request | `errorInterceptor` | what the service sent |
  | client: an uncaught exception | `ListingErrorHandler` | a generic message |

## BOX-3: A box shows what the service sent

- **Rule:** Show the stack trace if the response has one. Do not check the environment: the service decides
  ([ERR-20](errors.rule.md#err-20)).

## BOX-4: A failure that the client already handles has no box

- **Rule:** `isListed` in `error.interceptor.ts` decides.

  | Failure | What the client does | Box |
  |---|---|---|
  | 401 | opens the sign-in page | no |
  | 404 | the page says so | no |
  | 410 | starts paging again | no |
  | 429, 503 `ServiceBusy` | waits and tries again | no |
  | 4xx on sign-in or sign-out | shows it beside the button | no |
  | any other 4xx | the page shows the message | yes |
  | no response, any other 5xx | opens the error page | yes |

## BOX-5: Check the type of every value read from an error body

- **Rule:** Read it through `ApiError`, which does this.
- **Why:** The body is typed by a cast. It may come from a proxy and not from the service.
