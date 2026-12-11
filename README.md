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

Requirements: .NET SDK 10.0, Node.js 22.22.3 or later. An ATR agent session builds the repository with the steps in
[docs/development.md](docs/development.md).

## Install on an EL9 or EL10 host with ATR

Build on a machine with the SDK, then copy the files into place as root on the host, which needs the ASP.NET Core
runtime (`dnf install aspnetcore-runtime-10.0`):

```bash
npm ci --prefix ATR.WebUI.Client && npm run --prefix ATR.WebUI.Client build
```

```bash
dotnet publish ATR.WebUI -c Release -o publish
```

`publish/wwwroot/index.html` exists only when the client build ran before `dotnet publish`; without it the backend
serves the API and no pages:

```bash
test -f publish/wwwroot/index.html
```

```bash
sudo install -d /usr/local/lib/atr-webui && sudo cp -r publish/. /usr/local/lib/atr-webui/
sudo install -D -m 0755 packaging/atr-webui-snapshot.sh /usr/local/libexec/atr-webui/atr-webui-snapshot.sh
sudo install -m 0644 packaging/atr-webui.service packaging/atr-webui-snapshot.service packaging/atr-webui-snapshot.timer /etc/systemd/system/
sudo install -D -m 0644 packaging/sysusers.d/atr-webui.conf /etc/sysusers.d/atr-webui.conf
sudo install -D -m 0644 packaging/tmpfiles.d/atr-webui.conf /etc/tmpfiles.d/atr-webui.conf
```

EL10 does not ship `/etc/sysusers.d`, so `install -D` with the full file name creates it.

```bash
sudo systemd-sysusers && sudo systemd-tmpfiles --create /etc/tmpfiles.d/atr-webui.conf
```

```bash
sudo systemctl daemon-reload && sudo systemctl enable --now atr-webui-snapshot.timer atr-webui.service
```

```bash
sudo systemctl start atr-webui-snapshot.service
```

The last command saves the first snapshot at once; the timer saves one every 15 minutes after that, into
`/var/lib/atr-webui/snapshots`. `systemd-sysusers` creates the `atr-webui` account the backend runs as, and
`systemd-tmpfiles` creates the snapshot directory with the setgid bit, so the files of every run the root collector
writes there are readable by root and the `atr-webui` group alone.

The backend listens on `127.0.0.1:8080` without authentication, so a local process that may connect to that port reads
the reports, stderr and subjects included. For an ATR agent session that is decided by the port's SELinux type: the
`ai_tools_t` policy allows connecting to `http_port_t`, and its `localipc` group to unlabeled, unreserved and ephemeral
ports, so a `Listen:Url` port of one of those types is open to agent sessions. From another machine, forward the port
over SSH and open `http://127.0.0.1:8080`:

```bash
ssh -L 8080:127.0.0.1:8080 admin@host
```

## Configuration

The backend reads `appsettings.json` from `/usr/local/lib/atr-webui` and environment variables, which take
precedence; a key's `:` is `__` in a variable name. Set variables in a drop-in (`systemctl edit atr-webui.service`)
as `Environment=` lines:

| Key | Default | Meaning |
|---|---|---|
| `Listen:Url` | `http://127.0.0.1:8080` | `http://` with `localhost` or an IP literal and a port; the service does not start on another form |
| `Listen:AllowNonLoopback` | `false` | accept an address outside loopback; the API has no authentication, and the unit's `IPAddressAllow=localhost` drops other clients until the same drop-in sets `IPAddressAllow=` for them |
| `AllowedHosts` | `localhost;127.0.0.1;[::1]` | the `Host` names a request may carry; a listener on another address needs its name here, and another name is a 400 |
| `Snapshots:Root` | `/var/lib/atr-webui/snapshots` | the directory that holds `current` and `runs/` |
| `Snapshots:StaleAfter` | `00:45:00` | a report whose run started longer ago than this shows as stale |
| `Serilog:MinimumLevel:Default` | `Information` | log level; the log goes to the journal as compact JSON |

The collector's paths are fixed: `/usr/local/libexec/ai-tools/ai-tools-admin` and `/usr/local/bin/ai-tools`.

Licensed under MIT; see [LICENSE](LICENSE).
