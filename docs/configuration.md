# Configuration

The backend reads `appsettings.json` from `/usr/local/lib/atr-web/eye` and environment variables, which take
precedence; a key's `:` is `__` in a variable name. Set variables in a drop-in (`systemctl edit atr-web-eye.service`)
as `Environment=` lines. The addresses the installed service answers on are the socket unit's `ListenStream` lines
([socket drop-ins](https-and-certificates.md#addresses-socket-drop-ins)); `Listen:Url` applies when systemd does not pass a socket, as under
`dotnet run`:

| Key | Default | Meaning |
|---|---|---|
| `Listen:Url` | `https://127.0.0.1:28626` | `https://` with `localhost` or an IP literal and a port; the service does not start on another form |
| `Listen:AllowNonLoopback` | `false` | accept an address outside loopback for `Listen:Url` |
| `AllowedHosts` | `atr.localhost` | the `Host` names a request may carry, separated by `;`, each a DNS name or an IP address of the certificate; a wildcard stops the start, and another name is a 400 |
| `Snapshots:Root` | `/var/lib/atr-web/snapshots` | the directory that holds `reports/`, where each report's `current` links to its latest capture |
| `Snapshots:StaleAfter` | `00:45:00` | a report whose capture started longer ago than this shows as stale; each report is judged by its own capture |
| `Session:Host` | `atr.localhost` | the one DNS name, among `AllowedHosts`, under which a browser signs in and the session cookie is read |
| `Session:IdleTimeoutDays` | `30` | a session without a request for this many days has ended; 1 to 3650, at most the absolute lifetime |
| `Session:AbsoluteLifetimeDays` | `90` | a session ends this many days after its sign-in; 1 to 3650 |
| `Quota:RequestsPerMinute` | `120` | the requests under `/api` that come back to one API key's budget in a minute, and the most the budget holds, its sessions included; 10 to 10000 |
| `Concurrency:MaxRequests` | `4` | the requests under an API key or a session that are answered at one time; a further one waits up to 10 seconds for a place and is then a 503 `ServiceBusy`; 1 to 100. The default is sized for the unit's `MemoryMax=512M` ([memory](#memory-and-the-requests-answered-at-one-time)) |
| `Serilog:MinimumLevel:Default` | `Information` | log level; the log goes to the journal as compact JSON. A line names the route a request matched, not its path; ASP.NET Core's events below `Warning`, which write the URL, are dropped whatever `Serilog:MinimumLevel:Override` sets; and a request under another name or past its key's budget writes one line a minute at every level, `Debug` included |

The TLS protocol (1.3) and HTTP/1.1 are fixed in the code, and no setting loosens them. So are the server's limits,
sized to this API: 100 connections, a request line of 2048 bytes, 8192 bytes of request headers in 50 lines, a body
of 1024 bytes, 10 seconds for the TLS handshake and for a request's headers, and 90 seconds for an idle connection.
A client takes an answer at 32 KiB a second or faster, about 260 kbit/s: an answer has its length at that rate to
be sent, and 30 seconds at the least, after which the service closes the connection.
No proxy stands in front of the service, so it reads no forwarding header, and
`ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` stops the start. The collector's paths are fixed:
`/usr/local/libexec/ai-tools/ai-tools-admin` and `/usr/local/bin/ai-tools`.

## Memory and the requests answered at one time

The unit runs the backend under `MemoryMax=512M`. A request reads its report's capture whole and keeps its
serialized answer until the client has taken it, so the memory the backend holds grows with the requests it answers
at one time. `Concurrency:MaxRequests` is that count:

- A request with an accepted API key or session takes a place before its handler runs and gives it back when its
  answer is sent, or when its connection is closed for a client that did not take the answer in its time.
- A request that finds every place taken waits, in the order of arrival. After 10 seconds without a place it is
  a 503 with the code `ServiceBusy` and `Retry-After: 5`, and it has spent one request of its key's budget. A page
  shows the answer's message and reads again on its next refresh; a script waits and asks again.
- A request without an accepted credential does not wait and does not take a place: the sign-in, the sign-out,
  `/up`, the client's files and every 401.
- The journal has one line a minute while requests are refused, which names the count and its setting, and one line
  for each connection the service closes at the end of an answer's time.

The default of 4 serves the pages of a few readers, which read one or two requests each on a refresh: with the
captures of an ordinary host an answer takes milliseconds, and a request that waits does so for as long. The count
is the service's and not a key's: a client that takes its answers slowly keeps its places for the time those
answers have, and the requests of the other clients wait meanwhile.

The measure behind the default, on a host of 20 processors with .NET 10.0.16, in a cgroup with `MemoryMax=512M`
and no swap: every stream of every report at the collector's bound of 1 MiB, which makes the largest answer about
12 MiB, and 100 requests sent at once, three times over to one process.

| `Concurrency:MaxRequests` | Answers | Peak the kernel counted | Peak resident memory |
|---|---|---|---|
| 4 | every request answered | 371 MiB | 419 MiB |
| 8 | every request answered | 472 MiB | 500 MiB |
| 100, a place for each connection; without the cgroup, the runtime's heap held to the 384 MiB it has under one | 500s for lack of memory in four of the measure's six cases, and the process ended in a fifth | not measured | 503 MiB |

The kernel ended no process at 4 or at 8, and at 8 the peak is within 40 MiB of the limit. An idle backend holds
about 85 MiB, so a place comes to about 85 MiB of the peak at the default. In a run of the same measure outside
the cgroup, 12 of the 1,800 requests at a count of 4 waited longer than 10 seconds and were a 503 `ServiceBusy`.
With streams of 42 KiB, the largest capture of that host, the same requests peak at 142 MiB resident.

A host with more readers raises the count and the memory together, in one drop-in, with 100 MiB of `MemoryMax` for
each place added:

```ini
# sudo systemctl edit atr-web-eye.service
[Service]
MemoryMax=1G
Environment=Concurrency__MaxRequests=8
```

A count raised without the memory gives up the bound: requests then end as 500s, or the kernel ends the process
at `MemoryMax` and the socket starts it again on the next connection.

## The collector's timeouts

`atr-web-collector.service` runs the reports one at a time, each in a process group of its own and under a timeout
of its own. A report still running at its timeout is ended: its command gets SIGTERM, what the command leaves in its
process group gets SIGTERM once the command is gone, and what is left of the group the kill-after time later gets
SIGKILL. It is published as `failed` with the `snapshotErrorCode` `timed-out`, and the next report runs. What a command
leaves running in its group when it exits by itself is ended the same way. The command writes into pipes that the
collector reads into the capture, and a capture is published only once the command's group is gone and both of its
streams have ended, so no process writes to a published capture, whatever its group or session. A report keeps its
previous capture where one of its streams has not ended a second after the group is gone (a process outside the
group that holds it is one cause), where a stream passes 1 MiB, or where the time since boot cannot be read, and the
journal says which. The deadlines are measured on that time, which a change of the wall clock does not move.

The service does not read a stream past 1 MiB either. A capture that holds a longer one is shown as `malformed`
with the `snapshotErrorCode` `stream-too-large`, and the service's log names the report and the stream.

A drop-in of the unit sets a timeout as an `Environment=` line, in whole seconds from 1 to 99999. A value outside
that form stops the run before its first report, and the journal names the variable.

| Variable | Default | Bounds |
|---|---|---|
| `ATR_WEB_TIMEOUT_LAYOUT` | `90` | `ai-tools-admin system layout --check` |
| `ATR_WEB_TIMEOUT_POST_UPGRADE` | `120` | `ai-tools-admin system post-upgrade --check`, which may wait for the RPM database lock |
| `ATR_WEB_TIMEOUT_ASSETS` | `60` | `ai-tools-admin assets list` |
| `ATR_WEB_TIMEOUT_STATUS` | `60` | `ai-tools-admin status` |
| `ATR_WEB_TIMEOUT_AUDIT` | `120` | `ai-tools audit` |
| `ATR_WEB_TIMEOUT_VERSION` | `10` | `ai-tools-admin --version`, read once per run |
| `ATR_WEB_TIMEOUT_KILL_AFTER` | `10` | the time from SIGTERM to SIGKILL, once per command; a group still there a second after its SIGKILL fails the capture, and the report keeps its previous one |

The timeouts fit the unit, and the unit fits the timer: the five reports' timeouts, the version's, for each of the
six commands the kill-after time, a second for its group to be gone after its SIGKILL and a second for its streams to
end, and a minute for the writes stay under `TimeoutStartSec` (10 minutes), which stays under the timer's interval
(15 minutes). The defaults come to 592 of the 600 seconds. A host whose reports take longer raises a timeout together
with `TimeoutStartSec`, and the interval as well where the sum passes it:

```ini
# sudo systemctl edit atr-web-collector.service
[Service]
Environment=ATR_WEB_TIMEOUT_AUDIT=300
TimeoutStartSec=14min
```

The collector does not see the unit's `TimeoutStartSec`, so it does not check the sum. After a drop-in, the values the
unit and the timer run with are

```bash
systemctl show -p TimeoutStartUSec -p Environment atr-web-collector.service
systemctl show -p TimersMonotonic atr-web-collector.timer
```

A report's duration on a host is the least its timeout can be there, not a default: on an EL10 test host layout took
8 to 10 seconds, audit 21 to 22, and each other report 4 seconds or less. `TimeoutStartSec` ends a run that outlasts
it: the report it was writing keeps its previous capture, the reports after it keep theirs, and the next run removes
what it left. A run ended between the two renames that publish a report's first capture leaves that capture without
a `current`, which the next run refuses; [A report the collector refuses](install.md#a-report-the-collector-refuses)
has the move that clears it.

The collector runs as root inside its unit alone. Started by hand,
`sudo /usr/local/libexec/atr-web/atr-web-collector.sh` stops before it writes and names
`sudo systemctl start atr-web-collector.service`, which starts a collection at once. One collection writes at a time:
the collector holds `/run/atr-web/collector.lock`, in a directory of root's alone outside the snapshot tree, while it
runs, and `install.sh` and the move of [A report the collector refuses](install.md#a-report-the-collector-refuses)
take it too. A unit that reads the snapshots cannot open the file, so it cannot hold a collection back.
