# ATR Web

Web apps for a host that runs Agent Tools Restricted (ATR), each an ASP.NET Core backend with an Angular client,
served over HTTPS on the local host. [Apps](#apps) lists them.

```bash
./verify.sh all
dotnet run --project src/ATR.Web.Eye
```

The first command builds and tests the backend and the client; the second serves ATR Web Eye on
`https://atr-eye-dev.localhost:38610`, the development name and port `src/ATR.Web.Eye/Properties/launchSettings.json`
sets, once `CREDENTIALS_DIRECTORY` names a directory with an API key file, a session key and a development certificate
([docs/development.md](docs/development.md) creates all three). For client development, run
`npm start --prefix src/ATR.Web.Client` beside it.

Requirements: .NET SDK 10.0, Node.js 22.22.3 or later, OpenSSL 3.5 or later on the host. An ATR agent session builds
the repository with the steps in [docs/development.md](docs/development.md).

## Apps

An app is a host project under `src/`, installed with systemd units, an account, a port, API keys and a certificate
of its own.

| App | Serves | Host project | Units | Address |
|---|---|---|---|---|
| ATR Web Eye | the security state ATR reports, read-only | `src/ATR.Web.Eye` | `atr-web-eye.socket`, `atr-web-eye.service` | `https://atr-eye.localhost:28626` |

ATR Web Eye reads report snapshots that a root timer saves from ATR, so it runs as an unprivileged account, listens on
loopback with HTTPS alone, and does not run ATR itself. It answers a request for a report only with an API key or
a browser session that a key started.

## Layout

A host project composes the libraries beside it. `ATR.Web.slnx` lists the .NET projects and the client's workspace
files.

| Path | Holds |
|---|---|
| `src/ATR.Web.Eye` | ATR Web Eye's host: `Program.cs`, which composes the hosting, the platform and the reports feature, and the snapshot settings |
| `src/ATR.Web.Hosting` | how every app is installed and run: the names an app states for its installation (`WebInstallation`), its log files' among them, the sentences that name them in a start-up message, and `AddWebHosting`, which registers the platform's access, certificate and listener for it |
| `src/ATR.Web.Platform` | what a host needs and no ATR report is part of: API keys, sessions and the access gate (`Access/`), the error pipeline (`Errors/`), the sign-in and sign-out endpoints, paging (`Paging/`), and `Configure/`, which sets up the listener with its limits, TLS, the check of `Host`, logging and the client's static files |
| `src/ATR.Web.PlatformModel` | the API's envelope types and the session's request, result and response types |
| `src/ATR.Web.ServiceInterface` | the reports feature: its endpoints, and the snapshot reader and the verdicts (`Records/`) |
| `src/ATR.Web.ServiceModel` | the reports' request, result and response types |
| `src/ATR.Web.Client` | the Angular workspace: the platform library (`projects/platform`: sign-in, sign-out, errors and paging, with no ATR type), the reports library (`projects/reports`: the overview and report pages) and the `eye` application, which builds into `src/ATR.Web.Eye/wwwroot`; each library's `src/api/` is generated from `openapi.json` |
| `tests/ATR.Web.Tests` | the backend's NUnit tests; `tests/fixtures/` holds the snapshots they read |
| `libs/atr-bindings` | a library kept apart, which a package is meant to replace: `DagNodes.ATR.Contracts`, the strict decoder of `ai-tools-records(5)` with its severities and the exit fold, which references .NET alone, and its tests with the vectors they replay |
| `packaging/` | the systemd units, the collector that saves the snapshots, the certificate script and `install.sh`; `tests/packaging/` holds their shell tests |
| `selinux/policy/` | the SELinux module that declares the port's type, under `GPL-2.0-or-later` |

## Guides

The guides describe ATR Web Eye as `packaging/install.sh` installs it: the `atr-web-eye` units and account,
`/etc/atr-web/eye`, and port 28626.

| Guide | Covers |
|---|---|
| [Install on an EL9 or EL10 host with ATR](docs/install.md) | the build, `install.sh` and what it changes on the host, the first start, the port's SELinux type, access from another machine |
| [HTTPS and certificates](docs/https-and-certificates.md) | the listener's protocol, the certificate directory, the generated certificate and how to replace it, why the defaults were chosen, how to trust the certificate on a computer or in one browser, a kept root, an operator's pair, socket drop-ins for another address |
| [API keys and sign-in](docs/api-keys-and-sign-in.md) | the `X-Api-Key` header, the browser session and its lifetimes, the key files, a new key, the limits on refused keys and on requests per key |
| [Configuration](docs/configuration.md) | the `appsettings.json` keys with their defaults, and the limits fixed in code |
| [The log](docs/logs.md) | the journal and the log files, what an event holds, which requests have none, the size of the files, a program that ships them |
| [Developing inside the ATR sandbox](docs/development.md) | the gates in an agent session, the development name and port, credentials for `dotnet run`, what two accounts building one tree change |

Licensed under MIT; see [LICENSE](LICENSE).
