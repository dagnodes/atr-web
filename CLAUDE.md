# ATR Web — standing rules for Claude

A read-only local web UI over the security state of Agent Tools Restricted (ATR,
`dag-node/tools-agent-tools-restricted`). A root systemd timer saves ATR's reports as snapshot files; the .NET 10
backend parses them and serves JSON to a request with an API key or a session; the Angular 22 client renders it.

## Working rules

1. A change is done when its gate passes (`./verify.sh <gate>`). A gate that cannot run here is reported as not run,
   never as passing.
2. When a step is impossible or the task is wrong, stop and say so; scope does not change silently.
3. Keep build and test output short (`-v q`, `--nologo`, failures only). Do not read generated files
   (`src/ATR.Web.Client/projects/*/src/api/**`, `bin/`, `obj/`, `node_modules/`, `src/ATR.Web.Eye/wwwroot/`) unless
   debugging them.

## Hard rules

- **The backend only reads.** It does not start a process, write a file, or call ATR. The snapshot directory is
  the one input it trusts, and it parses that input with the strict decoder of `ai-tools-records(5)`. Its
  credentials are the files systemd passes in `CREDENTIALS_DIRECTORY`, read once at start; it does not start
  without them.
- **Every `/api` endpoint needs a credential** unless it is mapped with `AllowWithoutCredential()`, which the
  sign-in and the sign-out alone are; `AccessTests` pins that set. A request that is not a GET needs the service's
  own `Origin`. `src/ATR.Web.Platform/Access/` holds the rules.
- **The listener's guarantees are code, not settings.** HTTPS alone with TLS 1.3 and HTTP/1.1, Kestrel's limits, the
  check of `Host` against `AllowedHosts` ahead of routing, and no forwarded header: `Configure/Listen.cs` and
  `Configure/Hosts.cs` of `src/ATR.Web.Platform` hold them, and no `appsettings` key loosens one.
- **No privilege change to make something work.** A sudoers rule, an ACL, a file mode or an SELinux change is
  a decision for the operator: stop and report it.
- **Host posture is sensitive data.** Subjects, paths, status text and stderr leave the backend only on
  the single-report endpoints, and every `/api` response carries `Cache-Control: no-store`.
- **Secrets** never in code, `appsettings*.json`, tests or commits. **Never log** credentials or tokens: a log
  line names an API key by its prefix, and a request's path, method and headers by what `Access/LogText.cs` lets
  through (the matched route, not the path); ASP.NET Core's events below Warning are dropped in code, and no
  event carries the framework's `RequestPath` (`LogContentTests`).
- **Do not copy code from another framework or its templates.** A new package is the operator's decision, and
  MediatR, AutoMapper, a repository layer and a `Startup.cs` are not added.
- **No abstraction crosses the REST boundary.** OpenAPI holds concrete object schemas only: no generic schema names,
  no `allOf` or discriminators. The one `oneOf` allowed is the nullable form `[{type:null},{$ref}]` .NET emits.

## Projects

The solution is `ATR.Web.slnx`. A project's directory and namespace carry its name: `src/<project>`, and
`tests/ATR.Web.Tests` for the NUnit project. `libs/atr-bindings/` is apart: a library that a package is meant to replace,
with a `src/` and a `tests/` of its own, and its projects carry the library's name, not `ATR.Web`. Its `README.md`
lists what it still takes from this repository's root.

