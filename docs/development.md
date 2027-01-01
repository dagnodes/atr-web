# Developing inside the ATR sandbox

An agent session runs as the `ai-tools` service account in the `ai_tools_t` SELinux domain. Inside a project, that
domain runs a program or loads a native library from a file labelled `ai_tools_project_build_t`, while ATR's
`buildexec` group is loaded, and from no other project file. These commands build this repository in that domain:

```bash
npm ci --prefix src/ATR.Web.Client --no-audit --no-fund
sudo chcon -R -t ai_tools_project_build_t src/ATR.Web.Client/node_modules
bash verify.sh build
```

The operator runs the `chcon` line; the agent session runs the other lines.

## Gates run through `bash`

`./verify.sh` fails with `Permission denied`, because `verify.sh` carries the project label `ai_tools_project_t` and
the domain does not execute it. `bash verify.sh <gate>` runs every gate except `packaging`.

The `packaging` gate runs from an operator account, not from an agent session. `bash verify.sh packaging` exits 126
at `tests/packaging/units.sh: Permission denied`, and running its scripts through `bash` moves the refusal to their
inputs:

- `tests/packaging/units.sh` copies `/usr/lib/systemd/system`, which `ai_tools_t` does not read, and
  `systemd-analyze verify` checks that each `ExecStart` stub in its scratch root is executable. The gate puts the
  scratch roots under `.scratch/` in the checkout, since `/tmp` is mounted `noexec` on the EL10 host; files there
  carry `ai_tools_project_t`, which `ai_tools_t` does not execute.
- `tests/packaging/collector.sh` runs `packaging/atr-web-collector.sh` and its stub ATR commands through `bash`, so
  its scratch directory need not execute: the version command's stub runs through `bash` too, by a `setsid` function
  the collector inherits. It reads the caller's groups with `id`.

Run as the operator, the gate needs no root: without it `units.sh` checks the tmpfiles modes and prints `skip` for
their owner.

ShellCheck and `systemd-analyze security --offline=yes packaging/<unit>` run in an agent session.

## Development port and name

`dotnet run --project src/ATR.Web.Eye` listens on `https://127.0.0.1:38610` and answers to the name
`atr-eye-dev.localhost`, which `src/ATR.Web.Eye/Properties/launchSettings.json` sets with `Listen__Url`, `AllowedHosts`
and `Session__Host`. Development has a name of its own because a cookie and an HSTS policy belong to a host name on
every port: a development session under `atr-eye.localhost` would receive the installed service's cookie. `ng serve`
serves `https://atr-eye-dev.localhost:4200` and forwards `/api` and `/up` to the backend with the page's `Host`
(`src/ATR.Web.Client/projects/eye/proxy.conf.json`, `secure: false` for a loopback target under disposable keys), so
the page's `Origin` is the scheme and `Host` the backend compares it with, and the `Secure` cookie is kept.

`ai_tools_t` binds ephemeral ports alone, from 32768: a bind to an unlabeled port under 32768, such as 4200 or 28611,
fails with `Permission denied`. In an agent session `ng serve --port 0` takes an ephemeral port. The installed
service's port, 28626, carries `nginx_upstream_port_t`, which `ai_tools_t` does not connect to, so an agent session
does not reach the installed service either.

## Credentials for `dotnet run`

The backend does not start without the directory `CREDENTIALS_DIRECTORY` names, which under systemd holds the
unit's `LoadCredential=` files. For a development run, create the same files in `.scratch/`, which Git ignores:

```bash
dir="$PWD/.scratch/credentials"
(
    umask 077
    mkdir -p "$dir"
    key="atr.$(od -An -N4 -tx1 /dev/urandom | tr -d ' \n').$(head -c 48 /dev/urandom | base64 -w0 | tr '+/' '-_')"
    printf '%s\n' "$key" > "$dir/api-key"
    printf 'dev %s %s\n' "${key:4:8}" "$(printf '%s' "$key" | sha256sum | cut -d' ' -f1)" > "$dir/api-keys"
    head -c 32 /dev/urandom > "$dir/session-key"
)
bash packaging/atr-web-certificate.sh generate --credentials "$dir" \
    --tls-org Dev --tls-unit DEV --tls-host atr-eye-dev.localhost
CREDENTIALS_DIRECTORY="$dir" dotnet run --project src/ATR.Web.Eye
```

```bash
curl -s --cacert .scratch/credentials/tls_0-self-signed-ca.pem \
    -H @<(sed 's/^/X-Api-Key: /' .scratch/credentials/api-key) https://atr-eye-dev.localhost:38610/api/overview
```

