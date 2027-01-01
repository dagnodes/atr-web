# The log

The service writes each event to the systemd journal and to a file, and the two hold the same events:

```bash
sudo journalctl -u atr-web-eye.service -o cat -n 20
sudo ls -l /var/log/atr-web/eye
```

An event is one line of JSON in both places:

```json
{"@t":"2026-12-29T22:07:13.2703445Z","@mt":"{Method} {Route} returned {StatusCode} {ErrorCode} in {ElapsedMs} ms to {ClientAddress}, trace {TraceId}","@l":"Warning","Method":"GET","Route":"/api/overview","StatusCode":401,"ErrorCode":"Unauthorized","ElapsedMs":9.1,"ClientAddress":"127.0.0.1", …}
```

The journal's form has the finished sentence in `@m` in place of the template in `@mt`. The journal also stores the
event's priority, so `sudo journalctl -u atr-web-eye.service -p warning` lists warnings and errors alone.

## Events

A request has one event, written when it ends:

| Request | Level |
|---|---|
| a status of 500 or more | `Error`, with the exception where there is one |
| another refusal under `/api` | `Warning` |
| a success under `/api` | `Information` |
| `/up` and the client's files | `Debug`, which the default level leaves out |

| Field | Holds |
|---|---|
| `@t` | the time, in UTC |
| `@l` | the level; absent for `Information` |
| `@x` | the exception: its type, the types of the exceptions inside it, and the methods they passed through |
| `MachineName` | the host's short name |
| `Application` | the application's name, `ATR.Web.Eye` |
| `ApplicationVersion` | the version of the build and its commit, such as `1.0.0+63c80e7e…` |
| `DotNetVersion` | the version of .NET the service runs on, such as `10.0.16` |
| `@tr` | the id shared by every event of one request |
| `Route` | the route the request matched, such as `/api/reports/{report}`, and not its path |
| `ErrorCode`, `TraceId` | the `errorCode` and the `meta.traceId` the client received |
| `ElapsedMs` | the milliseconds until the answer was written |
| `ClientAddress` | the address the client connected from |

`MachineName`, `Application`, `ApplicationVersion` and `DotNetVersion` are read when the service starts, and are in the
file alone: the journal has its own `_HOSTNAME` and `_SYSTEMD_UNIT`. The commit is the one the build was made from, also
where the build's tree had changes of its own.

`ClientAddress` is `127.0.0.1` for every client of the default address, one that comes through an SSH forward included.
Under [another address](https-and-certificates.md#addresses-socket-drop-ins) it is the client's own, in the form a
firewall logs it.

Some requests have no event, at any level, so that a client cannot fill the log:

- A request under a host name the service does not answer to, one past its key's budget, and one refused as
  `ServiceBusy`. While they go on, a line of their own reports them once a minute.
- A request without an accepted credential, after the first 60 of a minute. One warning says so, and the next warning
  has the number left out.
  - An answer of 500 or more has a limit of its own, also 60 a minute, so other requests cannot hide it.
  - A sign-out counts as a request without a credential, since the service does not check its cookie.
  - A refused API key keeps its event: the service refuses at most ten keys a minute and then checks none.

The log does not hold an API key, a cookie, a request's path or query, or the content of a report. A key appears as its
name and prefix.

- An exception's message is left out, since it can quote a value of a request or a report. Two kinds are kept:
  - an error of a file, such as `Access to the path '…' is denied`: its path is one the service builds from its
    settings, a report's name and a capture's id
  - every message of a start that failed, which names the setting or the file
- A refused `Host` or `Origin` is written where it has the form of a host name, so that the log names the site a request
  came for. A client chooses that name.
- An event has at most 32 KiB. A longer one is replaced by an event that states its length and its template.

## The file

The files are `/var/log/atr-web/eye/atr-web-eye-<yyyymmdd>.log`, a new one each day of the host's time. Each line is one
event in [CLEF](https://clef-json.org), which Seq reads.

| Bound | Default | Setting |
|---|---|---|
| size at which the day continues in `…_001.log` | 50 MiB | `LogFile:MaxFileMiB` |
| files kept, the oldest removed first | 31 | `LogFile:RetainedFiles` |

A file passes that size by one event at the most, so the files take about 1.6 GB with the defaults. A request's event is
about 600 bytes, so one API key that spends its whole budget all day fills two files a day, and 31 files then hold about
two weeks.

- The service removes its old files itself. A `logrotate` rule does not belong on this directory: a file that is moved
  or deleted while the service writes it receives the events until the next day or the next restart.
- When the service cannot open or write a file, it keeps running, and the journal has an error that starts with
  `The log could not write an event`. Restart the service after the cause is gone.
- A directory that is missing stops the start. `sudo systemd-tmpfiles --create /etc/tmpfiles.d/atr-web.conf` makes it.
- A drop-in with `Environment=LogFile__Directory=` leaves the log to the journal alone.

## A program that ships the log

The directory is `atr-web-eye:atr-web-logs` 2750 and a file 0640, without another account in their ACLs, so root, the
service and the group `atr-web-logs` read the log. The group has no member after an install. Add the account of the
program that follows the files, and restart that program:

```bash
sudo usermod -aG atr-web-logs ACCOUNT
```

- Use the program's own account and not root. The service owns the directory, so a program that runs as root would
  follow a link that a compromised service puts there.
- Let the program read regular files only, where it has a setting for symbolic links. The service writes none.
- Give access through the group, and not with an ACL. `tmpfiles.d` states the directory's whole ACL again at each boot,
  so that an ACL on `/var/log` for another log reader does not open these files.
- Follow `/var/log/atr-web/eye/atr-web-eye-*.log`, parse each line as JSON, and take the time from `@t`.
- To Seq, send the lines unchanged to `/ingest/clef`. `MachineName` tells the hosts apart, and `Application` the
  services of one host.
- The host's name, the versions of the application and of .NET, client addresses, key names and key prefixes leave
  the host with the log.
