# ATR Web

A read-only web page on the local host that shows the security state Agent Tools Restricted (ATR) reports.

```bash
./verify.sh all
dotnet run --project src/ATR.Web.Eye
```

The first command builds and tests the backend and the client; the second serves both on
`https://atr-dev.localhost:38610`, the development name and port `src/ATR.Web.Eye/Properties/launchSettings.json` sets,
once `CREDENTIALS_DIRECTORY` names a directory with an API key file, a session key and a development certificate
([docs/development.md](docs/development.md) creates all three). For client development, run
`npm start --prefix src/ATR.Web.Client` beside it.

The backend reads report snapshots that a root timer saves from ATR, so it runs as an unprivileged account, listens on
loopback with HTTPS alone, and does not run ATR itself. It answers a request for a report only with an API key or
a browser session that a key started.

Requirements: .NET SDK 10.0, Node.js 22.22.3 or later, OpenSSL 3.5 or later on the host. An ATR agent session builds
the repository with the steps in [docs/development.md](docs/development.md).

## Install on an EL9 or EL10 host with ATR

Build on a machine with the SDK, then install as root on the host, which needs the ASP.NET Core runtime
(`dnf install aspnetcore-runtime-10.0`):

```bash
npm ci --prefix src/ATR.Web.Client && npm run --prefix src/ATR.Web.Client build
```

```bash
rm -rf publish && dotnet publish src/ATR.Web.Eye -c Release -o publish
```

`dotnet publish` adds to a directory and removes nothing from it, and `install.sh` installs all of `publish/`, so
a directory that a build under another name filled (`ATR.WebUI.dll`) would carry its files onto the host.

```bash
sudo bash packaging/install.sh --tls-org DagNodes --tls-unit PROD
```

