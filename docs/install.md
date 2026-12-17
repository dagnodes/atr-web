# Install on an EL9 or EL10 host with ATR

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
generates ([HTTPS and certificates](https-and-certificates.md)); a later run does not need them. `install.sh` decides
every step before it changes the host, and stops with nothing changed when `publish/wwwroot/index.html` is missing
(the client build did not run before `dotnet publish`), when a first install lacks `--tls-org` or `--tls-unit`, or
when `/etc/atr-webui` holds a file that its new mode would expose. It then loads the SELinux module `nginx_upstream`
where the host lacks it and gives TCP port 28626 its type, `nginx_upstream_port_t`; generates the certificate, or
checks the pair in place, before it touches the installed build, so a pair that fails the check leaves the previous
build running; installs the backend in `/usr/local/lib/atr-webui`, the collector and the certificate script in
`/usr/local/libexec/atr-webui`, the units, and the `sysusers.d` and `tmpfiles.d` files; creates the `atr-webui`
account and the snapshot directory; creates the session key and, for the operator who ran `sudo`, an API key
([API keys and sign-in](api-keys-and-sign-in.md)); restores the SELinux label of every path it installs; and reloads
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

From another machine, forward the port over SSH, trust the root there ([Trust](https-and-certificates.md#trust)), and open
`https://atr.localhost:28626`:

```bash
ssh -L 28626:127.0.0.1:28626 admin@host
```
