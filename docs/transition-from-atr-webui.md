# Move an install from the `atr-webui` names

**Temporary.** This guide is for a host where ATR Web Eye was installed while its units, account and directories were
named `atr-webui`, and for a host where it was installed while the collector saved one run of every report,
`snapshots/runs/<id>` with one `snapshots/current`, where it now saves one capture per report under
`snapshots/reports/`. It is also for a host where ATR Web Eye answered to `atr.localhost`, in place of
`atr-eye.localhost`. It, the transition block of `packaging/install.sh` and that block's checks in
`tests/packaging/install.sh` are removed before the first tagged release. [Install](install.md#installed-names)
lists the present names.

Run the blocks in order from a checkout that is built as [Install](install.md) describes, and stop at the first
line that fails. A host under the present names that holds `/var/lib/atr-web/snapshots/runs` starts at
[An install under the present names](#an-install-under-the-present-names), and one that lacks the name
`atr-eye.localhost` alone at [The name `atr-eye.localhost`](#the-name-atr-eyelocalhost).

## 1. Stop the earlier units

```bash
sudo systemctl disable --now atr-webui.socket atr-webui.service atr-webui-snapshot.timer
sudo systemctl stop atr-webui-snapshot.service
```

`atr-webui.socket` holds port 28626, which `atr-web-eye.socket` binds. The second line ends a collection that the
timer started before it was disabled, so the collector is not writing the snapshot tree while the tree moves.

## 2. Move the state and the drop-ins

```bash
sudo mkdir /etc/atr-web
sudo mv -T /etc/atr-webui /etc/atr-web/eye
sudo mv -T /var/lib/atr-webui /var/lib/atr-web
mkdir -p ~/.config/atr-web && mv -T ~/.config/atr-webui ~/.config/atr-web/eye
```

The lines carry the API keys, the session key and the certificate directory, the snapshots, and the operator's API
key to their present paths. Each operator with an API key runs the last line in their own account.

`mkdir` without `-p` and `mv -T` name the exact destination: where `/etc/atr-web` or a destination that holds
files is already there, the line fails and does not put the earlier directory inside it. That is the state after
a first install under the present names ran beside the earlier one. The two installs then have keys and roots of
their own, and these lines do not merge them: keep one, and move the other's directories out of the way first.

A unit's drop-in directory moves to the present unit's name. Each line moves the directory of one unit and does
not change a file for a unit without one:

```bash
cd /etc/systemd/system
[ ! -d atr-webui.socket.d ] || sudo mv -T atr-webui.socket.d atr-web-eye.socket.d
[ ! -d atr-webui.service.d ] || sudo mv -T atr-webui.service.d atr-web-eye.service.d
[ ! -d atr-webui-snapshot.service.d ] || sudo mv -T atr-webui-snapshot.service.d atr-web-collector.service.d
[ ! -d atr-webui-snapshot.timer.d ] || sudo mv -T atr-webui-snapshot.timer.d atr-web-collector.timer.d
cd -
```

The drop-ins hold the listener's addresses and the names the service answers to
([socket drop-ins](https-and-certificates.md#addresses-socket-drop-ins)), so they are in place before the present
units start. A drop-in that names an earlier unit or path, such as `Snapshots__Root=/var/lib/atr-webui/snapshots`,
takes the present name by hand.

## 3. Build, install and start the listener

```bash
npm ci --prefix src/ATR.Web.Client && npm run --prefix src/ATR.Web.Client build
rm -rf publish && dotnet publish src/ATR.Web.Eye -c Release -o publish
sudo bash packaging/install.sh
sudo /usr/local/libexec/atr-web/atr-web-certificate.sh generate --replace --tls-host atr-eye.localhost
sudo systemctl start atr-web-eye.socket
```

`install.sh` installs `publish/` as it is, so the build is of this checkout: a `publish/` from before the present
names reads its snapshots from `/var/lib/atr-webui`, and `install.sh` refuses it.

`install.sh` finds the certificate pair, the key file and the session key in place: it checks the pair and keeps the
secrets. The line after it generates a pair for the present name, whose new root each client imports
([The name `atr-eye.localhost`](#the-name-atr-eyelocalhost)); the API keys stay valid, and each browser signs in
again under that name. It gives the entries of
`/var/lib/atr-web/snapshots` the group `atr-web-snapshots`, which `atr-web-eye.service` reads them through, and
prints one line that says so; it changes the group of each entry, the `current` link itself included, and does not
change a mode or remove an entry. It reloads systemd, which reads the moved drop-ins.

## 4. Read the overview with the moved key

```bash
curl -sf --cacert /etc/atr-web/eye/ws-certs.d/0-self-signed-ca.pem \
    -H @<(sed 's/^/X-Api-Key: /' ~/.config/atr-web/eye/api-key) https://atr-eye.localhost:28626/api/overview \
    | grep -o '"verdict":"[^"]*"'
```

The line prints five verdicts: the service read the snapshot tree that moved, with the key that moved. Each is
`"verdict":"NotCollected"`, since the service reads one capture per report and the moved tree holds the earlier
runs alone. It prints nothing, and fails, where the service refused the key or answered with an error, since `-f`
makes `curl` fail on such an answer. The name, the port and the root in the line are those of an install without
drop-ins; a host with another name or port, or with an operator's certificate, uses its own. After a line that
printed nothing, `sudo journalctl -u atr-web-eye.service -n 20` has the reason the service logged.

## 5. Move the earlier runs aside, then collect

```bash
sudo mv -T /var/lib/atr-web/snapshots/runs /var/lib/atr-web/unused-earlier-runs
sudo rm /var/lib/atr-web/snapshots/current
sudo systemctl start atr-web-collector.service
curl -sf --cacert /etc/atr-web/eye/ws-certs.d/0-self-signed-ca.pem \
    -H @<(sed 's/^/X-Api-Key: /' ~/.config/atr-web/eye/api-key) https://atr-eye.localhost:28626/api/overview \
    | grep -o '"snapshotId":"[^"]*"'
sudo systemctl enable --now atr-web-eye.socket atr-web-collector.timer
```

The first two lines take the runs and the link of the earlier layout out of the snapshot tree, while no collector
runs; `mv -T` fails, and moves nothing, where the destination exists. The third saves the first capture of each
report, and the `curl` line prints five `"snapshotId":"<id>"` lines, one per report. The last line enables the
timer once they printed. The earlier runs stay in `/var/lib/atr-web/unused-earlier-runs`, which nothing reads, and

```bash
sudo rm -r /var/lib/atr-web/unused-earlier-runs
```

removes them.

## An install under the present names

A host installed as `atr-web-eye` while the collector saved one run of every report holds
`/var/lib/atr-web/snapshots/runs` and `/var/lib/atr-web/snapshots/current`. The service of this checkout does not
read them. Stop the collector, install, move them aside and collect:

```bash
sudo systemctl stop atr-web-collector.timer atr-web-collector.service
npm ci --prefix src/ATR.Web.Client && npm run --prefix src/ATR.Web.Client build
rm -rf publish && dotnet publish src/ATR.Web.Eye -c Release -o publish
sudo bash packaging/install.sh
sudo /usr/local/libexec/atr-web/atr-web-certificate.sh generate --replace --tls-host atr-eye.localhost
sudo mv -T /var/lib/atr-web/snapshots/runs /var/lib/atr-web/unused-earlier-runs
sudo rm /var/lib/atr-web/snapshots/current
sudo systemctl restart atr-web-eye.service
sudo systemctl start atr-web-collector.service
curl -sf --cacert /etc/atr-web/eye/ws-certs.d/0-self-signed-ca.pem \
    -H @<(sed 's/^/X-Api-Key: /' ~/.config/atr-web/eye/api-key) https://atr-eye.localhost:28626/api/overview \
    | grep -o '"snapshotId":"[^"]*"'
sudo systemctl start atr-web-collector.timer
```

The `curl` line prints five `"snapshotId":"<id>"` lines, one per report, from the captures the collector saved.
`sudo rm -r /var/lib/atr-web/unused-earlier-runs` then removes the earlier runs.

## The name `atr-eye.localhost`

ATR Web Eye answered to `atr.localhost`. It answers to `atr-eye.localhost` now, and does not start with a pair that
lacks that name. Install the build, generate the pair again and restart:

```bash
npm ci --prefix src/ATR.Web.Client && npm run --prefix src/ATR.Web.Client build
rm -rf publish && dotnet publish src/ATR.Web.Eye -c Release -o publish
sudo bash packaging/install.sh
sudo /usr/local/libexec/atr-web/atr-web-certificate.sh generate --replace --tls-host atr-eye.localhost
sudo systemctl restart atr-web-eye.service
curl -sf --cacert /etc/atr-web/eye/ws-certs.d/0-self-signed-ca.pem https://atr-eye.localhost:28626/up
```

The last line prints `up`. The running service keeps the earlier build and the earlier pair until the restart.

- **The generated set has a new root.** Each client imports it
  ([Trust](https-and-certificates.md#trust)) and then removes the old one, which no service presents any more.
- **A pair with more names.** `--tls-host` states every DNS name of the pair, so a pair that also holds a name of the
  host's own takes that name in the same line. The closing lines of `install.sh` print the command with the names the
  installed pair has.
- **A root kept with `--tls-keep-root`** does not permit the new name: the generation needs a new root, which
  `--tls-keep-root` keeps again.
- **An operator's pair** takes the new name from its own CA, before the restart.
- **A drop-in of `atr-web-eye.service`** that sets `AllowedHosts` or `Session__Host` to `atr.localhost` takes
  `atr-eye.localhost` by hand, and so does a line of `/etc/hosts`. The service does not start while `Session:Host` is
  not among `AllowedHosts`.
- **Browsers** open `https://atr-eye.localhost:28626` and sign in again, since a session belongs to one host name. API
  keys do not change.

To go back to an earlier build, run `sudo /usr/local/libexec/atr-web/atr-web-certificate.sh restore`, which returns to
the pair under `atr.localhost`, install that build and restart the service.

## What `install.sh` does on such a host

`install.sh` does not read, change or remove a path of the earlier install: the units, `/etc/atr-webui`,
`/var/lib/atr-webui`, `/usr/local/lib/atr-webui`, `/usr/local/libexec/atr-webui`, the `sysusers.d` and `tmpfiles.d`
files named `atr-webui.conf`, the account and the group `atr-webui`.

- **While `/etc/systemd/system` holds an earlier unit**, the run starts with a line that names this guide, and its
  closing lines put a `sudo systemctl disable --now` line with the earlier units the host has ahead of the line that
  enables the present ones.
- **Without the moves of block 2 the run is a first install.** It needs `--tls-org` and `--tls-unit`, generates
  a new root, which each client has to trust, and writes a new session key and a new API key
  ([Install](install.md)). The earlier snapshots stay in `/var/lib/atr-webui`, and the collector's next run fills
  `/var/lib/atr-web/snapshots`.

A root kept with `--tls-keep-root` keeps its file name, `atr-webui-root_<node>_<time>.key`: `--tls-root-key` takes
the file's path, and a root kept from here on is named `atr-web-eye-root_<node>_<time>.key`.

## Go back

Until the earlier install is removed, its build, units, account and group are on the host, and it returns with the
pair under `atr.localhost`, which `restore` puts back, and the moves of block 2 reversed. The earlier units start
last, after their state and their drop-ins are back. Their service reads `snapshots/current`, which block 5 removed,
so its overview has no `snapshotId` until their collector, which the last line below enables, saves its first run;
the check before that line reads the verdicts.

```bash
sudo systemctl disable --now atr-web-eye.socket atr-web-eye.service atr-web-collector.timer
sudo systemctl stop atr-web-collector.service
sudo /usr/local/libexec/atr-web/atr-web-certificate.sh restore
[ ! -d /var/lib/atr-webui ] || sudo rmdir /var/lib/atr-webui/snapshots /var/lib/atr-webui
sudo mv -T /etc/atr-web/eye /etc/atr-webui
sudo mv -T /var/lib/atr-web /var/lib/atr-webui
sudo chgrp -hR atr-webui /var/lib/atr-webui
mv -T ~/.config/atr-web/eye ~/.config/atr-webui
```

The fourth line is for a host that was restarted after block 2: `/etc/tmpfiles.d/atr-webui.conf` is still
installed, and at boot it creates `/var/lib/atr-webui` and its `snapshots` directory again, empty, which the move
does not replace. `rmdir` removes the two only while they are empty. The `chgrp` line returns the snapshot tree to
the group `atr-webui.service` reads it through. Each operator who moved an API key runs the last line.

```bash
cd /etc/systemd/system
[ ! -d atr-web-eye.socket.d ] || sudo mv -T atr-web-eye.socket.d atr-webui.socket.d
[ ! -d atr-web-eye.service.d ] || sudo mv -T atr-web-eye.service.d atr-webui.service.d
[ ! -d atr-web-collector.service.d ] || sudo mv -T atr-web-collector.service.d atr-webui-snapshot.service.d
[ ! -d atr-web-collector.timer.d ] || sudo mv -T atr-web-collector.timer.d atr-webui-snapshot.timer.d
cd -
sudo systemctl daemon-reload
```

Take back each edit made in a drop-in by hand before the reload. The earlier units then start with the addresses and names they had:

```bash
sudo systemctl start atr-webui.socket
curl -sf --cacert /etc/atr-webui/ws-certs.d/0-self-signed-ca.pem \
    -H @<(sed 's/^/X-Api-Key: /' ~/.config/atr-webui/api-key) https://atr.localhost:28626/api/overview \
    | grep -o '"verdict":"[^"]*"'
sudo systemctl enable --now atr-webui.socket atr-webui-snapshot.timer
```

The `curl` line prints the reports' verdicts, `NotCollected` until the earlier collector's first run: the earlier
service answered with the key that moved back. It prints nothing, and fails, where the service refused the key.

## Remove the earlier install

Remove it after the `curl` line of block 5 printed a `snapshotId` for each report. The page and `/up` answer
without reading a report, so they do not show that the key moved.

```bash
sudo rm /etc/systemd/system/atr-webui.socket /etc/systemd/system/atr-webui.service \
    /etc/systemd/system/atr-webui-snapshot.service /etc/systemd/system/atr-webui-snapshot.timer
sudo rm /etc/sysusers.d/atr-webui.conf /etc/tmpfiles.d/atr-webui.conf
sudo rm -r /usr/local/lib/atr-webui /usr/local/libexec/atr-webui
sudo systemctl daemon-reload
sudo find /etc /var /usr/local -xdev \( -user atr-webui -o -group atr-webui \)
sudo userdel atr-webui
```

The `find` line prints the files that still belong to the account or the group. A file keeps the numeric id after
`userdel`, and an account or group created later can receive that id, so remove or re-own each printed path first:
on a host where block 2 did not run, `/var/lib/atr-webui` holds the earlier snapshots under the group, and on
a host restarted after block 2 it is the empty directory `tmpfiles.d` created again. `userdel` removes the group
`atr-webui` with the account where `/etc/login.defs` sets `USERGROUPS_ENAB yes`, the EL default;
`sudo groupdel atr-webui` removes it on a host that sets `no`.
