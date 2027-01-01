# API keys and sign-in

```bash
curl -s --cacert /etc/atr-web/eye/ws-certs.d/0-self-signed-ca.pem \
    -H @<(sed 's/^/X-Api-Key: /' ~/.config/atr-web/eye/api-key) https://atr-eye.localhost:28626/api/reports/layout
```

Every `/api` route answers 401 without an API key or a session; `/up` and the pages themselves need neither, since
they hold no report data. A script sends its key in `X-Api-Key` on each request. That command hands `curl`
the header as a file on a file descriptor (`-H @file`, Bash process substitution): a key written into the command
line is readable by every account on the host while `curl` runs.

A browser opens `https://atr-eye.localhost:28626` and asks for the key once: the service answers with the cookie
`__Host-atr-session` (`Secure; HttpOnly; SameSite=Strict`), and the page does not keep the key. The session ends after
30 days without a request and at the latest 90 days after the sign-in (`Session:IdleTimeoutDays`,
`Session:AbsoluteLifetimeDays`). "Sign out" in the page header removes the cookie from that browser. It does not
revoke the session: the service does not keep a list of sessions, so a copy of the cookie works until the session's
end, and another tab whose request is answered after the sign-out can set the cookie again. Removing the key's line,
or replacing the session key, ends its sessions at the restart.

The browser signs in under `atr-eye.localhost` alone (`Session:Host`); under another allowed name the sign-in is a 403,
and the page shows the address to open. A browser keeps a cookie for a host name and sends it to every port of that
name, so a cookie set under `127.0.0.1` would go to every other program that listens on the loopback address. Under
`atr-eye.localhost` it goes to this service, and to a listener that another local program opens when the operator visits
it as `https://atr-eye.localhost:<its port>`: do not open such an address while signed in. An API key in `X-Api-Key` is
accepted under every name in `AllowedHosts`.

`install.sh` creates both secrets on its first run, in `/etc/atr-web/eye` (`root:root`, mode 0755), and keeps them
on every later run:

| File | Holds | Replace or remove it to |
|---|---|---|
| `/etc/atr-web/eye/api-keys` | one `name prefix sha256` line per key, the name the operator's account; 0600 | revoke a key: delete its line |
| `/etc/atr-web/eye/session-key` | 32 random bytes that sign the session cookie; 0600 | sign every browser out: `sudo rm /etc/atr-web/eye/session-key`, then `install.sh` |
| `~/.config/atr-web/eye/api-key` | the operator's key, `atr.<prefix>.<secret>`, mode 0600 | — |

The key file holds hashes, so root does not keep a copy of a key, and `install.sh` does not print one. The service reads
both files when it starts, so each change takes effect with `sudo systemctl restart atr-web-eye.service`. A certificate
change does not touch either file, so it signs no browser out.

```bash
sudo bash packaging/install.sh --new-api-key      # a new key for the operator who runs it
sudo systemctl restart atr-web-eye.service
```

`--new-api-key` writes a new key to the invoking operator's `~/.config/atr-web/eye/api-key` and replaces that
operator's line in `api-keys`, so the previous key stops working at the restart; another operator's line stays.
A second operator gets a key the same way. `install.sh` runs one at a time on a host, and a run that was stopped
between the two files is finished by that operator's next run, which prints what it did.

Once ten key checks of the last minute have failed, no key is checked until the oldest of them is a minute old (429
`TooManyRequests` with `Retry-After`); a browser that is signed in keeps working meanwhile. The [log](logs.md) names a
key by its prefix, the second field of its line.

Each key has a budget of requests under `/api` (`Quota:RequestsPerMinute`, 120), which its browser sessions spend
too: it holds 120 requests and one comes back every half second. A key sustains 120 requests a minute, and one that
paused sends its 120 at once beside what comes back meanwhile, so up to 239 in that one minute. A request past the
budget is a 429 with the code `QuotaExceeded` and, in `Retry-After`, the seconds until the next one; a script waits
that long, and the page says that the service is limiting the key and reads again on its next refresh, a minute
later at most. A script that runs away slows the operator whose key it has, and no other, and the journal names
the key once a minute while it goes on. A request without a key or a session, a refused key and the
sign-out spend no budget. The budget counts requests: it does not keep connections or processor time free for
another client.

A request with an accepted key or session also takes one of the places of the requests answered at one time
(2 under the unit's memory limit; [configuration](configuration.md#memory-and-the-requests-answered-at-one-time)).
One that waited 10 seconds without a place is a 503 with the code `ServiceBusy` and a `Retry-After`.

The port's SELinux type still decides which confined programs reach the listener at all: `ai_tools_t`, an ATR
agent session, may connect to `http_port_t`, and with ATR's `localipc` group to unlabeled, unreserved and ephemeral
ports, and not to `nginx_upstream_port_t`, the type `install.sh` gives the port. The key file in the operator's
home is likewise outside what an agent session reads.