- `api-keys` and `session-key` are the files the backend reads; `api-key` is the plain key for `curl` and the
  sign-in page, which the backend does not open. `packaging/install.sh` writes the same forms on a host.
- The certificate script writes `tls_0-self-signed.cert`, `tls_0-self-signed.key` and `tls_0-self-signed-ca.pem`,
  the names systemd gives the files of `LoadCredential=tls:`, owned by the caller and under a lock on the directory;
  it touches no installed path. The backend and `ng serve` (`ssl`, `sslCert` and `sslKey` in
  `src/ATR.Web.Client/angular.json`) present the same pair, so one root is trusted for both ports: import
  `tls_0-self-signed-ca.pem` as an authority in the browser used for development. The keys are disposable and are
  not committed.
- Without any `tls_` file, `dotnet run` in Development presents a certificate drawn at start, which no client can
  verify and which changes at every start; the log says so. A key or a root without its certificate, or a pair that
  fails a check, stops the start in Development too.
- The path is absolute: the backend refuses a relative `CREDENTIALS_DIRECTORY`.
- In this sandbox an agent session reads back the files named `*.key` and `*.pem` it writes, although the
  sandbox's rules class those names as the operator's, until the project is claimed again: on 2026-12-13 such
  a file in `.scratch/` became unreadable to the session minutes after it was written, and a shell suite that ran
  that long stopped with `Permission denied`. The backend's tests draw their pairs in memory. The shell suites exit
  77 when the session cannot read such a file at their start.
- A shell suite run by hand takes its scratch directory from `TMPDIR`, removes what it wrote there, and leaves the
  directory itself, so one parent holds them, `.scratch/tmp/`, and each run's directory goes afterwards:

  ```bash
  mkdir -p .scratch/tmp && t="$(mktemp -d "$PWD/.scratch/tmp/suite.XXXXXX")"
  TMPDIR="$t" bash tests/packaging/certificate.sh; rm -rf -- "$t"
  ```

  `verify.sh packaging` makes and removes its own, `.scratch/packaging.XXXXXX`. The directory is in the checkout
  because `/tmp` is mounted `noexec` on the host and the installer suite runs stub programs from it in its
  user-namespace cases. An agent session skips those cases, so there `/tmp` serves (`mktemp -d /tmp/atr-suite.XXXXXX`)
  and keeps the suite clear of the project's claim.
- The tests do not use this directory: `TestCredentials` draws a key and a session key into a temporary directory
  for each run, and a TLS pair in memory.
- `curl` reads the header from a file descriptor (`-H @file`), so the key is not in a command line that other
  accounts can read.
- A sign-in posts `Origin`, which the backend compares with the request's scheme and `Host`. With `curl`:
  `-H 'Origin: https://atr-eye-dev.localhost:38610'` and that address as the URL. Under `ng serve` the proxy forwards
  the browser's `Host`, so the page opened as `https://atr-eye-dev.localhost:4200` has a matching origin.
- Checked in an agent session on 2026-12-13: the gate's `openssl s_client` line against the backend verifies the
  chain and the name and reads `Negotiated TLS1.3 group: X25519MLKEM768`; through `ng serve` on an ephemeral port,
  `curl` signs in, reads the overview with the cookie and signs out, and a sign-out whose `Origin` carries the
  backend's port is a 403. Not tried: a browser, which an agent session does not have.

## A claim locks `appsettings.Development.json`

ATR's shipped secret patterns match a file name with an environment segment (`*.Development.*`, compared without
case), so a claim of the checkout makes `src/ATR.Web.Eye/appsettings.Development.json` readable by its owner alone. The
backend reads the file from its content root when it starts in Development, and in an agent session that start
stops:

```
System.UnauthorizedAccessException: Access to the path '…/src/ATR.Web.Eye/appsettings.Development.json' is denied.
```

- `dotnet run` ends with that exception, and `SmokeTests.UpReturnsPlainTextUp` fails with `The entry point exited
  without ever building an IHost`; the other tests pass.
- `git status` lists the file as modified, and `git diff` without a path stops at it with `cannot hash`.

The file holds a log level and no secret. The operator exempts it in `~/.config/ai-tools/secret-patterns`, together
with the manifest of the same pattern that a build writes under `obj/`:

```text
!/home/operator/src/atr-web/*/appsettings.Development.json
!/home/operator/src/atr-web/*/staticwebassets.development.json
```

