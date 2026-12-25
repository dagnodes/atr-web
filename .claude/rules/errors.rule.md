---
paths:
  - src/ATR.Web.Platform/Errors/**
  - src/ATR.Web.Platform/Paging/**
  - src/ATR.Web.PlatformModel/Types/**
  - src/**/Endpoints/**
  - src/ATR.Web.ServiceInterface/Records/ReportErrorCodes.cs
  - src/ATR.Web.Client/projects/platform/src/lib/core/error-codes.ts
---

# Errors: `ResponseStatus`, error codes and HTTP status

Every rule in this file is wire-visible. `error-boxes` has the client's side.

## ERR-1: Errors travel as `ResponseStatus` with `ResponseError` items

- **Rule:** These are all the properties. [DTO-6](contracts.rule.md#dto-6) has the keys of `Meta`.

  | Class | Property | Type |
  |---|---|---|
  | `ResponseStatus` | `ErrorCode` | `string` |
  | | `Message` | `string?` |
  | | `StackTrace` | `string?` |
  | | `Errors` | `List<ResponseError>?` |
  | | `Meta` | `Dictionary<string, string>?` |
  | `ResponseError` | `ErrorCode` | `string` |
  | | `FieldName` | `string` |
  | | `Message` | `string` |
  | | `Meta` | `Dictionary<string, string>?` |

- **Test:** `ContractTests`

## ERR-2: Every envelope has `Result` and `ResponseStatus`, and no other property <a id="err-2"></a>

- **Rule:** A success sets `Result`. A failure sets `ResponseStatus`.
- **Test:** `ContractTests`

## ERR-3: Every failure has the same JSON shape

- **Rule:** The body is the endpoint's envelope with only `ResponseStatus` set. If no endpoint matched, it is
  `ErrorResponse`, which has the same JSON. `EnvelopeErrorWriter` writes them all.

  ```json
  {"responseStatus":{"errorCode":"NotFound","message":"No report has that name.","meta":{"traceId":"00-4bf9…"}}}
  ```

- **Test:** `ErrorEnvelopeTests`

## ERR-4: `ErrorCode` is for code, and `Message` is for people <a id="err-4"></a>

- **Rule:** Clients branch on `ErrorCode`, so do not rename a published one. Do not write a code as a literal where
  it is set or compared. A test names it as a literal, so that it checks what a client reads.

  | Failure | `ErrorCode` | Comes from |
  |---|---|---|
  | a rejected field | the code of the first field ([ERR-6](#err-6)) | `ErrorCodes` |
  | one with its own code | that code: `ServiceBusy` | `ErrorCodes` |
  | one that names an ATR type | that code: `SnapshotUnavailable` | `ReportErrorCodes` |
  | any other | the `HttpStatusCode` name: `NotFound`, `RequestEntityTooLarge` | `EnvelopeErrorWriter.ErrorCodeFor` |

  The client has the codes it compares in `error-codes.ts`.

## ERR-5: An unexpected exception is a 500 <a id="err-5"></a>

- **Rule:** `ExceptionMapper` chooses the status.

  | Failure | How to report it | Status |
  |---|---|---|
  | expected, found in a handler | return an `EnvelopeErrorResult` | its own |
  | expected, found in code that a handler calls | throw an exception with `IHasStatusCode` | its own |
  | refused by ASP.NET Core, such as a body that is too long | nothing to do | its own |
  | a bug | any other exception | 500 |

  Do not map other exception types to a status.
- **Why:** A missing snapshot file is a fault of the service. A 404 would blame the request.

## ERR-6: A validation failure is a 400 with one `ResponseError` per rejected field <a id="err-6"></a>

- **Rule:** `FieldName` is the C# property name. `ResponseStatus` repeats the code and message of the first error. Reject
  an out-of-range value; do not clamp it.

  ```json
  {"responseStatus":{
    "errorCode":"InclusiveBetween",
    "message":"limit is a whole number from 1 to 100.",
    "errors":[{
      "errorCode":"InclusiveBetween",
      "fieldName":"Limit",
      "message":"limit is a whole number from 1 to 100."}]}}
  ```

  | Problem | `ErrorCode` |
  |---|---|
  | missing | `NotNull`, `NotEmpty` |
  | wrong length | `Length` |
  | outside two limits | `InclusiveBetween`, `ExclusiveBetween` |
  | outside one limit | `GreaterThan`, `GreaterThanOrEqual`, `LessThan`, `LessThanOrEqual` |
  | not an allowed value | `Enum` |
  | wrong format | `RegularExpression` |
  | anything else | its own stable name: `NotAnInteger`, `InvalidCursor` |

- **Test:** `EndpointTests`

## ERR-20: Only Development sends exception details <a id="err-20"></a>

- **Rule:**

  | | Development | Production |
  |---|---|---|
  | `Message` of an unexpected exception | the exception's message | a generic message |
  | `StackTrace` | set, if there was an exception | not set |
  | `Meta["traceId"]` | set | set |

- **Why:** An exception's text can contain a host path.
- **Test:** `ErrorEnvelopeTests`
