---
paths:
  - src/ATR.Web.Platform/Configure/Json.cs
  - src/ATR.Web.PlatformModel/**
  - src/ATR.Web.ServiceModel/**
  - src/ATR.Web.ServiceInterface/Records/AtrRecordSeverities.cs
  - tests/ATR.Web.Tests/EnumJsonTests.cs
  - tests/ATR.Web.Tests/OpenApiConfigTests.cs
---

# JSON format

Every rule in this file is wire-visible. The options are set once, in `Configure/Json.cs`.

## WIRE-1: A name in the JSON is camelCase, and a code or an enum value is PascalCase

- **Rule:** The serializer writes the property `ErrorCode` as `errorCode`, and reads it in any case. It writes
  dictionary keys and string values unchanged, so the code spells those as the JSON needs them.

  | In the JSON | Spelling | Example |
  |---|---|---|
  | property | camelCase | `errorCode` |
  | this project's key in `Meta` ([DTO-6](contracts.rule.md#dto-6)) | camelCase | `traceId` |
  | enum value ([WIRE-3](#wire-3)) | PascalCase | `"NotCollected"` |
  | error code ([ERR-4](errors.rule.md#err-4)) | PascalCase | `"NotFound"` |
  | `fieldName` ([ERR-6](errors.rule.md#err-6)) | the C# property name | `"Limit"` |
  | report name ([WIRE-22](#wire-22)) | as in the address | `"post-upgrade"` |

## WIRE-2: Null properties are omitted, and unknown properties are ignored <a id="wire-2"></a>

- **Rule:** `null` is omitted. `0` and `false` are written.

  | Change to a published model | Effect on clients |
  |---|---|
  | add an optional property | compatible |
  | remove or rename a property, or change its type | breaking |

## WIRE-3: An enum is written as its member name <a id="wire-3"></a>

- **Rule:** `AtrReportVerdict.NotCollected` is written as `"NotCollected"`, not `"notCollected"` and not `6`.
  Numbers are not accepted. Do not rename a published member.
- **Test:** `EnumJsonTests`

## WIRE-4: A date-time is an ISO 8601 string with `Z` or an offset

- **Rule:** Use `DateTimeOffset` in UTC: `2026-12-25T10:00:00+00:00`.
- **Test:** `ContractTests`

## WIRE-5: Types that no model uses yet have a fixed format

- **Rule:** The first model that needs one also extends `ContractTests`.

  | Type | Format | Needs a converter |
  |---|---|---|
  | `DateOnly` | `"2026-12-25"` | no |
  | `Guid` | lowercase with hyphens | no |
  | `TimeSpan` | XSD duration, `"PT1H30M"` | yes |
  | `[Flags]` enum | its number | yes |

## WIRE-8: The C# property name is the JSON name

- **Rule:** Do not rename a model property with an attribute such as `[JsonPropertyName]`.
- **Why:** Each serializer has its own attribute, so the name would depend on the serializer.

## WIRE-9: A property has a concrete type

- **Rule:** Use a primitive, `string`, an enum, `DateTimeOffset`, a model class, or a `List<T>` of these. Do not use
  `object`, an interface or an abstract class.
- **Test:** `ContractTests`

## WIRE-20: A number is a JSON number

- **Rule:** `"5"` is not accepted for an `int`.
- **Why:** Otherwise `openapi.json` describes every `int` as `integer|string`.

## WIRE-21: The API and ATR spell a severity differently

- **Rule:** `AtrRecordSeverities` converts between them.

  | Where | Spelling |
  |---|---|
  | ATR's record stream | `attention` |
  | JSON and cursor | `Attention` |
  | `severity` query parameter | `Attention`, in any case |

- **Test:** `SeverityTokenTests`

## WIRE-22: A report identifier is a string, not an enum <a id="wire-22"></a>

- **Rule:** `layout` and `post-upgrade` come from the map in `ReportNames`.
