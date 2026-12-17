# Move an install from the `atr-webui` names

**Temporary.** This guide is for a host where ATR Eye was installed while its units, account and directories were
named `atr-webui`. It, the transition block of `packaging/install.sh` and that block's checks in
`tests/packaging/install.sh` are removed before the first tagged release. [Install](install.md#installed-names)
lists the present names.

Run the blocks in order from a checkout that is built as [Install](install.md) describes, and stop at the first
line that fails.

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

A unit's drop-in directory moves to the present unit's name, for each unit the host has one for:

```bash
sudo mv -T /etc/systemd/system/atr-webui.socket.d /etc/systemd/system/atr-web-eye.socket.d
sudo mv -T /etc/systemd/system/atr-webui.service.d /etc/systemd/system/atr-web-eye.service.d
sudo mv -T /etc/systemd/system/atr-webui-snapshot.service.d /etc/systemd/system/atr-web-collector.service.d
sudo mv -T /etc/systemd/system/atr-webui-snapshot.timer.d /etc/systemd/system/atr-web-collector.timer.d
```

The drop-ins hold the listener's addresses and the names the service answers to
([socket drop-ins](https-and-certificates.md#addresses-socket-drop-ins)), so they are in place before the present
units start. A drop-in that names an earlier unit or path, such as `Snapshots__Root=/var/lib/atr-webui/snapshots`,
takes the present name by hand.

## 3. Install, check, then start the collector

```bash
sudo bash packaging/install.sh
sudo systemctl start atr-web-eye.socket
curl -s --cacert /etc/atr-web/eye/ws-certs.d/0-self-signed-ca.pem \
    -H @<(sed 's/^/X-Api-Key: /' ~/.config/atr-web/eye/api-key) https://atr.localhost:28626/api/overview
sudo systemctl enable --now atr-web-eye.socket atr-web-collector.timer
```

`install.sh` finds the certificate pair, the key file and the session key in place: it checks the pair and keeps the
secrets, so the root that clients trust and each browser session stay valid. It gives the entries of
`/var/lib/atr-web/snapshots` the group `atr-web-snapshots`, which `atr-web-eye.service` reads them through, and
prints one line that says so; it changes the group of each entry, the `current` link itself included, and does not
change a mode or remove an entry. It reloads systemd, which reads the moved drop-ins.

The `curl` line uses the name, the port and the root of an install without drop-ins; a host with another name or
port, or with an operator's certificate, uses its own. The answer is the overview of the snapshot that moved, read
with the key that moved. The last line comes after that answer: the collector's first run saves a new snapshot and
makes it the current one.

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

Until the earlier install is removed, its build, units, account and group are on the host, and it returns with
the moves of block 2 reversed:

```bash
sudo systemctl disable --now atr-web-eye.socket atr-web-eye.service atr-web-collector.timer
sudo systemctl stop atr-web-collector.service
sudo mv -T /etc/atr-web/eye /etc/atr-webui
sudo mv -T /var/lib/atr-web /var/lib/atr-webui
mv -T ~/.config/atr-web/eye ~/.config/atr-webui
sudo chgrp -hR atr-webui /var/lib/atr-webui
sudo systemctl enable --now atr-webui.socket atr-webui-snapshot.timer
```

The `chgrp` line returns the snapshot tree to the group `atr-webui.service` reads it through. A drop-in directory
that moved goes back to its earlier name the same way, followed by `sudo systemctl daemon-reload`.

## Remove the earlier install

Remove it after the `curl` line of block 3 answers with the reports and `sudo systemctl start
atr-web-collector.service` exits 0. The page and `/up` answer without reading a report, so they do not show that
the key and the snapshots moved.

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
on a host where block 2 did not run, `/var/lib/atr-webui` holds the earlier snapshots under the group. `userdel`
removes the group `atr-webui` with the account where `/etc/login.defs` sets `USERGROUPS_ENAB yes`, the EL default;
`sudo groupdel atr-webui` removes it on a host that sets `no`.
