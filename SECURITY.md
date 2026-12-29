# Security policy

ATR Web serves the security state of a host: the reports name its accounts, paths and findings. A way to read
a report without an API key or a session, or to make the root collector or the installer do more than
`docs/install.md` states, is the most serious class of defect this project can have.

## Supported versions

Security fixes land on `develop`, the default branch. The project has no tagged release; from the first one on, the
latest tagged release is the supported version.

## Reporting a vulnerability

Report a suspected vulnerability privately:

- through [GitHub private vulnerability reporting](https://github.com/dagnodes/atr-web/security/advisories/new), or
- by email to **[tools@dagnodes.org](mailto:tools@dagnodes.org)** with the subject prefix `[SECURITY]`.

Do not put the details of a vulnerability into a public issue or pull request.

A report helps most with the commit or version, the operating system and its SELinux mode, the steps that reproduce
the defect, and what it exposes. A proof of concept is welcome and not required. Remove API keys, session cookies,
private keys, client addresses and report contents from logs before sending them: a report describes a host's posture.

In scope, among others:

- a response under `/api` that carries report data without a valid API key or session, or a session that outlasts
  what `docs/api-keys-and-sign-in.md` states;
- a connection the service accepts without TLS 1.3, under a certificate that fails the start checks, or under
  a `Host` or an `Origin` the access rules refuse;
- a credential or a token in a log line, a response or an error page;
- a client without a credential that fills the log, or pushes other events out of it;
- the installer, the collector or the certificate script changing a path, a mode or a label beyond what
  the guides in `docs/` and their own headers state.

Where it is unclear whether a finding is a vulnerability, report it privately.

## Handling and disclosure

A report is reviewed and ranked by what it exposes. How long a response and a fix take depends on the maintainer's
availability and on the defect; the project does not promise a time. Coordinate public disclosure with the
maintainer, so that a fix or a mitigation is available to the hosts that run the service.
