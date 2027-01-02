# HTTPS and certificates

The service speaks HTTPS alone, TLS 1.3 and HTTP/1.1, on every socket systemd passes it. There is no HTTP listener and
no redirect: a request in clear text fails the TLS handshake. The host's crypto policy chooses the key exchange, the
cipher suites and the signature algorithms, since .NET hands the handshake to the system's OpenSSL.

## Why these defaults

| Default | Why |
|---|---|
| The key exchange `X25519MLKEM768`, when the host and the browser both support it | It protects against someone who records the traffic today and decrypts it later with a quantum computer. |
| A certificate signed with ECDSA P-384 | Current browsers and Java versions accept it. A signature only matters at the moment of connecting, so a post-quantum signature would not protect recorded traffic better. |
| A root certificate whose key is discarded | The script uses the key once, to sign the service's certificate, and never writes it to a file. Nobody can sign another certificate with it. See [`packaging/atr-web-certificate.sh`](../packaging/atr-web-certificate.sh). |

EL 10.1 and later use this key exchange by default. On EL 9.7 and later, you turn it on for the whole system:

1. Read the current policy with `update-crypto-policies --show`.
2. Set the same policy with `:PQ` added, for example `sudo update-crypto-policies --set DEFAULT:PQ`.
3. Restart the system.

The default certificate works with current browsers, and with the ATR plugin for Rider.

You can also choose a post-quantum signature (ML-DSA):

```bash
sudo /usr/local/libexec/atr-web/atr-web-certificate.sh generate --replace --tls-algorithm ml-dsa-65
```

Java programs can connect to an ML-DSA certificate from Java 28 on. Rider 2026.3 runs on Java 25, so keep the default
certificate if you use the plugin.

## The certificate directory

`/etc/atr-web/eye/ws-certs.d` holds the certificates the service may present, in the form Cockpit uses, per base name:

| File | Mode | Holds |
|---|---|---|
| `<name>.cert` | 0644 | the leaf, then its intermediates, each issued by the next, in PEM; certificates alone |
| `<name>.key` | 0600 | the leaf's private key in PEM, not encrypted, since the service starts unattended |
| `<name>-ca.pem` | 0644 | the root the chain ends in, for clients to trust; the service does not send it |

A file counts when it is a regular file named `<base>.cert`, `<base>.key` or `<base>-ca.pem`, the base matching
`[A-Za-z0-9][A-Za-z0-9.-]{0,63}`; a name with `_` never counts, since systemd names a file in a subdirectory after its
path with `_`. The service presents the `.cert` whose complete file name is last in byte order,
with the `.key` of the same base name, as `cockpit-tls` does, and does not start when that pair fails a check: it
does not fall back to an earlier pair. `/etc/atr-web/eye` is `root:root 0755`, so a client reads the public files in
place; `api-keys`, `session-key` and every `.key` stay 0600.

`atr-web-eye.service` loads the directory with `LoadCredential=tls:/etc/atr-web/eye/ws-certs.d`, which copies each file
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
sudo /usr/local/libexec/atr-web/atr-web-certificate.sh check
```

`check` runs the same file checks on the selected pair, prints what a client sees, and prints an `openssl s_client`
line that verifies a connection to port 28626. The checks that depend on the service's configuration are the
service's at start.

## The generated set

The first install generates three files: the root certificate `0-self-signed-ca.pem`, the service's certificate
`0-self-signed.cert`, and its key `0-self-signed.key`. The certificate is for `atr-eye.localhost` and lasts 397 days.

The root's name shows where it comes from: `DagNodes WEB (node-a) ATR Web Root CA 20261213T150207Z`. These are the
organisation, the unit, the computer and the time. The root is limited to the names of the service's certificate.

### Replace the certificate

1. Generate a new one:

   ```bash
   sudo /usr/local/libexec/atr-web/atr-web-certificate.sh generate --replace
   ```

2. [Trust it](#trust-the-certificate). It has a new root, so the computer does not know it yet.
3. Restart the service, then quit and reopen the browser:

   ```bash
   sudo systemctl restart atr-web-eye.service
   ```

If you imported the root on other machines, import the new one there before step 3. Delete the old one afterwards.

The new certificate keeps the names and the algorithm of the old one. To change them, add `--tls-org`, `--tls-unit`,
`--tls-node`, `--tls-host`, `--tls-ip`, `--tls-no-ip` or `--tls-algorithm`.

To go back, run the script with `restore` instead of `generate --replace`, then continue with step 2. The script keeps
the previous certificate in `/etc/atr-web/eye/ws-certs.previous`.

### When something goes wrong

- **The browser shows an error and offers no exception.** The browser does not trust the new root yet. Once it has opened
  the page without a warning, it refuses exceptions for a year (`Strict-Transport-Security`). Trust the certificate, then
  reopen the browser. This rule covers every port of `atr-eye.localhost`, so a development server uses
  `atr-eye-dev.localhost`.
- **The service does not start after a replacement.** It may have started while the files were being exchanged. systemd
  starts it again by itself. If it stays down, run `sudo systemctl restart atr-web-eye.service`.
- **The script was interrupted.** Run it again. It finishes or undoes the earlier run first, and tells you which.

## A kept root

By default the script discards the root's key, and this is the safer choice. The key exists for a moment in the memory of
a process that runs as root. Only root could read it there, and root can add a trusted certificate anyway.

Keep the key only if importing a new root on many machines at every renewal is too much work. You then have to guard it.
Anyone who gets the key can sign certificates that those machines accept. Java programs would accept them for any name.

Create a root and keep its key:

```bash
sudo /usr/local/libexec/atr-web/atr-web-certificate.sh generate --replace --tls-keep-root /run/media/admin/vault
```

- The directory has to exist and lie outside `/etc/atr-web/eye`. Use an encrypted external drive.
- The script asks for a passphrase of at least 12 characters and encrypts the key with it (AES-256).
- The root lasts five years. `--tls-root-days` changes that.

At the next renewal, sign with the kept key. The machines that trust the root need no change:

```bash
sudo /usr/local/libexec/atr-web/atr-web-certificate.sh generate --replace \
    --tls-root-key /run/media/admin/vault/atr-web-eye-root_node-a_20261213T150207Z.key
