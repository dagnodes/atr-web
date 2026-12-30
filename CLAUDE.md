# ATR Web — standing rules for Claude

ATR Web is a read-only local web UI. It shows the security state that Agent Tools Restricted (ATR) reports.

1. A root systemd timer saves ATR's reports as snapshot files.
2. The .NET 10 backend parses the files and serves JSON. A request needs an API key or a session.
3. The Angular 22 client shows the reports.

## Working rules

1. A change is done when its gate passes (`./verify.sh <gate>`). Report a gate that cannot run here as not run, never
   as passing.
2. If a step is impossible or the task is wrong, stop and say so. Do not change the scope silently.
3. Keep build and test output short: `-v q`, `--nologo`, failures only.
4. Do not read generated files unless you are debugging them: `src/ATR.Web.Client/projects/*/src/api/**`, `bin/`,
   `obj/`, `node_modules/`, `src/ATR.Web.Eye/wwwroot/`.

## Hard rules

### The backend only reads

- It does not start a process or call ATR.
- It writes its own log files and no other file. They lie in the directory that `LogFile:Directory` names, which is the
  one path the unit leaves writable. Without the setting it writes no file.
- Reports come only from the snapshot directory. Root writes it, and the service can only read it.
- Its credentials are the files that systemd passes in `CREDENTIALS_DIRECTORY`. It reads them once at start, and does
  not start without them.
- **Code:** `src/ATR.Web.Platform/Configure/Logging.cs`. **Test:** `LogFileTests`, and `tests/packaging/units.sh` for the
  unit

### No input is trusted

