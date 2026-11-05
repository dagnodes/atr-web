# ATR Web

A read-only web page on the local host that shows the security state Agent Tools Restricted (ATR) reports.

```bash
./verify.sh all
dotnet run --project ATR.WebUI
```

The first command builds and tests the backend and the client; the second serves both on
`http://127.0.0.1:8080`. For client development, run `npm start --prefix ATR.WebUI.Client` beside it.

The backend reads report snapshots that a root timer saves from ATR, so it runs as an unprivileged account, binds
to loopback, and does not run ATR itself. The design and the stages that build it are in
[docs/plan.md](docs/plan.md).

Requirements: .NET SDK 10.0, Node.js 22.22.3 or later.

Licensed under MIT; see [LICENSE](LICENSE).