The `*` of a `!` line spans directories, so the first line also covers the copies a build writes into `bin/`. A
file that a claim locked before its line was added stays locked: `man 5 ai-tools-secret-patterns` and ATR's
`docs/projects/lockdown.md`, "A matched file the agent must read", have the commands that return it to the group
once, and what an operator's own list does to the shipped patterns.

## Native code in `node_modules`

`npm ci` fails in esbuild's `postinstall` with `spawnSync …/node_modules/esbuild/bin/esbuild EACCES` while ATR's
`buildexec` group is disabled, and rolls the install back. The group allows `ai_tools_t` to execute and memory-map
files labelled `ai_tools_project_build_t`.

With the group loaded, `npm ci` succeeds, but `npm run --prefix src/ATR.Web.Client build` fails with
`Cannot find module '../lightningcss.linux-x64-gnu.node'`, raised from `@tailwindcss/node`. The file is present;
lightningcss reports a failed native load as a missing module. Loading the addon directly shows the real error:

```bash
node -e "require('./src/ATR.Web.Client/node_modules/lightningcss-linux-x64-gnu/lightningcss.linux-x64-gnu.node')"
```

```
Error: …/lightningcss.linux-x64-gnu.node: failed to map segment from shared object
```

ATR's .NET layout module (`ai_tools_dotnet.te`) labels a new directory named `bin`, `obj` or `artifacts` inside
a project `ai_tools_project_build_t`, and every other new directory inherits `ai_tools_project_t`. esbuild's program
lies under `node_modules/@esbuild/linux-x64/bin/`, so it receives the build label and runs. The native addons
(`*.node`) of the other packages do not lie under a `bin` directory, so `ai_tools_t` cannot map them for execution:
among them `lightningcss-linux-x64-gnu`, `@tailwindcss/oxide-linux-x64-gnu`, the `@rolldown/binding-linux-x64-gnu`
of each rolldown version in the tree, `@lmdb/lmdb-linux-x64` and `@msgpackr-extract/msgpackr-extract-linux-x64`.

**Workaround:** the operator relabels the installed tree:

```bash
sudo chcon -R -t ai_tools_project_build_t src/ATR.Web.Client/node_modules
```

`chcon` labels the files under that one path and does not add a file-context rule, so no other path on the host
changes. With `-R` it does not follow the symlinks in `node_modules/.bin`. The label holds for:

- a package `npm install` adds later, since a new file inherits the label of `node_modules`;
- until `npm ci` or `ng update`, which delete and recreate `node_modules` with `ai_tools_project_t`;
- until `restorecon` or ATR's relabel of the project, which apply the policy's rules.

Repeat the `chcon` after `npm ci`, `ng update`, `restorecon` or a relabel.
With the label in place, `ng build` and `ng test` pass and `ng serve` starts; without it, `ng serve` stops with
`Cannot find native binding`, rolldown's report of a binding that did not load.

**Open:** a Node layout in ATR's policy replaces the workaround: a name-based type transition for a directory named
`node_modules` to `ai_tools_project_build_t`, as `ai_tools_dotnet.te` declares for `bin`, and a manifest entry so
`relabel.lib.sh` labels an existing `node_modules` in a claimed project.

## The operator and the agent build one tree

Both accounts write the same `bin/` and `obj/`, and a build by one fails on the files the other left:

```
error MSB3374: The last access/last write time on file "obj/Debug/net10.0/ATR.Web.Eye.MvcApplicationPartsAssemblyInfo.cache" cannot be set. Access to the path '…' is denied.
```

The file is group-writable, and POSIX still lets only a file's owner set an arbitrary timestamp, which MSBuild's
`Touch` does.

`Directory.Build.targets` clears this before every project's build: the target `DropOutputsOfAnotherAccount` deletes
the files of another account from the project's `obj/<configuration>/<framework>` and `bin/<configuration>/<framework>`,
and MSBuild writes them again, owned by the account that builds. It prints one line per project when it deletes:

```
ATR.Web.Eye: deleting 59 files another account left in bin/ and obj/, so the operator owns what this build writes.
```

- A build after the same account's build deletes nothing and stays incremental.
- An IDE open on the solution writes a few files into `obj/` from its design-time builds (`*.assets.cache`, the
  generated `.editorconfig`); the other account's next build replaces those alone. A design-time build does not run
  the target.
- The directories stay, since a directory named `bin` or `obj` carries the build label an agent session needs.
- Restore's files are kept apart. `project.assets.json` and `*.nuget.g.props` name the NuGet cache of the account
  that restored, and each account has its own. `Directory.Build.props` gives an account whose home directory does
  not hold the checkout the directory `obj/restore-<account>/` (`MSBuildProjectExtensionsPath`), so an agent session
  writes `obj/restore-ai-tools/` and leaves `obj/project.assets.json` to the operator. Before this, an agent's build
  left its own cache path in `obj/`, and Rider showed every package as missing until its next rebuild.