- This includes the snapshot files. Where a file comes from does not replace the check of what it contains.

  | Input | Check |
  |---|---|
  | snapshot file | a size limit, then its exact form; records go through the strict decoder of `ai-tools-records(5)` |
  | link in the snapshot directory | only `current` may be one, and it must name a snapshot id |
  | cgroup file, for the memory limit | a size limit, then its exact form; `memory.max` holds digits or `max` |
  | request parameter | validated, and a wrong one is a 400 ([ERR-6](.claude/rules/errors.rule.md#err-6)) |

- A snapshot file that breaks its form makes the report `Malformed`. It is not an exception.
- A cgroup file that breaks its form or cannot be read leaves the memory limit not known, and the service's line at
  start says why. The service then answers 2 requests at one time, unless `Concurrency:MaxRequests` is set.
- **Test:** `SnapshotReaderTests`, `EndpointTests`, `MemoryLimitTests`

### Every `/api` endpoint needs a credential

- The only exceptions are sign-in and sign-out. They are mapped with `AllowWithoutCredential()`.
- A request that is not a GET needs the service's own `Origin`. This includes sign-in and sign-out.
- **Code:** `src/ATR.Web.Platform/Access/`. **Test:** `AccessTests`

### The listener's guarantees are code, not settings

- HTTPS only, with TLS 1.3 and HTTP/1.1.
- Kestrel's limits are set.
- `Host` is checked against `AllowedHosts` before routing.
- Forwarded headers are not used.
- No `appsettings` key can loosen any of these, with one exception: `Download:MinKbitPerSecond` sets the minimum
  download speed. The code holds it to 16 to 100000 kbit/s.
- **Code:** `src/ATR.Web.Platform/Configure/Listen.cs`, `src/ATR.Web.Platform/Configure/DownloadRate.cs` and
  `src/ATR.Web.Platform/Configure/Hosts.cs`. **Test:** `ListenTests`

### No privilege change to make something work

- A sudoers rule, an ACL, a file mode or an SELinux change is the operator's decision. Stop and report it.

### Host posture is sensitive data

- Subjects, paths, status text and stderr leave the backend only through the single-report endpoints.
- Every `/api` response has `Cache-Control: no-store`.

### Secrets stay out of the repository and the logs

- Never put a secret in code, `appsettings*.json`, tests or commits.
- Never log a credential or a token.

  | Data | What the log may contain |
  |---|---|
  | API key | its prefix |
  | request path | the matched route, not the path |
  | client address | as it is |
  | exception | its type and its stack trace; the message of a file's error, and of a start that failed |
  | request method and headers | what `src/ATR.Web.Platform/Access/LogText.cs` allows |
  | the framework's `RequestPath` | not logged |
  | ASP.NET Core events below Warning | dropped in code |

- Every event passes `GuardedEventFormatter`, which writes an exception by this table and holds an event to 32 KiB.
- **Test:** `LogContentTests`, `GuardedEventFormatterTests`

### A client without a credential cannot fill the log

- The log files are limited in number and size, so a line for each request would push out older events.
- A line that a client can cause without an accepted credential has a limit for each minute. A new line of this kind
  asks `RequestOutcome.ShouldLogRequest()` first.
- A server error has a limit of its own, so a flood of refusals cannot hide it.
- A request has one event, from `RequestLog`. The error writer and a handler do not log the answer again.
- **Code:** `src/ATR.Web.Platform/Access/RequestLog.cs`, and `UnauthenticatedRequestLogLimiter.cs` beside it.
  **Test:** `RequestLogTests`

### No copied code, and no new package without the operator

- Do not copy code from another framework or its templates.
- A new package is the operator's decision.
- Do not add MediatR, AutoMapper, a repository layer or a `Startup.cs`.

### No abstraction crosses the REST boundary

- `openapi.json` contains only concrete object schemas: no generic schema names, no `allOf`, no discriminators.
- The only `oneOf` allowed is .NET's nullable form, `[{type:null},{$ref}]`.

## Projects

The solution is `ATR.Web.slnx`. A project's directory and namespace have the project's name.

| Project | Purpose | References |
|---|---|---|
| `ATR.Web.Eye` | the host; `Program.cs` has an explicit `Main` | Hosting, Platform, ServiceInterface, ServiceModel |
| `ATR.Web.Hosting` | how every application is installed and run, without ATR types | Platform |
| `ATR.Web.Platform` | what any host needs, without ATR types | PlatformModel |
| `ATR.Web.PlatformModel` | shared envelope types; requests, results and responses of the session | none |
| `ATR.Web.ServiceInterface` | the reports feature | Platform, PlatformModel, ServiceModel, `DagNodes.ATR.Contracts` |
| `ATR.Web.ServiceModel` | requests, results and responses of the reports | PlatformModel |
| `ATR.Web.Tests` | NUnit with `WebApplicationFactory<Program>` | `ATR.Web.Eye` |
| `ATR.Web.Client` | the Angular workspace | — |
| `DagNodes.ATR.Contracts` | the strict decoder of `ai-tools-records(5)` | none: no project, no package, not ASP.NET Core |
| `DagNodes.ATR.Contracts.Tests` | NUnit tests of the decoder, the severities and the exit fold | `DagNodes.ATR.Contracts` |

Where to find things:

| Path | Contents |
|---|---|
| `src/ATR.Web.Eye/` | composes the hosting, the platform's `Configure/*` and the reports; `Configure/Snapshots.cs`, `Configure/Installation.cs`, `appsettings*.json` |
| `src/ATR.Web.Hosting/` | `WebInstallation`, the sentences that name an installation, `AddWebHosting` |
| `src/ATR.Web.Eye/wwwroot/` | the client's build output; not committed |
| `src/ATR.Web.Platform/Access/` | access gate, API keys, session tokens, request limit, host check, certificate checks, the log's event for a request |
| `src/ATR.Web.Platform/Errors/` | the error writer and the exception mapping |
| `src/ATR.Web.Platform/Configure/` | the extension methods that a host calls |
| `src/ATR.Web.Platform/Endpoints/` | envelope conventions, session endpoints |
| `src/ATR.Web.Platform/Paging/` | `limit` and the cursor codec |
| `src/ATR.Web.ServiceInterface/Endpoints/` | the report endpoints |
| `src/ATR.Web.ServiceInterface/Records/` | snapshot reader, verdicts, row mapping, severity tokens, cursor payload |
| `src/ATR.Web.ServiceModel/` | one file per feature; shared classes in `Types/` |
| `src/ATR.Web.Client/projects/platform/` | `@dagnodes/atr-web-platform`: session, envelope, errors, pager; no ATR type |
| `src/ATR.Web.Client/projects/reports/` | `@dagnodes/atr-web-reports`: the report pages |
| `src/ATR.Web.Client/projects/eye/` | the application; compiles both libraries through `paths` in `tsconfig.json` |
| `src/ATR.Web.Client/projects/*/src/api/` | generated from `openapi.json`; do not edit |
| `libs/atr-bindings/src/` | `RecordStream.cs`, the severities and the exit fold, in `DagNodes.ATR.Contracts.Records` |
| `libs/atr-bindings/tests/` | the decoder's tests, which replay `vectors/vectors.json` |
| `packaging/` | systemd units, the collector, `install.sh` |
| `selinux/policy/` | SELinux policy sources |
| `tests/packaging/` | shell tests of `packaging/` and `selinux/policy/` |
| `tests/fixtures/` | the snapshots that the NUnit tests read |

`src/ATR.Web.Client/scripts/derive-openapi.mjs` cuts one document for each library from `openapi.json`, and
`ng-openapi-gen` generates the library's `src/api/` from it.

### ATR types stay in the reports feature and the host

- `ATR.Web.Platform`, `ATR.Web.PlatformModel` and `ATR.Web.Hosting` reference no project that contains an ATR type.
- Only the reports feature and the host name a report, a snapshot or a record.
- **Test:** `ProjectReferenceTests`

### The platform and the hosting name no application

- `ATR.Web.Platform`, `ATR.Web.PlatformModel`, `ATR.Web.Hosting` and the client's platform library do not name
  ATR Web Eye, its units, its account or its directories.
- An application states its units and its certificate directory in a `WebInstallation`. `ATR.Web.Hosting` writes the
  sentences that name them, and each registration of the platform takes the one sentence it needs.
- The client's platform library takes its texts from `PLATFORM_TEXTS`.
- ATR Web Eye's names are in `src/ATR.Web.Eye/Configure/Installation.cs`, and its client texts in
  `src/ATR.Web.Client/projects/eye/src/app/app.config.ts`.
- **Test:** `ProjectReferenceTests.ThePlatformNamesNoApplication`

### What holds a hard rule stays in the platform

- `ATR.Web.Hosting` composes the platform's registrations and words the messages of an installation.
- The listener, the sockets that systemd passes, the credentials and the access gate are the platform's code.
- **Test:** `ProjectReferenceTests.TheHostingReferencesThePlatformAlone`

### A file that reaches a host names a guide by its title

- The units, the collector, the certificate script, `tmpfiles.d` and the backend's messages are read on a host that
  has no checkout. They name a guide as `the guide "Configuration"` or say what to do, and do not cite `docs/`.
- `packaging/install.sh` runs from the checkout, so it may cite a path.

### `libs/atr-bindings/` does not depend on this repository

- It contains no type name and no path from the rest of the repository.
- The reports feature maps the library's types to the API's types, in
  `src/ATR.Web.ServiceInterface/Records/RecordMapping.cs`.
- **Why:** A package is meant to replace the library. Its `README.md` lists what it still takes from the repository root.

### The web host contains no code that starts a process

- `DagNodes.ATR.Contracts` contains decoding, validation and the types that a command exchanges.
- `DagNodes.ATR.Bindings` will call ATR's commands. It and the interoperability library under it may reference
  `DagNodes.ATR.Contracts`, but not the other way round.
- A web host is published without those two libraries, even if only a dependency would reference them.
- No assembly of this repository in ATR Web Eye references `System.Diagnostics.Process`.
- The tests only keep the projects apart. The systemd unit's sandbox restricts the running service.
- **Test:** `ProjectReferenceTests`

## API contract

```csharp
public sealed class GetAtrReport { public required string Report { get; set; } }                    // request
public sealed class GetAtrReportResult { public required AtrReportDetail Report { get; set; } }     // result
public sealed class GetAtrReportResponse : IHasResponseStatus                                       // response, or envelope
{
    public GetAtrReportResult? Result { get; set; }     // null on error
    public ResponseStatus? ResponseStatus { get; set; } // set by the server on error, omitted on success
}
```

The contract is plain C# without framework types. A service framework can therefore be added later without a rewrite,
and the project does not depend on one now. The rules are in `.claude/rules/`, and each file loads with the code it
covers:

| File | Rules | Subject |
|---|---|---|
| `contracts` | `DTO-*` | names and shapes of the model classes |
| `wire-json` | `WIRE-*` | how values are written as JSON |
| `errors` | `ERR-*` | `ResponseStatus`, error codes, HTTP status |
| `routing` | `ROUTE-*`, `QUERY-*` | addresses, parameters, paging |
| `error-boxes` | `BOX-*` | how the client shows errors |

*Wire-visible* means that a client can see it: an address, a status code, a JSON name or value. Changing it breaks
clients. A rule's number is stable, and numbers may have gaps. Link a number wherever a document mentions it.

### Every `/api` endpoint declares its envelope and its name

- It calls `.ProducesEnvelope<TResponse>()` and `.WithName("{Verb}{Noun}")`. The app does not start if one is missing.
- An unknown `/api/*` route returns `ErrorResponse`.
- All endpoints are GET, except `POST` and `DELETE /api/session`. Those two change a cookie, not the host.

### A success is sent completely or not at all

- `ProducesEnvelope` serializes the whole envelope, once, before it sends the first byte.
- If that fails, the response is the ordinary 500, even if the exception declares another status.
- A handler returns `Ok<TResponse>`, a `Results<…>` that contains one, or an `EnvelopeErrorResult`. Any other result is
  a 500. This also applies to a result from an endpoint filter.
- A handler does not write to the response itself.
- **Test:** `WholeEnvelopeTests`

### A problem on the host is not an error of the request

| Situation | Response |
|---|---|
| ATR's exit code reports problems | 200, with the verdict in `Result` |
| the files of a capture are faulty | 200, with `snapshotErrorCode` in the report |
| the request failed | an error status, with `errorCode` in `ResponseStatus` |

- **Test:** `EndpointTests`, `AccessTests`, `ErrorEnvelopeTests`

### The error code tells the causes of one status apart

| Status | `errorCode` | Cause | Test |
|---|---|---|---|
| 400 | `InvalidHost` | the host name is not in `AllowedHosts`; on every path | `HostCheckTests` |
| 429 | `TooManyRequests` | too many keys were refused, so no key is checked for now | `RequestQuotaTests` |
| 429 | `QuotaExceeded` | the key is accepted, but its request budget is used up | `RequestQuotaTests` |
| 503 | `ServiceBusy` | the request waited 10 seconds for a place; has `Retry-After` | `ConcurrencyLimitTests` |
| 503 | another code | a handler could not answer | `ConcurrencyLimitTests` |

### The number of requests at one time limits the backend's memory

- A request with an accepted credential takes one of a fixed number of places. It keeps the place until the last write
  of its response returns.
- The number of places is `Concurrency:MaxRequests`. Without that setting it is inferred at start from the memory limit
  of the service's cgroup. The estimate is in `src/ATR.Web.Platform/Access/RequestCapacity.cs`.
- A number that the memory limit does not cover by that estimate is a Warning, not a refused start.
- A success is stored in arrays of its own request, not in a shared pool.
- Writing it has a time limit: the time its length takes at the minimum download speed, and 30 seconds at the least.
  The listener has the same speed, from `DownloadRate`.
- **Test:** `ConcurrencyLimitTests`, `RequestCapacityTests`, `WholeEnvelopeBodyTests`, `WholeEnvelopeResultTests`

## Coding conventions

### C#

- C# 14, nullable, `TreatWarningsAsErrors`, `AnalysisLevel=latest-recommended`.
- Package versions are central, with lock files.
- Endpoints are Minimal APIs with thin handlers: validate, call the reader, return the envelope.
- Comments say why.

| Topic | Use | Do not use |
|---|---|---|
| results | `TypedResults` | |
| expected failures | typed results ([ERR-5](.claude/rules/errors.rule.md#err-5)) | |
| bugs | exceptions | |
| parsing | `TryParse…` returns `bool` and an `out` value; `Parse…` throws | `null` for bad input from a method named `Parse` or `Try` |
| configuration | `IOptions<T>` with `ValidateDataAnnotations().ValidateOnStart()`, for every section | `IConfiguration` in a service |
| time | an injected `TimeProvider`; `FakeTimeProvider` in tests | `DateTime.Now`, `DateTime.UtcNow`, `DateTimeOffset.UtcNow` |
| async | async all the way | `.Result`, `.Wait()`, `async void` |

### An enum value that nobody set must not look valid

- An enum for a closed assessment (a verdict, a severity, a kind) has no member at zero. Its members have explicit
  numbers from 1. The numbers are not ATR's exit statuses.
- If zero is a real value, name it after its meaning, and list it by type and member in the test.

  | Name of zero | Meaning |
  |---|---|
  | `None` | no flag is set |
  | `Unknown` | the observation cannot be made |
  | `Default` | the default of a selectable behaviour |

- Use a nullable for an absent value.
- A default value must never mean success, health, authorization or verification.
- **Why:** A value that nobody set then does not name a member, and is never read as healthy.
- **Test:** `ContractTests.EveryZeroIsIntentional`; `RecordSeverityTests` for the library

### Angular

- Use standalone components, signals, zoneless change detection, built-in control flow, functional interceptors and
  Tailwind 4 utilities. Do not use a component CSS framework.
- Use the platform's `ownValue` to look up a value that comes from a response or from the address. Do not index the
  record.
- Show an unknown value as unknown, together with the value. The service can be newer than the client in an open tab.
- Shared styles are only in `src/ATR.Web.Client/projects/platform/src/styles.css`: Tailwind and the base rules, such
  as the pointer over a button. Each application's `styles.css` imports that file.

### A client file has one responsibility

- Name the file after what it does. It may contain one small function.
- Keep a helper in the file of its only consumer. When a second file uses it, move it to a file of its own, together
  with the functions of the same concept.
- Do not add a `utils.ts`, `helpers.ts` or `common.ts`.

## Commands

| Command | What it does |
|---|---|
| `./verify.sh build` | builds .NET with warnings as errors, checks the format, builds the client |
| `./verify.sh test` | runs all NUnit tests |
| `./verify.sh contract` | runs the contract tests |
| `./verify.sh client` | checks the client: see the list after this table |
| `./verify.sh packaging` | checks the shell scripts, the systemd units and the installer |
| `./verify.sh all` | runs the five gates `build`, `contract`, `test`, `client` and `packaging` |
| `./verify.sh api` | rewrites `src/ATR.Web.Client/openapi.json` and each library's `src/api/` |
| `dotnet run --project src/ATR.Web.Eye` | runs the backend |
| `npm start --prefix src/ATR.Web.Client` | runs the client with `ng serve` |

- After an API change, run `./verify.sh api` and commit the result.
- The `client` gate checks that:
  - the generated files match `openapi.json`
  - Prettier accepts the sources outside `src/api/`
  - the platform library compiles alone, so it imports no ATR type
  - the specs of all three projects pass, under the `eye` test target
- `ng serve` sends `/api` and `/up` to the address in `src/ATR.Web.Client/projects/eye/proxy.conf.json`.

In an ATR agent session:

- Run a gate as `bash verify.sh <gate>`. Only the operator runs `packaging`.
- Read `docs/development.md` before building. It explains what the sandbox and the host change: two accounts that build
  one tree, the `node_modules` label, the crash of the host's Node in a terminal, the development port.

## Git

- `develop` is the default branch.
- Work on a `feat/`, `fix/` or `docs/` branch cut from `origin/develop`, and push only that branch. The operator opens
  and merges the pull request.
- Use Conventional Commits. Read `git status --short`, then stage files by name.
- Sign off every commit with `git commit -s` (the DCO of `CONTRIBUTING.md`).
- Do not add `Co-Authored-By` or another trailer that names a tool or a model, even if the session's default says so.
- A new file is MIT (`REUSE.toml`), unless its own SPDX header states another licence. `selinux/policy/` is
  `GPL-2.0-or-later`.
