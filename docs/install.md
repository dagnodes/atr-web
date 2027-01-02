# Install on an EL9 or EL10 host with ATR

Build on a machine with the SDK, then install as root on the host, which needs the ASP.NET Core runtime
(`dnf install aspnetcore-runtime-10.0`):

```bash
npm ci --prefix src/ATR.Web.Client && npm run --prefix src/ATR.Web.Client build
```

```bash
rm -rf publish && dotnet publish src/ATR.Web.Eye -c Release -o publish
```

An update replaces the installed build in one step, so the service's path always holds a whole build:
`install.sh` uses `mv --exchange` where `mv` has it (coreutils 9.5, EL10) and makes the same system call through
`python3` where it does not (EL9). It stops before its first change on a host that has neither.

`dotnet publish` adds to a directory and removes nothing from it, and `install.sh` installs all of `publish/`, so
the `rm -rf` keeps a file that an earlier publish left there off the host.

```bash
sudo bash packaging/install.sh
```

The first install also creates a certificate, named `DagNodes WEB`. To use your own names, add them to the command, for
example `--tls-org Example --tls-unit PROD`. Later runs keep the certificate and ignore these options.

At the end, the first install asks whether this computer should trust the certificate, for websites only. Press Enter for
yes, and browsers show no warning. To answer in advance, use `--system-trust` or `--no-system-trust`. Without a terminal,
the install does not ask and changes nothing. You can decide later, see
[Trust the certificate](https-and-certificates.md#trust-the-certificate).

The defaults suit most computers. You can also:

| To | Do |
|---|---|
| use a certificate from your organisation | Put it into `/etc/atr-web/eye/ws-certs.d` before you run the install. See [An operator's pair](https-and-certificates.md#an-operators-pair). |
| keep the root's key for later certificates | Add `--tls-keep-root <directory>`. See [A kept root](https-and-certificates.md#a-kept-root). |
| sign with a key you kept before | Add `--tls-root-key <file>`. |

`install.sh` decides
every step before it changes the host, and stops with nothing changed when `publish/wwwroot/index.html` is missing (the
client build did not run before `dotnet publish`), or when
`/etc/atr-web` or `/etc/atr-web/eye` holds a file that its new mode would expose. It then loads the SELinux module
`nginx_upstream` where the host lacks it and gives TCP port 28626 its type, `nginx_upstream_port_t`; generates the
certificate, or checks the pair in place, before it touches the installed build, so a pair that fails the check leaves
the previous build running; installs the backend in `/usr/local/lib/atr-web/eye`, the collector and the certificate
script in `/usr/local/libexec/atr-web`, the units, and the `sysusers.d` and `tmpfiles.d` files; creates the
`atr-web-eye` account, the groups `atr-web-snapshots` and `atr-web-logs`, and the snapshot and log directories; creates
the session key and, for the operator who ran `sudo`, an API key ([API keys and sign-in](api-keys-and-sign-in.md));
restores the SELinux label of every path it installs; and reloads systemd. It runs again after every update and does not
start a unit: it ends with the steps that remain, which on a first install are:

```bash
sudo systemctl enable --now atr-web-eye.socket atr-web-collector.timer
sudo systemctl start atr-web-collector.service
curl -s --cacert /etc/atr-web/eye/ws-certs.d/0-self-signed-ca.pem https://atr-eye.localhost:28626/up
curl -s --cacert /etc/atr-web/eye/ws-certs.d/0-self-signed-ca.pem \
    -H @<(sed 's/^/X-Api-Key: /' ~/.config/atr-web/eye/api-key) https://atr-eye.localhost:28626/api/overview
```

The timer saves a capture of each report every 15 minutes into `/var/lib/atr-web/snapshots`, and the second command
saves the first ones at once. systemd starts the backend on the first connection to `127.0.0.1:28626` and passes it the
open socket; the backend runs with `PrivateNetwork=yes` and does not open a connection of its own. `atr-eye.localhost`
resolves to the loopback address through `nss-myhostname` on EL10, and Firefox and Chrome resolve every
`*.localhost` name to loopback themselves; `127.0.0.1 atr-eye.localhost` in `/etc/hosts` pins the name where neither
holds, and `install.sh` warns about a name of the certificate that does not resolve.

To read the reports in a browser, open `https://atr-eye.localhost:28626` and sign in with the API key
([API keys and sign-in](api-keys-and-sign-in.md)). If the browser shows a warning,
[trust the certificate](https-and-certificates.md#trust-the-certificate) first.

## Installed names

What the apps of ATR Web share carries the product's name, `atr-web`, and what one app owns lies under it or
carries the app's name:

| Name | Holds |
|---|---|
| `atr-web-eye.socket`, `atr-web-eye.service` | ATR Web Eye's listener and backend, which runs as the account `atr-web-eye` |
| `atr-web-collector.timer`, `atr-web-collector.service` | the root collector that saves the snapshots |
| `/var/lib/atr-web/snapshots` | the snapshots, which the collector writes and each app reads |
| `/var/log/atr-web/eye` | ATR Web Eye's log files, which the group `atr-web-logs` reads ([The log](logs.md)) |
| `/run/atr-web` | the collector's lock, `collector.lock`, root's alone and made again at boot |
| `/etc/atr-web/eye` | ATR Web Eye's API keys, session key and certificate directory |
| `/usr/local/lib/atr-web/eye` | ATR Web Eye's published build |
| `/usr/local/libexec/atr-web` | the collector and the certificate script |
| `~/.config/atr-web/eye/api-key` | the operator's API key for ATR Web Eye |
| `/etc/sysusers.d/atr-web.conf`, `/etc/tmpfiles.d/atr-web.conf` | the account, the groups, and the snapshot and log directories |

## The group that reads the snapshots

The snapshot tree is `root:atr-web-snapshots`: `/var/lib/atr-web` is 0750, and `snapshots` is 2750, so its setgid
bit gives every capture the root collector writes there the group, as directories of 2750 and files of 0640. Root
and the group read them, and no other account does.

The group's one use is that read: a socket, a log directory or a credential does not belong to it. A unit holds it,
and no account does. `atr-web-eye.service` states `SupplementaryGroups=atr-web-snapshots` and runs under the
account's own group, `atr-web-eye`, which does not own a file. `sysusers.d` creates the group with a `g` line and
has no `m` line, so a process started as `atr-web-eye` outside its unit (`sudo -u`, `runuser`) does not read the
snapshots. On EL9 and EL10 a unit keeps the read under `PrivateUsers=yes`, where the group shows as 65534 inside
the unit; `atr-web-eye.service` does not set `PrivateUsers=`.

`sysusers.d` leaves a group that already exists as it is, with its members. `install.sh` therefore stops before
its first change where `atr-web-snapshots` exists and an account holds it, as a member or as its primary group,
and names them. It reads the group's record (`getent group atr-web-snapshots`) and the accounts `getent passwd`
lists. A directory service can leave members out of a group's record and accounts out of that list, so on a host
that takes accounts from one, confirm with the directory that no account has the group, as a member or as its
primary group.

## A report the collector refuses

Each report has its directory in `/var/lib/atr-web/snapshots/reports`, and its `current` links to its latest
capture. The collector publishes over the form it writes alone, and leaves any other as it is: a report directory
that is a link, captures and no `current`, a `current` that is not a link whose text is the id of one of them,
a `.current.tmp` that is not a link, or more than one capture newer than `current`. It writes no report while
`/var/lib/atr-web/snapshots` or its `reports/` is a link or not a directory. The journal names the directory
(`sudo journalctl -u atr-web-collector.service`), and the closing lines of `install.sh` name it. `install.sh` judges
the reports while it holds the collector's lock, and judges none while a collection holds it: a collection passes
through a form it refuses from another writer, a report's first capture between its two renames.

Move the report's directory aside, which keeps its captures for inspection, and the next collection starts the report
again. `flock` waits for a collection that is running, which holds the collector's lock, and the date gives the
destination a name no earlier move took:

```bash
sudo flock /run/atr-web/collector.lock \
    mv -T /var/lib/atr-web/snapshots/reports/audit "/var/lib/atr-web/set-aside-audit-$(date +%Y%m%dT%H%M%S)"
sudo systemctl start atr-web-collector.service
```

A collection the timer starts while the move holds the lock stops without writing, and the next one runs as
usual. Removing `current` alone does not restore a report: the collector then refuses its captures too.

## The port's SELinux type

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

From another machine, forward the port over SSH, [import the root into the browser](https-and-certificates.md#in-one-browser-alone)
there, and open
`https://atr-eye.localhost:28626`:

```bash
ssh -L 28626:127.0.0.1:28626 admin@host
```