`--tls-org` and `--tls-unit` name the organisation and the unit in the subjects of the certificate the first install
generates ([HTTPS and certificates](#https-and-certificates)); a later run does not need them. `install.sh` decides
every step before it changes the host, and stops with nothing changed when `publish/wwwroot/index.html` is missing
(the client build did not run before `dotnet publish`), when a first install lacks `--tls-org` or `--tls-unit`, or
when `/etc/atr-webui` holds a file that its new mode would expose. It then loads the SELinux module `nginx_upstream`
where the host lacks it and gives TCP port 28626 its type, `nginx_upstream_port_t`; generates the certificate, or
checks the pair in place, before it touches the installed build, so a pair that fails the check leaves the previous
build running; installs the backend in `/usr/local/lib/atr-webui`, the collector and the certificate script in
`/usr/local/libexec/atr-webui`, the units, and the `sysusers.d` and `tmpfiles.d` files; creates the `atr-webui`
account and the snapshot directory; creates the session key and, for the operator who ran `sudo`, an API key
([API keys and sign-in](#api-keys-and-sign-in)); restores the SELinux label of every path it installs; and reloads
systemd. It runs again after every update and does not start a unit: it ends with the steps that remain, which on
a first install are:

```bash
sudo systemctl enable --now atr-webui.socket atr-webui-snapshot.timer
sudo systemctl start atr-webui-snapshot.service
curl -s --cacert /etc/atr-webui/ws-certs.d/0-self-signed-ca.pem https://atr.localhost:28626/up
curl -s --cacert /etc/atr-webui/ws-certs.d/0-self-signed-ca.pem \
    -H @<(sed 's/^/X-Api-Key: /' ~/.config/atr-webui/api-key) https://atr.localhost:28626/api/overview
```

The timer saves a snapshot every 15 minutes into `/var/lib/atr-webui/snapshots`, and the second command saves
the first one at once. The snapshot directory carries the setgid bit, so the files of every run the root collector
writes there are readable by root and the `atr-webui` group alone. systemd starts the backend on the first connection
to `127.0.0.1:28626` and passes it the open socket; the backend runs with `PrivateNetwork=yes` and does not open
a connection of its own. `atr.localhost` resolves to the loopback address through `nss-myhostname` on EL10, and
Firefox and Chrome resolve every `*.localhost` name to loopback themselves; `127.0.0.1 atr.localhost` in
`/etc/hosts` pins the name where neither holds, and `install.sh` warns about a name of the certificate that does not
resolve.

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

From another machine, forward the port over SSH, trust the root there ([Trust](#trust)), and open
`https://atr.localhost:28626`:

```bash
ssh -L 28626:127.0.0.1:28626 admin@host
```

## HTTPS and certificates

The service speaks HTTPS alone, TLS 1.3 and HTTP/1.1, on every socket systemd passes it. There is no HTTP listener and
no redirect: a request in clear text fails the TLS handshake. The host's crypto policy chooses the key exchange, the
cipher suites and the signature algorithms, since .NET hands the handshake to the system's OpenSSL. Under the
`FUTURE` policy with OpenSSL 3.5 a connection negotiates the hybrid group `X25519MLKEM768`, which protects recorded
traffic against a later quantum computer whatever the certificate's algorithm. Refusing the classical groups is
a crypto-policy subpolicy of the host (`update-crypto-policies`), not a setting of this service.

### The certificate directory

`/etc/atr-webui/ws-certs.d` holds the certificates the service may present, in the form Cockpit uses, per base name:

| File | Mode | Holds |
|---|---|---|
| `<name>.cert` | 0644 | the leaf, then its intermediates, each issued by the next, in PEM; certificates alone |
| `<name>.key` | 0600 | the leaf's private key in PEM, not encrypted, since the service starts unattended |
| `<name>-ca.pem` | 0644 | the root the chain ends in, for clients to trust; the service does not send it |

A file counts when it is a regular file named `<base>.cert`, `<base>.key` or `<base>-ca.pem`, the base matching
`[A-Za-z0-9][A-Za-z0-9.-]{0,63}`; a name with `_` never counts, since systemd names a file in a subdirectory after its
path with `_`. The service presents the `.cert` whose complete file name is last in byte order,
with the `.key` of the same base name, as `cockpit-tls` does, and does not start when that pair fails a check: it
does not fall back to an earlier pair. `/etc/atr-webui` is `root:root 0755`, so a client reads the public files in
place; `api-keys`, `session-key` and every `.key` stay 0600.

`atr-webui.service` loads the directory with `LoadCredential=tls:/etc/atr-webui/ws-certs.d`, which copies each file
when the service starts: a replaced file reaches the service at its next restart. The service receives every key of
the directory, so a backup or a replaced set is kept outside it. systemd holds all of the unit's credentials to 1 MB
together, and the service reads a `.cert`, a `.key` or a `-ca.pem` of 256 KiB (262144 bytes) at most; `check` fails
a selected file over that size. systemd loads the directory recursively, so `check`
refuses a subdirectory, whose files would reach the service too, and a key that other accounts can read under any
name. At start it checks the selected pair: the key
against the leaf, the dates of every certificate, a leaf that is not a CA and serves TLS, its key (ECDSA on P-256,
P-384 or P-521, RSA of 3072 bits or more, ML-DSA-65 or ML-DSA-87), the chain under the `-ca.pem` where there is one,
no root inside the `.cert`, and every name in `AllowedHosts` among the certificate's names. The journal names the file,
the subject, the algorithm, the SHA-256 fingerprint and the end, with a warning when fewer than 30 days remain.
While it runs, the service looks at the chain it loaded once a day, and logs a warning on each day of its last 30 and
an error from its end on; it goes on presenting that chain, which clients then refuse. The socket starts the service
on a request, so a host nobody reads logs nothing: `check` reports the files' days left at any time.

```bash
sudo /usr/local/libexec/atr-webui/atr-webui-certificate.sh check
```

`check` runs the same file checks on the selected pair, prints what a client sees, and prints an `openssl s_client`
line that verifies a connection to port 28626. The checks that depend on the service's configuration are the
service's at start.

### The generated set

The first install generates `0-self-signed.cert`, `0-self-signed.key` and `0-self-signed-ca.pem`: a root and a leaf
for `atr.localhost`, ECDSA P-384, valid for 397 days. The root's subject names the organisation, the unit, the node and
the time (`DagNodes PROD (node-a) ATR Web Root CA 20261213T150207Z`), so it stands beside the organisation's other
roots in a trust list, and its name constraints permit the leaf's names alone. The script draws the root's key in
memory, signs the leaf, and drops the key: nothing signs under that root again, so every new leaf comes with a new
root, which every client imports again.

```bash
sudo /usr/local/libexec/atr-webui/atr-webui-certificate.sh generate --replace
sudo systemctl restart atr-webui.service
```

`generate --replace` draws a new set and keeps the organisation, the unit, the node, the names and the algorithm of
the one it replaces; `--tls-host`, `--tls-ip`, `--tls-no-ip`, `--tls-node` and `--tls-algorithm` (`ecdsa-p384`,
`ml-dsa-65`, `ml-dsa-87`) change them. The replaced set moves to `/etc/atr-webui/ws-certs.previous`, and `restore`
returns to it while a client still trusts the old root. A run that was stopped in the middle is finished or undone
by the next run of the script or of `install.sh`.

The yearly replacement, in this order:

1. `generate --replace`, and compare the root's SHA-256 fingerprint it prints with the new `0-self-signed-ca.pem`;
2. import the new root on every client, keeping the old one, which the running service's leaf still needs;
3. `systemctl restart atr-webui.service`, which presents the new leaf from then on;
4. verify the service under the new root alone, with the `openssl s_client` line that `check` prints or
   `curl --cacert /etc/atr-webui/ws-certs.d/0-self-signed-ca.pem https://atr.localhost:28626/up`;
5. remove the old root from the clients.

A `restore` takes effect the same way, at the service's next restart. An expired certificate is replaced the same
way, on the host; until then a client that verifies the chain refuses the service.

`generate --replace` and `restore` exchange the set's three files one after another, within milliseconds, and
a start of the service copies the directory's files one after another without waiting for the script. A running
service is not affected: it presents the set it loaded. A start that falls into the exchange, which is a request
that reaches the socket while the service is stopped, or a restart, can receive no generated pair, or a file of one
set beside a file of the other. The service checks what it received and does not start, so nothing is presented
from a mixed set; the unit's `Restart=on-failure` starts it again, and that start reads the finished set. Where
the journal shows a failed start from that moment and the service has not come back,
`sudo systemctl restart atr-webui.service`. To rule the moment out, at the price of a service that is down while
the script runs, stop both units around it:

```bash
sudo systemctl stop atr-webui.socket atr-webui.service
sudo /usr/local/libexec/atr-webui/atr-webui-certificate.sh generate --replace
sudo systemctl start atr-webui.socket
```

The order matters more in a browser. A response under `atr.localhost` carries
`Strict-Transport-Security: max-age=31536000`, and a browser that has opened the page once without a certificate
error keeps that policy for a year: from then on it shows no way past a certificate error for `atr.localhost`. A browser that meets the new leaf before it holds the new
root cannot open the page until the root is imported, and an exception is no longer offered. The policy is the host
name's on every port, so that browser also takes `http://atr.localhost:<any port>` to `https://`; a development
server has the name `atr-dev.localhost` for that reason, and sends no such header. The service gives the policy for
the DNS names in `AllowedHosts` alone, and never for `localhost`, which is every local program's name: the refusal
of a request under another name carries none.

### A kept root

Where importing a root on every client at each renewal costs more than keeping a key safe, the operator keeps the
root's key and signs later leaves under the same root:

```bash
sudo /usr/local/libexec/atr-webui/atr-webui-certificate.sh generate --replace --tls-keep-root /run/media/admin/vault
sudo /usr/local/libexec/atr-webui/atr-webui-certificate.sh generate --replace \
    --tls-root-key /run/media/admin/vault/atr-webui-root_node-a_20261213T150207Z.key
```

The first command writes the new root's key and certificate into the named directory, which must exist and lie outside
`/etc/atr-webui`: an external encrypted drive, mounted for the run, is the place for it. The key is encrypted
(PKCS #8, AES-256, PBKDF2-SHA256 with 600000 iterations) under a passphrase of 12 characters or more that the script
reads from the terminal, never from an argument, the environment or a file. A kept root lasts five years
(`--tls-root-days` changes it); each leaf lasts 397 days, and ends with the root at the latest. The second command
reads the passphrase once and signs a new leaf under the kept root, so the clients keep the root they trust. Its
names stay inside the root's name constraints: a new name needs a new root. A kept root made without `--tls-ip`
excludes every IP address. A root used once and dropped stays the stronger form, and the default: a kept key that
leaks signs, for a client that honours name constraints, for the root's DNS names and the names below them, and its
addresses, until the root ends. `install.sh` never keeps a root.

### An operator's pair

An operator's pair from the organisation's own CA, copied as root, the key first:

```bash
sudo install -m 0600 -o root -g root site.key /etc/atr-webui/ws-certs.d/50-site.key
sudo install -m 0644 -o root -g root site-chain.pem /etc/atr-webui/ws-certs.d/50-site.cert
sudo install -m 0644 -o root -g root site-root.pem /etc/atr-webui/ws-certs.d/50-site-ca.pem
sudo /usr/local/libexec/atr-webui/atr-webui-certificate.sh check
sudo systemctl restart atr-webui.service
```

Any name that sorts after `0-self-signed` is selected. The `-ca.pem` is optional: without it the chain is not checked
against a root, and clients use the system store or the issuer's root. The certificate needs the names in
`AllowedHosts` ([Configuration](#configuration)). Removing a selected pair selects the next one down, which can be
another pair, a generated pair that has expired, or none: `check` after the removal and before the restart shows
which. The scripts of this project never write, replace or remove a file whose name is not `0-self-signed`.

### Trust

```bash
curl --cacert /etc/atr-webui/ws-certs.d/0-self-signed-ca.pem https://atr.localhost:28626/up
```

A browser imports the selected pair's `-ca.pem` as a certificate authority, after the operator compares its SHA-256
fingerprint with the one the script printed. The root goes under **Authorities**, not *Your Certificates*, which
holds the browser's own client certificates and their keys. In Firefox:

1. Where an exception was accepted for the address before, remove it: Settings, Privacy & Security, Certificates,
   View Certificates, **Servers**, the entry for `atr.localhost:28626`, Delete. An exception hides whether the root
   works.
2. **Authorities**, Import, and the file `/etc/atr-webui/ws-certs.d/0-self-signed-ca.pem`; in the file dialog,
   Ctrl+L takes a typed path. Tick **Trust this CA to identify websites** alone.
3. View the imported authority and compare its SHA-256 fingerprint with the root's that `generate` and `check`
   print.
4. Open `https://atr.localhost:28626` in a new tab: no warning page, and the padlock names the root.

The root's name constraints permit the leaf's names alone, so a browser that honours them, as Firefox and Chrome
do, does not take the root's word for another site. After `generate --replace` the new root is imported the same
way, and the old one is deleted from Authorities once the service presents the new leaf (the yearly replacement in
[The generated set](#the-generated-set)). In Chrome: Settings, Privacy and security, Security, Manage certificates,
then the authorities installed by the user. A managing machine keeps the root under the name `check` prints,
`atr-webui-root_<node>_<time>.pem`. The Firefox steps are checked on EL10; the Chrome path is not.

### Addresses: socket drop-ins

The address is the socket unit's, and a drop-in changes it; `install.sh` replaces its unit files and never writes into
`atr-webui.socket.d` or `atr-webui.service.d`. The service serves every socket it is passed:

```ini
# /etc/systemd/system/atr-webui.socket.d/listen.conf
[Socket]
ListenStream=
ListenStream=127.0.0.1:28626
ListenStream=[::1]:28626
```

The listeners of one host share a port, and the sign-in page builds the address to sign in at from its own port.

An address outside loopback is supported once a run on a host with such an address has passed; until then it is the
operator's test. It needs all of:

- `IPAddressAllow=` for the clients' networks in a drop-in of the socket unit, and the same in one of the service
  unit, with `FreeBind=yes` where the address comes up after the socket;
- the firewall opening the port to those networks alone;
- the name clients use in `AllowedHosts`, and in `Session:Host` when browsers sign in under it, as `Environment=`
  lines in a drop-in of the service; with `Session:Host` set to that name, `atr.localhost` serves API keys alone:

  ```ini
  # /etc/systemd/system/atr-webui.service.d/name.conf
  [Service]
  Environment=AllowedHosts=atr.localhost;atr.example.org
  Environment=Session__Host=atr.example.org
  ```

- a certificate that holds every name in `AllowedHosts`, or the service does not start. `--tls-host` states the
  leaf's whole list of DNS names and `--tls-ip` its whole list of addresses, each list replacing the one the leaf
  had, so a regeneration names `atr.localhost` again beside the new name, and an address again where it keeps one:

  ```bash
  sudo /usr/local/libexec/atr-webui/atr-webui-certificate.sh generate --replace \
      --tls-host atr.localhost --tls-host atr.example.org --tls-ip 192.0.2.10
  ```

  An operator's pair serves as well;
- for another port, `semanage port -a -t nginx_upstream_port_t -p tcp <port>`: `install.sh` labels 28626 alone.

What it gives up: on this host the port's SELinux type keeps agent sessions away, while a remote client is held by TLS
and the API key alone; the failed-attempt limit is one count for the service, so a remote client that sends refused
keys delays every sign-in; the 100 connections the service holds are every client's together, so a client that
fills them keeps the others out; and the reports describe the host's security posture.

## API keys and sign-in

```bash
curl -s --cacert /etc/atr-webui/ws-certs.d/0-self-signed-ca.pem \
    -H @<(sed 's/^/X-Api-Key: /' ~/.config/atr-webui/api-key) https://atr.localhost:28626/api/reports/layout
```

Every `/api` route answers 401 without an API key or a session; `/up` and the pages themselves need neither, since
they hold no report data. A script sends its key in `X-Api-Key` on each request. That command hands `curl`
the header as a file on a file descriptor (`-H @file`, Bash process substitution): a key written into the command
line is readable by every account on the host while `curl` runs.

A browser opens `https://atr.localhost:28626` and asks for the key once: the service answers with the cookie
`__Host-atr-session` (`Secure; HttpOnly; SameSite=Strict`), and the page does not keep the key. The session ends after
30 days without a request and at the latest 90 days after the sign-in (`Session:IdleTimeoutDays`,
`Session:AbsoluteLifetimeDays`). "Sign out" in the page header removes the cookie from that browser. It does not
revoke the session: the service does not keep a list of sessions, so a copy of the cookie works until the session's
end, and another tab whose request is answered after the sign-out can set the cookie again. Removing the key's line,
or replacing the session key, ends its sessions at the restart.

The browser signs in under `atr.localhost` alone (`Session:Host`); under another allowed name the sign-in is a 403,
and the page shows the address to open. A browser keeps a cookie for a host name and sends it to every port of that
name, so a cookie set under `127.0.0.1` would go to every other program that listens on the loopback address. Under
`atr.localhost` it goes to this service, and to a listener that another local program opens when the operator visits
it as `https://atr.localhost:<its port>`: do not open such an address while signed in. An API key in `X-Api-Key` is
accepted under every name in `AllowedHosts`.

`install.sh` creates both secrets on its first run, in `/etc/atr-webui` (`root:root`, mode 0755), and keeps them
on every later run:

| File | Holds | Replace or remove it to |
|---|---|---|
| `/etc/atr-webui/api-keys` | one `name prefix sha256` line per key, the name the operator's account; 0600 | revoke a key: delete its line |
| `/etc/atr-webui/session-key` | 32 random bytes that sign the session cookie; 0600 | sign every browser out: `sudo rm /etc/atr-webui/session-key`, then `install.sh` |
| `~/.config/atr-webui/api-key` | the operator's key, `atr.<prefix>.<secret>`, mode 0600 | — |

The key file holds hashes, so root does not keep a copy of a key, and `install.sh` does not print one. The service reads
both files when it starts, so each change takes effect with `sudo systemctl restart atr-webui.service`. A certificate
change does not touch either file, so it signs no browser out.

```bash
sudo bash packaging/install.sh --new-api-key      # a new key for the operator who runs it
sudo systemctl restart atr-webui.service
```

`--new-api-key` writes a new key to the invoking operator's `~/.config/atr-webui/api-key` and replaces that
operator's line in `api-keys`, so the previous key stops working at the restart; another operator's line stays.
A second operator gets a key the same way. `install.sh` runs one at a time on a host, and a run that was stopped
between the two files is finished by that operator's next run, which prints what it did.

Once ten key checks of the last minute have failed, no key is checked until the oldest of them is a minute old
(429 `TooManyRequests` with `Retry-After`); a browser that is signed in keeps working meanwhile. The service log
names a key by its prefix, the second field of its line.

Each key has a budget of requests under `/api` (`Quota:RequestsPerMinute`, 120), which its browser sessions spend
too: it holds 120 requests and one comes back every half second. A key sustains 120 requests a minute, and one that
paused sends its 120 at once beside what comes back meanwhile, so up to 239 in that one minute. A request past the
budget is a 429 with the code `QuotaExceeded` and, in `Retry-After`, the seconds until the next one; a script waits
that long, and the page says that the service is limiting the key and reads again on its next refresh, a minute
later at most. A script that runs away slows the operator whose key it has, and no other, and the journal names
the key once a minute while it goes on. A request without a key or a session, a refused key and the
sign-out spend no budget. The budget counts requests: it does not keep connections or processor time free for
another client.

The port's SELinux type still decides which confined programs reach the listener at all: `ai_tools_t`, an ATR
agent session, may connect to `http_port_t`, and with ATR's `localipc` group to unlabeled, unreserved and ephemeral
ports, and not to `nginx_upstream_port_t`, the type `install.sh` gives the port. The key file in the operator's
home is likewise outside what an agent session reads.

## Configuration

The backend reads `appsettings.json` from `/usr/local/lib/atr-webui` and environment variables, which take
precedence; a key's `:` is `__` in a variable name. Set variables in a drop-in (`systemctl edit atr-webui.service`)
as `Environment=` lines. The addresses the installed service answers on are the socket unit's `ListenStream` lines
([socket drop-ins](#addresses-socket-drop-ins)); `Listen:Url` applies when systemd does not pass a socket, as under
`dotnet run`:

| Key | Default | Meaning |
|---|---|---|
| `Listen:Url` | `https://127.0.0.1:28626` | `https://` with `localhost` or an IP literal and a port; the service does not start on another form |
| `Listen:AllowNonLoopback` | `false` | accept an address outside loopback for `Listen:Url` |
| `AllowedHosts` | `atr.localhost` | the `Host` names a request may carry, separated by `;`, each a DNS name or an IP address of the certificate; a wildcard stops the start, and another name is a 400 |
| `Snapshots:Root` | `/var/lib/atr-webui/snapshots` | the directory that holds `current` and `runs/` |
| `Snapshots:StaleAfter` | `00:45:00` | a report whose run started longer ago than this shows as stale |
| `Session:Host` | `atr.localhost` | the one DNS name, among `AllowedHosts`, under which a browser signs in and the session cookie is read |
| `Session:IdleTimeoutDays` | `30` | a session without a request for this many days has ended; 1 to 3650, at most the absolute lifetime |
| `Session:AbsoluteLifetimeDays` | `90` | a session ends this many days after its sign-in; 1 to 3650 |
| `Quota:RequestsPerMinute` | `120` | the requests under `/api` that come back to one API key's budget in a minute, and the most the budget holds, its sessions included; 10 to 10000 |
| `Serilog:MinimumLevel:Default` | `Information` | log level; the log goes to the journal as compact JSON. A line names the route a request matched, not its path; ASP.NET Core's events below `Warning`, which write the URL, are dropped whatever `Serilog:MinimumLevel:Override` sets; and a request under another name or past its key's budget writes one line a minute at every level, `Debug` included |

The TLS protocol (1.3) and HTTP/1.1 are fixed in the code, and no setting loosens them. So are the server's limits,
sized to this API: 100 connections, a request line of 2048 bytes, 8192 bytes of request headers in 50 lines, a body
of 1024 bytes, 10 seconds for the TLS handshake and for a request's headers, and 90 seconds for an idle connection.
No proxy stands in front of the service, so it reads no forwarding header, and
`ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` stops the start. The collector's paths are fixed:
`/usr/local/libexec/ai-tools/ai-tools-admin` and `/usr/local/bin/ai-tools`.

Licensed under MIT; see [LICENSE](LICENSE). [SECURITY.md](SECURITY.md) says how to report a vulnerability.