- The two accounts do not run a full build at the same time: each would delete what the other wrote.

By hand, for another symptom of a shared tree (`CS0006`, `NETSDK1064`, `MSB3021`; `libs-ndf`'s
`.claude/rules/shared-tree.rule.md` lists them):

```bash
find src/*/bin src/*/obj tests/*/bin tests/*/obj libs/*/*/*/bin libs/*/*/*/obj -type f -delete
dotnet restore ATR.Web.slnx
```

`ng build` writes `src/ATR.Web.Eye/wwwroot`, which `dotnet publish` copies, so a client build by either account
serves the other's publish.

## `ng build` ends in a segmentation fault in a terminal

On the EL10 host, `npm run build` printed `Segmentation fault (core dumped)` for the operator and passed in an agent
session. The difference is the terminal, not the account: with its output on a terminal the Angular CLI draws
a progress spinner (`listr2`), whose text-width code calls `Intl.Segmenter`, and the host's Node crashes there.

```bash
node -e "[...new Intl.Segmenter().segment('a')]"     # Segmentation fault, exit 139
```

That is `/usr/bin/node` 22.23.5, the RHEL package, built with the reduced ICU data (it formats a Czech month name in
English, and `/usr/share/node-22` holds no data file). `new Intl.Segmenter()` works and every `segment()` call
crashes, with the JIT on or off; `Intl.Collator`, `DateTimeFormat` and `NumberFormat` work. An agent session has no
terminal, so the spinner never ran there; `script -qec 'npm run build' /dev/null` reproduces the crash in one.

`angular.json` sets `"progress": false` for the build, which the dev server and the unit tests use too, so no CLI
command of this project draws the spinner. Checked on a pseudo-terminal: `ng build`, `ng test` and `ng serve`.

- Not tried: whether `dnf install nodejs-full-i18n`, the package with the full ICU data, ends the crash.
- Any other Node command-line tool that measures text width on a terminal can crash the same way on this host.
- Analytics are not involved: `angular.json` has `"analytics": false`, and `verify.sh` exports
  `NG_CLI_ANALYTICS=false`. `export NG_CLI_ANALYTICS=false` in a shell profile turns them off for every other Angular
  workspace on the host.

## Compiler error CS1504 on an `.editorconfig` in a parent directory

Without the setting in `Directory.Build.props`, `dotnet build ATR.Web.slnx` fails in every project with:

```
CSC : error CS1504: Source file '/home/operator/src/.editorconfig' could not be opened -- Access to the path '/home/operator/src/.editorconfig' is denied.
```

MSBuild passes the compiler every `.editorconfig` from the project directory up to the file-system root, and `csc`
opens each one it receives. The repository's `.editorconfig` sets `root = true`, which stops the compiler applying
the files in its parent directories but does not stop MSBuild passing them. The `.editorconfig` files in
`/home/operator/src` and `/home/operator/src/projects` carry `user_home_t`, which `ai_tools_t` does not read.

`Directory.Build.props` sets `DiscoverEditorConfigFiles` to `false` and passes the repository's `.editorconfig` as the
one `EditorConfigFiles` item, so the build reads its analyzer settings from the repository alone. The property without
the item drops the repository's file too, and `ATR.Web.Tests` then fails on CA1861, which that file sets to `none`
for tests.

## NUnit run stops on a parent directory

With `NUnit3TestAdapter` 6.3.1, `dotnet test` does not run any test and reports:

```
An exception occurred while invoking executor 'executor://nunit3testexecutor/': Access to the path '/home/operator/src/projects' is denied. Access denied while trying to create "TestResults" folder in mentioned location.
```

The `TestResults` text is vstest's wording for any `UnauthorizedAccessException`, and `--results-directory` does not
change the outcome. NUnit engine 3.22, which adapter 6.3.1 ships, lists every parent directory of the test output up to
the file-system root while it looks for `NUnit.Extension.*/**/tools/`, and an `.addins` file in the output does not stop
that walk ([nunit-console#1966](https://github.com/nunit/nunit-console/issues/1966)). The sandbox denies `ai_tools_t`
listing a project's parent directories, so the walk throws at the repository's parent. Engine 3.23, which adapter 6.4.0
ships, skips a directory it cannot read, and `Directory.Packages.props` pins adapter 6.4.0.