```

The service's certificate still lasts 397 days, and never longer than the root. A kept root only works for the names and
addresses it was made for. For a new name, create a new root.

## An operator's pair

An operator's pair from the organisation's own CA, copied as root, the key first:

```bash
sudo install -m 0600 -o root -g root site.key /etc/atr-web/eye/ws-certs.d/50-site.key
sudo install -m 0644 -o root -g root site-chain.pem /etc/atr-web/eye/ws-certs.d/50-site.cert
sudo install -m 0644 -o root -g root site-root.pem /etc/atr-web/eye/ws-certs.d/50-site-ca.pem
sudo /usr/local/libexec/atr-web/atr-web-certificate.sh check
sudo systemctl restart atr-web-eye.service
```

Any name that sorts after `0-self-signed` is selected. The `-ca.pem` is optional: without it the chain is not checked
against a root, and clients use the system store or the issuer's root. The certificate needs the names in
`AllowedHosts` ([Configuration](configuration.md)). Removing a selected pair selects the next one down, which can be
another pair, a generated pair that has expired, or none: `check` after the removal and before the restart shows
which. The scripts of this project never write, replace or remove a file whose name is not `0-self-signed`.

## Trust the certificate

Browsers show a warning until your computer trusts the root certificate. The first install offers to add it. You can
also do it later:

```bash
sudo /usr/local/libexec/atr-web/atr-web-certificate.sh trust
```

This adds the root to the system's trusted certificates, for websites only. Quit the browser completely, then open
`https://atr-eye.localhost:28626`.

- **After you replace the certificate**, run `trust` again. The new root takes the place of the old one.
- **To undo it**, run the script with `untrust`. Do this before you remove ATR Web.
- **If you use a certificate from your organisation**, `trust` does not apply. Ask your administrator if the browser
  shows a warning.

### In one browser alone

Some browsers do not use the system's trusted certificates, for example a Flatpak or a Snap. A browser on another
machine does not know the root either. Import the root into such a browser yourself.

1. Copy `/etc/atr-web/eye/ws-certs.d/0-self-signed-ca.pem` to the machine with the browser.
2. Run this command on both machines. The fingerprints have to be the same:

   ```bash
   openssl x509 -in 0-self-signed-ca.pem -noout -fingerprint -sha256
   ```

3. Import the file:
   - **Firefox:** open Settings, Privacy & Security, Certificates, View Certificates, **Authorities**, and choose Import.
     Tick only **Trust this CA to identify websites**.
   - **Chromium and Chrome:** open `chrome://certificate-manager`, Local certificates, Installed by you. Choose Import
     beside **Trusted Certificates**.

Repeat this after each replacement, and delete the old root.

`trust` is tested with Firefox on EL 10. Chromium is not tested.

## Addresses: socket drop-ins

The address is the socket unit's, and a drop-in changes it; `install.sh` replaces its unit files and never writes into
`atr-web-eye.socket.d` or `atr-web-eye.service.d`. The service serves every socket it is passed:

```ini
# /etc/systemd/system/atr-web-eye.socket.d/listen.conf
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
  lines in a drop-in of the service; with `Session:Host` set to that name, `atr-eye.localhost` serves API keys alone:

  ```ini
  # /etc/systemd/system/atr-web-eye.service.d/name.conf
  [Service]
  Environment=AllowedHosts=atr-eye.localhost;atr.example.org
  Environment=Session__Host=atr.example.org
  ```

- a certificate that holds every name in `AllowedHosts`, or the service does not start. `--tls-host` states the
  leaf's whole list of DNS names and `--tls-ip` its whole list of addresses, each list replacing the one the leaf
  had, so a regeneration names `atr-eye.localhost` again beside the new name, and an address again where it keeps one:

  ```bash
  sudo /usr/local/libexec/atr-web/atr-web-certificate.sh generate --replace \
      --tls-host atr-eye.localhost --tls-host atr.example.org --tls-ip 192.0.2.10
  ```

  An operator's pair serves as well;
- for another port, `semanage port -a -t nginx_upstream_port_t -p tcp <port>`: `install.sh` labels 28626 alone.

What it gives up: on this host the port's SELinux type keeps agent sessions away, while a remote client is held by TLS
and the API key alone; the failed-attempt limit is one count for the service, so a remote client that sends refused
keys delays every sign-in; the 100 connections the service holds are every client's together, so a client that
fills them keeps the others out; and the reports describe the host's security posture.
