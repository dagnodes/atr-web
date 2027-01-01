# HTTPS and certificates

The service speaks HTTPS alone, TLS 1.3 and HTTP/1.1, on every socket systemd passes it. There is no HTTP listener and
no redirect: a request in clear text fails the TLS handshake. The host's crypto policy chooses the key exchange, the
cipher suites and the signature algorithms, since .NET hands the handshake to the system's OpenSSL. Under the
`FUTURE` policy with OpenSSL 3.5 a connection negotiates the hybrid group `X25519MLKEM768`, which protects recorded
traffic against a later quantum computer whatever the certificate's algorithm. Refusing the classical groups is
a crypto-policy subpolicy of the host (`update-crypto-policies`), not a setting of this service.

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

The first install generates `0-self-signed.cert`, `0-self-signed.key` and `0-self-signed-ca.pem`: a root and a leaf for
`atr-eye.localhost`, ECDSA P-384, valid for 397 days. The root's subject names the organisation, the unit, the node and
the time (`DagNodes PROD (node-a) ATR Web Root CA 20261213T150207Z`), so it stands beside the organisation's other
roots in a trust list, and its name constraints permit the leaf's names alone. The script draws the root's key in
memory, signs the leaf, and drops the key: nothing signs under that root again, so every new leaf comes with a new
root, which every client imports again.

```bash
sudo /usr/local/libexec/atr-web/atr-web-certificate.sh generate --replace
sudo systemctl restart atr-web-eye.service
```

`generate --replace` draws a new set and keeps the organisation, the unit, the node, the names and the algorithm of
the one it replaces; `--tls-host`, `--tls-ip`, `--tls-no-ip`, `--tls-node` and `--tls-algorithm` (`ecdsa-p384`,
`ml-dsa-65`, `ml-dsa-87`) change them. The replaced set moves to `/etc/atr-web/eye/ws-certs.previous`, and `restore`
returns to it while a client still trusts the old root. A run that was stopped in the middle is finished or undone
by the next run of the script or of `install.sh`.

The yearly replacement, in this order:

1. `generate --replace`, and compare the root's SHA-256 fingerprint it prints with the new `0-self-signed-ca.pem`;
2. import the new root on every client, keeping the old one, which the running service's leaf still needs;
3. `systemctl restart atr-web-eye.service`, which presents the new leaf from then on;
4. verify the service under the new root alone, with the `openssl s_client` line that `check` prints or
   `curl --cacert /etc/atr-web/eye/ws-certs.d/0-self-signed-ca.pem https://atr-eye.localhost:28626/up`;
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
`sudo systemctl restart atr-web-eye.service`. To rule the moment out, at the price of a service that is down while
the script runs, stop both units around it:

```bash
sudo systemctl stop atr-web-eye.socket atr-web-eye.service
sudo /usr/local/libexec/atr-web/atr-web-certificate.sh generate --replace
sudo systemctl start atr-web-eye.socket
```

The order matters more in a browser. A response under `atr-eye.localhost` carries
`Strict-Transport-Security: max-age=31536000`, and a browser that has opened the page once without a certificate error keeps that policy for a
year: from then on it shows no way past a certificate error for `atr-eye.localhost`. A browser that meets the new leaf
before it holds the new root cannot open the page until the root is imported, and an exception is no longer offered.
The policy is the host name's on every port, so that browser also takes `http://atr-eye.localhost:<any port>` to
`https://`; a development server has the name `atr-eye-dev.localhost` for that reason, and sends no such header. The
service gives the policy for the DNS names in `AllowedHosts` alone, and never for `localhost`, which is every local
program's name: the refusal of a request under another name carries none.

## A kept root

Where importing a root on every client at each renewal costs more than keeping a key safe, the operator keeps the
root's key and signs later leaves under the same root:

```bash
sudo /usr/local/libexec/atr-web/atr-web-certificate.sh generate --replace --tls-keep-root /run/media/admin/vault
sudo /usr/local/libexec/atr-web/atr-web-certificate.sh generate --replace \
    --tls-root-key /run/media/admin/vault/atr-web-eye-root_node-a_20261213T150207Z.key
```

The first command writes the new root's key and certificate into the named directory, which must exist and lie outside
`/etc/atr-web/eye`: an external encrypted drive, mounted for the run, is the place for it. The key is encrypted
(PKCS #8, AES-256, PBKDF2-SHA256 with 600000 iterations) under a passphrase of 12 characters or more that the script
reads from the terminal, never from an argument, the environment or a file. A kept root lasts five years
(`--tls-root-days` changes it); each leaf lasts 397 days, and ends with the root at the latest. The second command
reads the passphrase once and signs a new leaf under the kept root, so the clients keep the root they trust. Its
names stay inside the root's name constraints: a new name needs a new root. A kept root made without `--tls-ip`
excludes every IP address. A root used once and dropped stays the stronger form, and the default: a kept key that
leaks signs, for a client that honours name constraints, for the root's DNS names and the names below them, and its
addresses, until the root ends. `install.sh` never keeps a root.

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

## Trust

```bash
curl --cacert /etc/atr-web/eye/ws-certs.d/0-self-signed-ca.pem https://atr-eye.localhost:28626/up
```

A browser imports the selected pair's `-ca.pem` as a certificate authority, after the operator compares its SHA-256
fingerprint with the one the script printed. The root goes under **Authorities**, not *Your Certificates*, which
holds the browser's own client certificates and their keys. In Firefox:

1. Where an exception was accepted for the address before, remove it: Settings, Privacy & Security, Certificates,
   View Certificates, **Servers**, the entry for `atr-eye.localhost:28626`, Delete. An exception hides whether the root
   works.
2. **Authorities**, Import, and the file `/etc/atr-web/eye/ws-certs.d/0-self-signed-ca.pem`; in the file dialog,
   Ctrl+L takes a typed path. Tick **Trust this CA to identify websites** alone.
3. View the imported authority and compare its SHA-256 fingerprint with the root's that `generate` and `check`
   print.
4. Open `https://atr-eye.localhost:28626` in a new tab: no warning page, and the padlock names the root.

The root's name constraints permit the leaf's names alone, so a browser that honours them, as Firefox and Chrome
do, does not take the root's word for another site. After `generate --replace` the new root is imported the same
way, and the old one is deleted from Authorities once the service presents the new leaf (the yearly replacement in
[The generated set](#the-generated-set)). In Chrome: Settings, Privacy and security, Security, Manage certificates,
then the authorities installed by the user. A managing machine keeps the root under the name `check` prints,
`atr-web-eye-root_<node>_<time>.pem`. The Firefox steps are checked on EL10; the Chrome path is not.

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
