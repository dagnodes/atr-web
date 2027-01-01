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
| `AllowedHosts` | `atr-eye.localhost` | the `Host` names a request may carry, separated by `;`, each a DNS name or an IP address of the certificate; a wildcard stops the start, and another name is a 400 |
| `Snapshots:Root` | `/var/lib/atr-web/snapshots` | the directory that holds `reports/`, where each report's `current` links to its latest capture |
| `Snapshots:StaleAfter` | `00:45:00` | a report whose capture started longer ago than this shows as stale; each report is judged by its own capture |
| `Session:Host` | `atr-eye.localhost` | the one DNS name, among `AllowedHosts`, under which a browser signs in and the session cookie is read |
| `Session:IdleTimeoutDays` | `30` | a session without a request for this many days has ended; 1 to 3650, at most the absolute lifetime |
| `Session:AbsoluteLifetimeDays` | `90` | a session ends this many days after its sign-in; 1 to 3650 |
| `Quota:RequestsPerMinute` | `120` | the requests under `/api` that come back to one API key's budget in a minute, and the most the budget holds, its sessions included; 10 to 10000 |
| `Concurrency:MaxRequests` | from the memory limit | the requests under an API key or a session that are answered at one time; a further one waits up to 10 seconds for a place and is then a 503 `ServiceBusy`; 1 to 100. Without it the service infers the count when it starts: 2 under the unit's `MemoryMax=512M` ([memory](#memory-and-the-requests-answered-at-one-time)) |
| `Download:MinKbitPerSecond` | `256` | the slowest a client may take an answer, in kbit/s (1000 bits a second); a connection that stays slower is closed; 16 to 100000 |
| `LogFile:Directory` | none; the unit sets `/var/log/atr-web/eye` | the directory of the [log files](logs.md#the-file), an absolute path that exists; empty for no file. No other account may write to it, since the service opens the files by their names. The unit's `ReadWritePaths=` names the one directory the service can write, so a drop-in that changes one changes both |
| `LogFile:RetainedFiles` | `31` | the log files kept; 1 to 3650 |
| `LogFile:MaxFileMiB` | `50` | the size at which a day's log continues in another file; 1 to 1024 |
| `Serilog:MinimumLevel:Default` | `Information` | the least level of an event in the [log](logs.md), the journal's and the file's. ASP.NET Core's events below `Warning`, which write the URL, are dropped whatever `Serilog:MinimumLevel:Override` sets |

The TLS protocol (1.3) and HTTP/1.1 are fixed in the code, and no setting loosens them. So are the server's limits,
sized to this API: 100 connections, a request line of 2048 bytes, 8192 bytes of request headers in 50 lines, a body
of 1024 bytes, 10 seconds for the TLS handshake and for a request's headers, and 90 seconds for an idle connection.
The one limit with a setting is the minimum download speed.

The service's writes of an answer have the answer's length at `Download:MinKbitPerSecond`, and 30 seconds at the
least; a connection that has not accepted them by then is closed. At the default of 256 kbit/s, 32,000 bytes a second,
an answer of up to 960,000 bytes has the 30 seconds and the largest, about 12 MiB, has six and a half minutes. The time
runs until the server's last write returns, not until the client has read the answer: the buffers of a connection
accept what they hold at once, so an answer of some hundred KiB can leave the service in a moment and reach a slow
client later. A report's answer and a sign-in's have that time for the whole answer; the client's files and the answer
of an error have the same speed for each write of theirs, with the 30 seconds. A lower speed lets a slower line finish
a long answer, and lets a client that reads slowly keep its place among the requests answered at one time for longer:
at 16 kbit/s the largest answer has an hour and three quarters.

No proxy stands in front of the service, so it reads no forwarding header, and
`ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` stops the start. The collector's paths are fixed:
`/usr/local/libexec/ai-tools/ai-tools-admin` and `/usr/local/bin/ai-tools`.

## Memory and the requests answered at one time

The unit runs the backend under `MemoryMax=512M`. A request reads its report's capture whole and keeps its
serialized answer until the client has taken it, so the memory the backend holds grows with the requests it answers
at one time. `Concurrency:MaxRequests` is that count, and without it the service infers the count from the memory limit
([the count and the memory limit](#the-count-and-the-memory-limit)):

- A request with an accepted API key or session takes a place before its handler runs and gives it back when the
  server's last write of its answer has returned, or when its connection is closed at the end of the answer's
  time. A connection's buffers can accept the last write before the client has read the answer.
- A request that finds every place taken waits, in the order of arrival. After 10 seconds without a place it is
  a 503 with the code `ServiceBusy` and `Retry-After: 5`, and it has spent one request of its key's budget.
  A script tells it by its code from the 503 of a snapshot that cannot be read, `SnapshotUnavailable`, and asks
  again after the `Retry-After`. A page of ATR Web Eye keeps what it shows under the line "The service is busy. This
  page will retry automatically.", and reads again on its first refresh after the `Retry-After`, which with
  a refresh a minute can be the second refresh after the answer.
- A request without an accepted credential does not wait and does not take a place: the sign-in, the sign-out,
  `/up`, the client's files and every 401.
- The journal has one line a minute while requests are refused, which names the count and its setting, and one line
  for each connection the service closes at the end of an answer's time.

A count of 2 answers the pages of a few readers in turn. A page reads one or two requests on a refresh, and
with the captures of an ordinary host an answer takes milliseconds, so a request that waits does so for as long.
The count is the service's and not a key's: a client that takes its answers slowly keeps its places for the time
those answers have, and the requests of the other clients wait meanwhile.

### The count and the memory limit

The service reads its memory limit once, when it starts, from the kernel's cgroup files: the smallest `memory.max` of
its own cgroup and of each cgroup that holds it, which is `MemoryMax=` of the unit or of a slice. Without
`Concurrency:MaxRequests` the count is one request for each whole 256 MiB of the limit, from 1 to 100:

| Memory limit | Inferred count |
|---|---|
| under 512 MiB | 1 |
| 512 MiB | 2 |
| 768 MiB | 3 |
| 1024 MiB | 4 |
| 25600 MiB, and more | 100 |
| none, or one the service could not read | 2, whatever memory the host has |

The journal has the outcome in one line at each start:

```bash
sudo journalctl -b -u atr-web-eye.service -o cat --grep 'Memory limit:' | tail -n 1
```

The line is JSON, and these are its fields:

| Field | Under the shipped unit | Meaning |
|---|---|---|
| `MemoryLimit` | `512 MiB` | the limit the service found, `none`, or `not known` with the reason |
| `MaxRequests` | `2` | the requests answered at one time |
| `Origin` | `inferred` | where the count comes from: `inferred` from the limit, `configured`, or `default` without a known limit |
| `MinKbitPerSecond` | `256` | the minimum download speed |
| `MaxFileKiB` | `1024` | the most the service reads of one file of a capture; the estimate was made with files of this size |

- With a configured count whose estimate is past the limit, or a limit under 256 MiB, the service runs and writes
  a second line, a Warning, that names the limit and what the count takes.
- A limit changed while the service runs changes the count at its next restart.
- A slice's limit is shared by every unit in the slice, and the estimate counts the service alone: where a slice has
  the smallest limit, set the count.

The 256 MiB are an estimate, which rests on these measures, on a host of 20 processors with .NET 10.0.16, each in
a cgroup without swap: every stream of every report at the collector's bound of 1 MiB, which makes the largest answer
about 12 MiB; the records reports with 64 item components a row; and 100 requests sent at once, in turn for the detail
of two text reports and of a records report, a page of its records and the overview, 30 times over to one process.

| Memory limit | Requests at one time | Answers | Peak the kernel counted | Left under the limit | A batch of 100 |
|---|---|---|---|---|---|
| 512 MiB | 2, inferred | each of 3,000 whole | 368 MiB | 144 MiB | about 6.5 s |
| 768 MiB | 3, inferred | each of 3,000 whole | 548 MiB | 220 MiB | about 5.7 s |
| 1024 MiB | 4, inferred | each of 3,000 whole | 756 MiB | 268 MiB | about 5.4 s |
| 512 MiB | 3 | each of 3,000 whole | 466 MiB | 46 MiB | about 7.4 s |
| 512 MiB | 4 | each of 3,000 whole | 506 MiB | 6 MiB | about 7.0 s |
| 768 MiB | 4 | each of 3,000 whole | 698 MiB | 70 MiB | about 5.4 s |

The inferred counts left about a quarter of the limit free. The kernel ended no process in any of the runs, and in most
of them the peak still rose after the twentieth batch. A larger limit does not leave the same count its earlier peak:
the runtime lets its heap grow to three quarters of the limit, so 4 requests at one time peaked at 506 MiB under 512, at
698 MiB under 768 and at 756 MiB under 1024. Outside a cgroup, with a place for each connection and the heap held to the
384 MiB it has under 512, the same kinds of request ended as 500s for lack of memory and the process ended. With streams
of 42 KiB, the largest capture of that host, 100 requests at once peak at 142 MiB resident at a count of 4.

The measures are of that host and those captures; a count under a limit over 1024 MiB is the estimate's alone, and 256
MiB has [measures of its own](#one-reader-on-a-host-with-little-memory). They do not give the memory of one place
either: the service's memory also holds its connections, the runtime's own allocations and pools, and the requests that
wait. A capture's shape counts as its size does: a records report whose rows carry hundreds of item components had the
reader hold about three times what rows without components do, at the same 1 MiB.

A host with more readers raises the memory limit, and the count follows at the restart. Check the pair under the host's
own load before relying on it, by the peak and the restarts `systemctl show atr-web-eye -p MemoryPeak -p NRestarts`
reports:

```ini
# sudo systemctl edit atr-web-eye.service
[Service]
MemoryMax=1G
```

A line such as `Environment=Concurrency__MaxRequests=3` in the same drop-in sets the count instead, for captures that
take less or more than the estimate. A count raised without the memory gives up the room the estimate leaves: at
4 under 512 MiB the measure passed with 6 MiB to spare. Past the limit requests end as 500s, or the kernel ends the
process at `MemoryMax` and the socket starts it again on the next connection.

### One reader on a host with little memory

A small device, such as a Raspberry Pi, can serve one reader at a time under 256 MiB:

```ini
# sudo systemctl edit atr-web-eye.service
[Service]
MemoryMax=256M
```

The service then infers a count of 1. A second reader is served too, in turn: a request waits while another is
answered, which takes milliseconds with ordinary reports. One that has waited 10 seconds is the 503 `ServiceBusy`, and
a page keeps what it shows and tries again.

The measures under 256 MiB are of the same host and kind as [the ones for the other
limits](#the-count-and-the-memory-limit). A browser opens at most six connections to one host, so six requests in flight
are one reader at the most:

| Every stream of every report | Requests in flight | Answers | Peak the kernel counted | Left under the limit |
|---|---|---|---|---|
| 42 KiB, the largest capture of that host | 6 | each of 3,000 whole | 77 MiB | 179 MiB |
| 1 MiB, the collector's bound | 6 | each of 3,000 whole | 214 MiB | 42 MiB |
| 1 MiB, the collector's bound | 100 | each of 3,000 whole | 253 MiB | 3 MiB |

- The installed service of that host, under `MemoryMax=256M` and over the host's own reports, peaked at 55 MiB. One
  client read the overview, every report and, for the three reports with records, their first page, twelve times over,
  one request after another.
- The size of the reports decides how low a limit can be, and ATR's findings decide the size. 256 MiB leave room for
  reports that grow to the collector's bound. Under a lower limit the service starts and writes a Warning: ordinary
  reports take a third of the 256 MiB, and one report at the bound can end in a 500 or in the kernel ending the process.
- Where the service states `none` as its `MemoryLimit` at start, the kernel does not hold it to `MemoryMax=`, as on
  a kernel without the memory controller, and the count is 2. `Environment=Concurrency__MaxRequests=1` in the drop-in
  sets it to one reader.
- The measures are of an x86-64 host with 20 processors, and none was made on an ARM device.
  `systemctl show atr-web-eye.service -p MemoryPeak -p NRestarts` gives the peak and the restarts of a host of its own.

## The collector's timeouts

`atr-web-collector.service` runs the reports one at a time, each in a process group of its own and under a timeout
of its own. A report still running at its timeout is ended: its command gets SIGTERM, what the command leaves in its
process group gets SIGTERM once the command is gone, and what is left of the group the kill-after time later gets
SIGKILL. It is published as `Failed` with the `snapshotErrorCode` `TimedOut`, and the next report runs. What a command
leaves running in its group when it exits by itself is ended the same way. The command writes into pipes that the
collector reads into the capture, and a capture is published only once the command's group is gone and both of its
streams have ended, so no process writes to a published capture, whatever its group or session. A report keeps its
previous capture where one of its streams has not ended a second after the group is gone (a process outside the
group that holds it is one cause), where a stream passes 1 MiB, or where the time since boot cannot be read, and the
journal says which. The deadlines are measured on that time, which a change of the wall clock does not move.

The service does not read a stream past 1 MiB either. A capture that holds a longer one is shown as `Malformed`
with the `snapshotErrorCode` `StreamTooLarge`, and the service's log names the report and the stream.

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