| Project | Contains | References |
|---|---|---|
| `ATR.Web.Eye` | `Program.cs` (explicit `Main`), which composes the platform's `Configure/*` and the reports feature; `Configure/Snapshots.cs`, `appsettings*.json`; `wwwroot/` is the client's build output and is not committed | Platform, ServiceInterface, ServiceModel |
| `ATR.Web.Platform` | what a host needs that has no ATR type: `Access/` (the gate, API keys, session tokens, the count of requests answered at one time, the host check, the certificate checks), `Errors/`, `Configure/*` extension methods, `Endpoints/` (the envelope conventions, the session endpoints), `Paging/` (`limit` and the cursor's codec) | PlatformModel |
| `ATR.Web.PlatformModel` | the envelope types in `Types/`, the session's requests, results and responses | no other project |
| `ATR.Web.ServiceInterface` | the reports feature: `Endpoints/`, `Records/` (snapshot reader, verdicts, the mapping of a row to the API's types, the severities' tokens, the cursor's payload) | Platform, PlatformModel, ServiceModel, `DagNodes.ATR.Contracts` |
| `ATR.Web.ServiceModel` | the reports' requests, results and responses per feature file; `Types/` for shared POCOs | PlatformModel and no other project |
| `ATR.Web.Tests` | NUnit + `WebApplicationFactory<Program>` | ATR.Web.Eye |
| `ATR.Web.Client` | Angular 22 workspace: the libraries `projects/platform` (`@dagnodes/atr-web-platform`: session, envelope, errors, pager; no ATR type) and `projects/reports` (`@dagnodes/atr-web-reports`: the report pages), and the `eye` application, which compiles their sources through `tsconfig.json` `paths`; each library's `src/api/` is generated by `ng-openapi-gen` from a document `scripts/derive-openapi.mjs` cuts from `openapi.json`, and is not hand-edited | — |
| `DagNodes.ATR.Contracts` (`libs/atr-bindings/src`) | namespace `DagNodes.ATR.Contracts.Records`: the strict decoder of `ai-tools-records(5)` (`RecordStream.cs`), its severities and the exit fold | no project, no package and not ASP.NET Core |
| `DagNodes.ATR.Contracts.Tests` (`libs/atr-bindings/tests`) | NUnit: replays `tests/vectors/vectors.json` of the library over the decoder; the severity tokens and the fold | DagNodes.ATR.Contracts and no other project |

`ATR.Web.Platform` and `ATR.Web.PlatformModel` reference no project that holds an ATR type, so a report, a snapshot
or a record is named in the reports feature and in the host. Nothing under `libs/atr-bindings/` names a type or
a path of the rest of the repository: no API type is among the types of `DagNodes.ATR.Contracts`, and the reports
feature maps them (`Records/RecordMapping.cs`). `ProjectReferenceTests` pins what each references, the projects ATR Eye is
published with, and that none of their assemblies references `System.Diagnostics.Process`.

`DagNodes.ATR.Contracts` is the part of the library a web host references: decoding, validation and the types
a command exchanges, and no code that starts a process. `DagNodes.ATR.Bindings`, which will invoke ATR's commands,
and the interoperability library under it may reference the contracts; the contracts reference neither, and a web
host is published without both, whether it would reference one or a dependency would
(`ProjectReferenceTests`). The tests separate the projects; what the running service may do stays the unit's
sandbox to restrict.

Beside the projects: `packaging/` holds the systemd units, the collector and `install.sh`; `selinux/policy/` holds the
SELinux policy sources, which are `GPL-2.0-or-later` where the rest is `MIT` (`REUSE.toml`); `tests/packaging/`
holds the shell tests of both, and `tests/fixtures/` the snapshots the NUnit project reads.

## API contract

The envelope, naming and error pipeline:

```csharp
public sealed class GetAtrReport { public required string Report { get; set; } }                    // request
public sealed class GetAtrReportResult { public required AtrReportDetail Report { get; set; } }     // result
public sealed class GetAtrReportResponse : IHasResponseStatus                                       // response, or envelope
{
    public GetAtrReportResult? Result { get; set; }     // null on error
    public ResponseStatus? ResponseStatus { get; set; } // set by the server on error, omitted on success
}
```

- Request `{Verb}{Noun}` → result `{Verb}{Noun}Result` → response `{Verb}{Noun}Response`, the three in one
  namespace of one assembly, so the type of a request's answer and of its error follows from the request's name. The
  name `{Verb}{Noun}Response` belongs to the class that has the `ResponseStatus` (`ContractTests`).
- A paged list takes `limit` (1–100) and an opaque `cursor`, and returns `Items`, `Limit`, `HasMore` and
  `NextCursor`; a value outside its range is a 400, not a clamp. A cursor reads the snapshot its walk started on.
  A fixed list returns `Items` alone.
- A model class, of `ATR.Web.PlatformModel` or `ATR.Web.ServiceModel`, is `sealed`, without a base class, generics,
  or an interface other than `IHasResponseStatus`. Property types: primitives, `string`, enums, `DateTimeOffset`
  (UTC), model types, `List<…>` of those, and `Dictionary<string,string>` for `Meta` alone. `ContractTests`
  enforces the list over each model assembly.
- What the service always sends is `required`. An enum has no member at zero (Coding conventions), and a property
  that holds one enum value refuses zero and a number that does not name a member in its setter, so the refusal
  comes when the model is built and not while it is written (`ContractTests`, `EnumJsonTests`). An enum in a list
  or an optional one is checked where the response is built.
- Every `/api` endpoint calls `.ProducesEnvelope<TResponse>()` and `.WithName("{Verb}{Noun}")`, and the app
  refuses to start when one lacks either. An unknown `/api/*` route returns `ErrorResponse`. The routes read with
  GET; `POST` and `DELETE /api/session` are the ones that do not, and they change a cookie, not the host.
- A success is written whole or not at all: `ProducesEnvelope` serializes the envelope once, completely, before
  a byte of it is sent, so a failure while it is serialized is the ordinary 500 envelope, whatever status the
  exception declares where a handler throws it. A handler returns `Ok<TResponse>`, a `Results<…>` that holds
  one, or an `EnvelopeErrorResult`; any other result is a 500, from an endpoint filter of a group or of the
  endpoint too, and a handler does not write to the response itself (`WholeEnvelopeTests`).
- An ATR exit code describes the host, not the request: a report whose collection found problems is a 200 with
  its verdict in `Result`, and a fault of its capture's files is the report's `snapshotErrorCode`; `errorCode` is
  the envelope's alone. `EndpointTests`, `AccessTests` and `ErrorEnvelopeTests` assert the status codes.
- A 429 names its cause in `ErrorCode`: `TooManyRequests` while refused keys have stopped the key checks,
  `QuotaExceeded` when an accepted key's budget of requests holds none (`RequestQuotaTests`). A request under
  a name outside `AllowedHosts` is a 400 `InvalidHost` on every path (`HostCheckTests`).
- A request the gate lets through under a credential takes one of `Concurrency:MaxRequests` places until the
  last write of its answer returns, and one that waited 10 seconds without a place is a 503 `ServiceBusy` with
  `Retry-After`; a 503 of a handler carries another code (`ConcurrencyLimitTests`). The count bounds the
  backend's memory, so a success is held in arrays of its request, not in a shared pool's
  (`WholeEnvelopeBodyTests`), and its writes have the time its length has at the listener's minimum rate
  (`WholeEnvelopeResultTests`).
- JSON: camelCase, nulls omitted, `JsonNumberHandling.Strict`, enums as strings. A report identifier (`layout`,
  `post-upgrade`) comes from an explicit map, not from an enum naming policy.

## Coding conventions

- C# 14, nullable, `TreatWarningsAsErrors`, `AnalysisLevel=latest-recommended`, central package versions with lock
  files.
- Minimal APIs with thin handlers: validate, call the reader, return the envelope. `TypedResults` everywhere.
- `IOptions<T>` + `ValidateDataAnnotations().ValidateOnStart()` for every configuration section; services do not
  take `IConfiguration`.
- Time comes from an injected `TimeProvider`; `DateTime.Now`, `DateTime.UtcNow` and `DateTimeOffset.UtcNow` are not
  called. Tests use `FakeTimeProvider`.
- Async all the way, no `.Result`/`.Wait()`, no `async void`. Exceptions for bugs, typed results for expected
  failures. Comments state why.
- An enum of a closed assessment (a verdict, a severity, a kind) has no member at zero and explicit numbers from 1,
  which are not ATR's exit statuses: a value nobody assigned does not name a member and is never read as healthy.
  A zero that is a value of its set is named for what it is (`None` for cleared flags, `Unknown` for an observation
  that cannot be made, `Default` for a selectable behaviour) and is listed by type and member in the test that holds
  the rule (`ContractTests.EveryZeroIsIntentional`, and `RecordSeverityTests` for the library). Absence is
  a nullable. Implicit initialization never states success, health, authorization or verification.
- Angular: standalone components, signals, zoneless, built-in control flow, functional interceptors, Tailwind 4
  utilities without a component CSS framework. A token of an answer or a segment of the address is looked up in
  a record with the platform's `ownValue`, not by indexing it, and a token outside the record is shown as unknown
  with the token: the service can be newer than the client a tab holds. An application's `styles.css` imports the
  platform's (`projects/platform/src/styles.css`), which brings in Tailwind and the base rules the applications
  share, the pointer over a button among them: such a rule is written there once, not in each application.

## Commands

- In an ATR agent session a gate runs as `bash verify.sh <gate>`, and `packaging` is the operator's to run.
  `docs/development.md` has what the sandbox and the host change: the two accounts that build one tree, the
  `node_modules` label, the terminal crash of the host's Node, the development port. Read it before building.
- Gates: `./verify.sh build`, `test`, `contract`, `client`, `all`. After an API change, `./verify.sh api` rewrites
  `src/ATR.Web.Client/openapi.json` and regenerates each library's `src/api/`; commit them, since `client` fails on
  a difference. `client` also checks the client's sources outside `src/api/` with Prettier, compiles the platform
  library without the other projects' paths, so it imports no ATR type, and runs the specs of the three projects
  under the `eye` test target.
- Run locally: `dotnet run --project src/ATR.Web.Eye` and `npm start --prefix src/ATR.Web.Client` (`ng serve`
  proxies `/api` and `/up` to the backend at the address `src/ATR.Web.Client/projects/eye/proxy.conf.json` names).

## Git

- `develop` is the default branch. A change works on a `feat/`, `fix/` or `docs/` branch cut from `origin/develop`
  and pushes that branch alone; the operator opens and merges the pull request.
- Conventional Commits. Stage files by name after reading `git status --short`.
- Every commit is signed off by its author (`git commit -s`, the DCO of `CONTRIBUTING.md`) and carries no
  `Co-Authored-By` or other trailer naming a tool or a model, whatever a session's attribution default says. A new
  file is MIT under `REUSE.toml` unless its own SPDX header states another licence.
