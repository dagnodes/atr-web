# Move an install from the `atr-webui` names

**Temporary.** This guide is for a host where ATR Eye was installed while its units, account and directories were
named `atr-webui`. It, the transition block of `packaging/install.sh` and that block's checks in
`tests/packaging/install.sh` are removed before the first tagged release. [Install](install.md#installed-names)
lists the present names.

```bash
sudo systemctl disable --now atr-webui.socket atr-webui.service atr-webui-snapshot.timer
sudo mkdir -p /etc/atr-web
sudo mv /etc/atr-webui /etc/atr-web/eye
sudo mv /var/lib/atr-webui /var/lib/atr-web
mkdir -p ~/.config/atr-web && mv ~/.config/atr-webui ~/.config/atr-web/eye
sudo bash packaging/install.sh
sudo systemctl enable --now atr-web-eye.socket atr-web-collector.timer
```

The lines run from a checkout that is built as [Install](install.md) describes. The first line stops the earlier
units: `atr-webui.socket` holds port 28626, which `atr-web-eye.socket` binds. The three `mv` lines carry the API
keys, the session key and the certificate directory, the snapshots, and the operator's API key to their present
paths, so `install.sh` finds the certificate pair, the key file and the session key in place. It checks the pair
and keeps the secrets, and the root that clients trust and each browser session stay valid. Each operator with an
API key runs the `~/.config` line in their own account.

`install.sh` gives the moved snapshot tree the group `atr-web-snapshots`, which `atr-web-eye.service` reads it
through, and prints one line that says so. It changes the group of each entry, including the `current` link itself,
and does not change a mode or remove an entry.

## What `install.sh` does on such a host

`install.sh` does not read, change or remove a path of the earlier install: the units, `/etc/atr-webui`,
`/var/lib/atr-webui`, `/usr/local/lib/atr-webui`, `/usr/local/libexec/atr-webui`, the `sysusers.d` and `tmpfiles.d`
files named `atr-webui.conf`, the account and the group `atr-webui`.

- **While `/etc/systemd/system` holds an earlier unit**, the run starts with a line that names this guide, and its
  closing lines put a `sudo systemctl disable --now` line with the earlier units the host has ahead of the line that
  enables the present ones.
- **Without the `mv` lines the run is a first install.** It needs `--tls-org` and `--tls-unit`, generates a new
  root, which each client has to trust, and writes a new session key and a new API key
  ([Install](install.md)). The earlier snapshots stay in `/var/lib/atr-webui`, and the collector's next run fills
  `/var/lib/atr-web/snapshots`.

## Drop-ins and a kept root

A drop-in belongs to a unit's name, so one written for an earlier unit moves to the present unit's directory:

```bash
sudo mv /etc/systemd/system/atr-webui.socket.d /etc/systemd/system/atr-web-eye.socket.d
sudo mv /etc/systemd/system/atr-webui.service.d /etc/systemd/system/atr-web-eye.service.d
sudo systemctl daemon-reload
```

A root kept with `--tls-keep-root` keeps its file name, `atr-webui-root_<node>_<time>.key`: `--tls-root-key` takes
the file's path, and a root kept from here on is named `atr-web-eye-root_<node>_<time>.key`.

## Remove the earlier install

After `https://atr.localhost:28626` answers from the present units:

```bash
sudo rm /etc/systemd/system/atr-webui.socket /etc/systemd/system/atr-webui.service \
    /etc/systemd/system/atr-webui-snapshot.service /etc/systemd/system/atr-webui-snapshot.timer
sudo rm /etc/sysusers.d/atr-webui.conf /etc/tmpfiles.d/atr-webui.conf
sudo rm -r /usr/local/lib/atr-webui /usr/local/libexec/atr-webui
sudo systemctl daemon-reload
sudo userdel atr-webui
```

`userdel` removes the group `atr-webui` with the account where `/etc/login.defs` sets `USERGROUPS_ENAB yes`, the EL
default; `sudo groupdel atr-webui` removes it on a host that sets `no`. On a host where the `mv` lines did not run,
`/etc/atr-webui`, `/var/lib/atr-webui` and `~/.config/atr-webui` hold the earlier keys, certificates and snapshots
until the operator removes them.
