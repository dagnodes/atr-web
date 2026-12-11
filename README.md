# ATR Web

A read-only web page on the local host that shows the security state Agent Tools Restricted (ATR) reports.

```bash
./verify.sh all
dotnet run --project ATR.WebUI
```

The first command builds and tests the backend and the client; the second serves both on
`http://127.0.0.1:38610`, the development address `ATR.WebUI/Properties/launchSettings.json` sets. For client
development, run `npm start --prefix ATR.WebUI.Client` beside it.

The backend reads report snapshots that a root timer saves from ATR, so it runs as an unprivileged account, binds
to loopback, and does not run ATR itself. The design and the stages that build it are in
[docs/plan.md](docs/plan.md).

Requirements: .NET SDK 10.0, Node.js 22.22.3 or later. An ATR agent session builds the repository with the steps in
[docs/development.md](docs/development.md).

## Install on an EL9 or EL10 host with ATR

Build on a machine with the SDK, then install as root on the host, which needs the ASP.NET Core runtime
(`dnf install aspnetcore-runtime-10.0`):

```bash
npm ci --prefix ATR.WebUI.Client && npm run --prefix ATR.WebUI.Client build
```

```bash
dotnet publish ATR.WebUI -c Release -o publish
```

```bash
sudo bash packaging/install.sh
```

`install.sh` stops before it changes the host when `publish/wwwroot/index.html` is missing, which happens when
the client build did not run before `dotnet publish`. It installs the backend in `/usr/local/lib/atr-webui`,
the collector, the units, and the `sysusers.d` and `tmpfiles.d` files; creates the `atr-webui` account and
the snapshot directory; loads the SELinux module `nginx_upstream` where the host lacks it and gives TCP port 28626
its type, `nginx_upstream_port_t`; restores the SELinux label of
every path it installs; and reloads systemd. It runs again after every update and does not start a unit: it ends with
the steps that remain, which on a first install are:

```bash
sudo systemctl enable --now atr-webui.socket atr-webui-snapshot.timer
sudo systemctl start atr-webui-snapshot.service
curl -s http://127.0.0.1:28626/up
```

The timer saves a snapshot every 15 minutes into `/var/lib/atr-webui/snapshots`, and the second command saves
the first one at once. The snapshot directory carries the setgid bit, so the files of every run the root collector
writes there are readable by root and the `atr-webui` group alone. systemd starts the backend on the first connection
to `127.0.0.1:28626` and passes it the open socket; the backend runs with `PrivateNetwork=yes` and does not open
a connection of its own.

### The port's SELinux type

`nginx_upstream_port_t` is not part of Red Hat's policy: the module `packaging/selinux/nginx_upstream.cil` declares
it, with one rule, that nginx (`httpd_t`) may connect. `install.sh` loads the module before anything else when
`semodule -l` does not list `nginx_upstream`, and then labels the port. A host that already has the module, loaded
for another service that labels its port with the type, keeps it. The file's header states what each of its five
statements gives. The module is `GPL-2.0-or-later`, the licence of the distribution's policy modules, where the rest
of this project is `MIT` (`REUSE.toml`); any service that puts a port behind nginx can use it unchanged.

```bash
sudo semodule -l | grep -x nginx_upstream     # the module is loaded
sudo semanage port -l -C | grep -w 28626      # the port carries the type
```

`sudo bash packaging/install.sh --no-port-label` installs without the module and the label. The port then keeps the
type the host gives it, `unreserved_port_t` when it has none, which an ATR agent session may connect to.

The backend has no authentication, so a local process that may connect to port 28626 reads the reports, stderr and
subjects included. For an ATR agent session the port's SELinux type decides: `ai_tools_t` may connect to
`http_port_t`, and with ATR's `localipc` group to unlabeled, unreserved and ephemeral ports, and not to
`nginx_upstream_port_t`, the type `install.sh` gives the port. From another machine, forward the port over SSH and open
`http://127.0.0.1:28626`:

```bash
ssh -L 28626:127.0.0.1:28626 admin@host
```

## Configuration

The backend reads `appsettings.json` from `/usr/local/lib/atr-webui` and environment variables, which take
precedence; a key's `:` is `__` in a variable name. Set variables in a drop-in (`systemctl edit atr-webui.service`)
as `Environment=` lines. The address the installed service answers on is the socket unit's `ListenStream`
(`systemctl edit atr-webui.socket`); `Listen:Url` applies when systemd does not pass a socket, as under `dotnet run`:

| Key | Default | Meaning |
|---|---|---|
| `Listen:Url` | `http://127.0.0.1:28626` | `http://` with `localhost` or an IP literal and a port; the service does not start on another form |
| `Listen:AllowNonLoopback` | `false` | accept an address outside loopback for `Listen:Url`; the API has no authentication |
| `AllowedHosts` | `localhost;127.0.0.1;[::1];atr.localhost` | the `Host` names a request may carry (`atr.localhost` needs `127.0.0.1 atr.localhost` in `/etc/hosts`); a listener on another address needs its name here, and another name is a 400 |
| `Snapshots:Root` | `/var/lib/atr-webui/snapshots` | the directory that holds `current` and `runs/` |
| `Snapshots:StaleAfter` | `00:45:00` | a report whose run started longer ago than this shows as stale |
| `Serilog:MinimumLevel:Default` | `Information` | log level; the log goes to the journal as compact JSON |

The collector's paths are fixed: `/usr/local/libexec/ai-tools/ai-tools-admin` and `/usr/local/bin/ai-tools`.

Licensed under MIT; see [LICENSE](LICENSE).
