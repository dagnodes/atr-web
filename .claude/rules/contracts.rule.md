---
paths:
  - src/ATR.Web.PlatformModel/**
  - src/ATR.Web.ServiceModel/**
  - src/ATR.Web.Platform/Errors/ErrorMetaKeys.cs
  - tests/ATR.Web.Tests/ContractTests.cs
---

# Contracts: assembly, shape and naming

| Term | Meaning | Example |
|---|---|---|
| request | the input of one operation | `GetAtrReport` |
| result | the output of an operation that succeeded | `GetAtrReportResult` |
| response, or envelope | the JSON body: the result or the error | `GetAtrReportResponse` |

A success and an error, shortened:

```json
{"result":{"report":{"name":"layout","kind":"Records","verdict":"Clean","stale":false}}}
```

```json
{"responseStatus":{"errorCode":"NotFound","message":"No report has that name.","meta":{"traceId":"00-4bf9…"}}}
```

The whole body is the response. The value of `result` is the result, and the value of `responseStatus` is the error.

The service returns exactly one of `result` and `responseStatus` ([ERR-2](errors.rule.md#err-2)). The other property
remains null and is omitted from the JSON ([WIRE-2](wire-json.rule.md#wire-2)).

The code says *envelope* where *response* could also mean the HTTP response, as in `ProducesEnvelope`.

## DTO-1: A model project does not reference an implementation

- **Wire-visible:** no
- **Rule:** `ATR.Web.PlatformModel` has no project or package reference. `ATR.Web.ServiceModel` references only
  `ATR.Web.PlatformModel`. Attributes on models come from the base class library.
- **Test:** `ContractTests`

## DTO-2: One request class per operation, and its name is the operation name

- **Wire-visible:** yes, as `operationId` in `openapi.json`
- **Rule:** The name is `{Verb}{Noun}`, and the endpoint has the same name in `.WithName()`. Names are unique, ignoring
  case. Do not rename a published operation or reuse its name.

## DTO-3: A model is a sealed class with public settable properties

- **Wire-visible:** yes. Property names are the JSON names.
- **Rule:** The class is `sealed` and has a parameterless constructor. It has no base class, no generics, and no
  interface except `IHasResponseStatus`. Two properties of a class must differ by more than case.
- **Test:** `ContractTests`

## DTO-4: Request `Foo` has the result `FooResult` and the response `FooResponse`

- **Wire-visible:** no
- **Rule:** All three are in the same namespace and assembly. Only the class with the
  `ResponseStatus` is named `FooResponse`.
- **Why:** Code can find the response type from the request name. A result named `FooResponse` would be found instead,
  and it has no `ResponseStatus`, so the error would be lost.
- **Test:** `ContractTests`

## DTO-6: `Meta` holds values outside the schema <a id="dto-6"></a>

- **Wire-visible:** yes
- **Rule:** Use `Dictionary<string, string>? Meta`, with exactly that name. `ErrorMetaKeys` declares the keys of
  this project. Spell a key in camelCase, because it is sent unchanged. Keep the spelling of a key that another system
  defines. A test names the key as a literal, so that it checks what a client reads.
- **Test:** `ContractTests` for the type, `ErrorEnvelopeTests` and `AccessTests` for the keys

## DTO-20: A value that is always sent is `required`

- **Wire-visible:** yes, as `required` in `openapi.json`
- **Rule:** Mark it `required` in the result and in the types it uses. `Result` and `ResponseStatus` of a response are
  nullable, because only one of them is set.

## DTO-21: An enum property rejects an undefined value

- **Wire-visible:** no
- **Rule:** The setter throws for zero and for a number without a member. Check an optional enum, or a list of enums,
  where the response is built.
- **Why:** The mistake shows up when the model is built, not while the response is being written.
- **Test:** `ContractTests`, `EnumJsonTests`
