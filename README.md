# ATR Web

A read-only web page on the local host that shows the security state Agent Tools Restricted (ATR) reports.

```bash
./verify.sh all
dotnet run --project ATR.WebUI
```

The first command builds and tests the backend and the client; the second serves both on
`http://127.0.0.1:38610`, the development address `ATR.WebUI/Properties/launchSettings.json` sets, once
`CREDENTIALS_DIRECTORY` names a directory with an API key file and a session key
([docs/development.md](docs/development.md) creates one). For client development, run
`npm start --prefix ATR.WebUI.Client` beside it.

The backend reads report snapshots that a root timer saves from ATR, so it runs as an unprivileged account, binds
to loopback, and does not run ATR itself. It answers a request for a report only with an API key or a browser
session that a key started. The design and the stages that build it are in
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
its type, `nginx_upstream_port_t`; creates the session key and, for the operator who ran `sudo`, an API key
([API keys and sign-in](#api-keys-and-sign-in)); restores the SELinux label of
every path it installs; and reloads systemd. It runs again after every update and does not start a unit: it ends with
the steps that remain, which on a first install are:

```bash
sudo systemctl enable --now atr-webui.socket atr-webui-snapshot.timer
sudo systemctl start atr-webui-snapshot.service
curl -s http://127.0.0.1:28626/up
curl -s -H @<(sed 's/^/X-Api-Key: /' ~/.config/atr-webui/api-key) http://127.0.0.1:28626/api/overview
```

The timer saves a snapshot every 15 minutes into `/var/lib/atr-webui/snapshots`, and the second command saves
the first one at once. The snapshot directory carries the setgid bit, so the files of every run the root collector
writes there are readable by root and the `atr-webui` group alone. systemd starts the backend on the first connection
to `127.0.0.1:28626` and passes it the open socket; the backend runs with `PrivateNetwork=yes` and does not open
a connection of its own.

### The port's SELinux type

`nginx_upstream_port_t` is not part of Red Hat's policy: the module `selinux/policy/nginx_upstream.cil` declares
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

From another machine, forward the port over SSH and open `http://atr.localhost:28626`, with
`127.0.0.1 atr.localhost` in that machine's hosts file:

```bash
ssh -L 28626:127.0.0.1:28626 admin@host
```

## API keys and sign-in

```bash
curl -s -H @<(sed 's/^/X-Api-Key: /' ~/.config/atr-webui/api-key) http://atr.localhost:28626/api/reports/layout
```

Every `/api` route answers 401 without an API key or a session; `/up` and the pages themselves need neither, since
they hold no report data. A script sends its key in `X-Api-Key` on each request. That command hands `curl`
the header as a file on a file descriptor (`-H @file`, Bash process substitution): a key written into the command
line is readable by every account on the host while `curl` runs.

A browser opens `http://atr.localhost:28626`, which needs `127.0.0.1 atr.localhost` in `/etc/hosts`, and asks for the
key once: the service answers with the cookie `__Host-atr-session` (`Secure; HttpOnly; SameSite=Strict`), and the page
does not keep the key. The session ends after 30 days without a request and at the latest 90 days after the sign-in
(`Session:IdleTimeoutDays`, `Session:AbsoluteLifetimeDays`). "Sign out" in the page header removes the cookie
from that browser. It does not revoke the session: the service does not keep a list of sessions, so a copy of the
cookie works until the session's end, and another tab whose request is answered after the sign-out can set the
cookie again. Removing the key's line, or replacing the session key, ends its sessions at the restart.

The browser signs in under `atr.localhost` alone (`Session:Host`); under `localhost` or `127.0.0.1` the sign-in is
a 403, and the page shows the address to open. A browser keeps a cookie for a host name and sends it to every port of that name, so a cookie set under
`127.0.0.1` would go to every other program that listens on the loopback address. Under `atr.localhost` it goes to
this service, and to a listener that another local program opens when the operator visits it as
`http://atr.localhost:<its port>`: do not open such an address while signed in. An API key in `X-Api-Key` is
accepted under every name in `AllowedHosts`.

`install.sh` creates both secrets on its first run, in `/etc/atr-webui` (`root:root`, mode 0700), and keeps them
on every later run:

| File | Holds | Replace or remove it to |
|---|---|---|
| `/etc/atr-webui/api-keys` | one `name prefix sha256` line per key, the name the operator's account | revoke a key: delete its line |
| `/etc/atr-webui/session-key` | 32 random bytes that sign the session cookie | sign every browser out: `sudo rm /etc/atr-webui/session-key`, then `install.sh` |
| `~/.config/atr-webui/api-key` | the operator's key, `atr.<prefix>.<secret>`, mode 0600 | — |

The key file holds hashes, so root does not keep a copy of a key, and `install.sh` does not print one. The service reads
both files when it starts, so each change takes effect with `sudo systemctl restart atr-webui.service`.

```bash
sudo bash packaging/install.sh --new-api-key      # a new key for the operator who runs it
sudo systemctl restart atr-webui.service
```

`--new-api-key` writes a new key to the invoking operator's `~/.config/atr-webui/api-key` and replaces that
operator's line in `api-keys`, so the previous key stops working at the restart; another operator's line stays.
A second operator gets a key the same way. `install.sh` runs one at a time on a host, and a run that was stopped
between the two files is finished by that operator's next run, which prints what it did.

Once ten key checks of the last minute have failed, no key is checked until the oldest of them is a minute old
(429 with `Retry-After`); a browser that is signed in keeps working meanwhile. The service log names a key by its prefix, the second field of its line.

The port's SELinux type still decides which confined programs reach the listener at all: `ai_tools_t`, an ATR
agent session, may connect to `http_port_t`, and with ATR's `localipc` group to unlabeled, unreserved and ephemeral
ports, and not to `nginx_upstream_port_t`, the type `install.sh` gives the port. The key file in the operator's
home is likewise outside what an agent session reads.

## Configuration

The backend reads `appsettings.json` from `/usr/local/lib/atr-webui` and environment variables, which take
precedence; a key's `:` is `__` in a variable name. Set variables in a drop-in (`systemctl edit atr-webui.service`)
as `Environment=` lines. The address the installed service answers on is the socket unit's `ListenStream`
(`systemctl edit atr-webui.socket`); `Listen:Url` applies when systemd does not pass a socket, as under `dotnet run`:

| Key | Default | Meaning |
|---|---|---|
| `Listen:Url` | `http://127.0.0.1:28626` | `http://` with `localhost` or an IP literal and a port; the service does not start on another form |
| `Listen:AllowNonLoopback` | `false` | accept an address outside loopback for `Listen:Url`; the listener is plain HTTP, so a key and a session cookie cross the network in clear text |
| `AllowedHosts` | `localhost;127.0.0.1;[::1];atr.localhost` | the `Host` names a request may carry (`atr.localhost` needs `127.0.0.1 atr.localhost` in `/etc/hosts`); a listener on another address needs its name here, and another name is a 400 |
| `Snapshots:Root` | `/var/lib/atr-webui/snapshots` | the directory that holds `current` and `runs/` |
| `Snapshots:StaleAfter` | `00:45:00` | a report whose run started longer ago than this shows as stale |
| `Session:Host` | `atr.localhost` | the one host name, without a port, under which a browser signs in and the session cookie is read |
| `Session:IdleTimeoutDays` | `30` | a session without a request for this many days has ended; 1 to 3650, at most the absolute lifetime |
| `Session:AbsoluteLifetimeDays` | `90` | a session ends this many days after its sign-in; 1 to 3650 |
| `Serilog:MinimumLevel:Default` | `Information` | log level; the log goes to the journal as compact JSON |

The collector's paths are fixed: `/usr/local/libexec/ai-tools/ai-tools-admin` and `/usr/local/bin/ai-tools`.

Licensed under MIT; see [LICENSE](LICENSE).
