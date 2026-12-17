#!/usr/bin/env bash
# SPDX-License-Identifier: MIT
# Dry run of packaging/atr-web-collector.sh against stub ATR commands that print the `findings` fixture's streams and
# exit 4, 5 and 1. Asserts the exit capture, the saved bytes, `meta` written last, the `current` swap, the group the
# setgid snapshot root hands down, the prune's newest-three rule and grace, and a failed run leaving `current` alone. Runs
# without root; the group check then needs a supplementary group, and prints `skip` without one.
#
#   tests/packaging/collector.sh
set -euo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
readonly COLLECTOR="${here}/../../packaging/atr-web-collector.sh"
readonly FIXTURE="${here}/../fixtures/snapshots/findings/runs/20261105T120000Z"
work="$(mktemp -d)"
readonly work
trap 'rm -rf -- "${work}"' EXIT

failures=0
check() {
    local label="$1"
    shift
    if "$@"; then
        printf 'ok    %s\n' "${label}"
    else
        printf 'FAIL  %s\n' "${label}"
        failures=$((failures + 1))
    fi
}

# The stubs find the run directory from their own stdout, which the collector points into it, and record what the
# last report's command observes: whether the run has `meta` yet and where `current` points.
mkdir -p "${work}/bin"
cat > "${work}/bin/admin" <<EOF
#!/usr/bin/env bash
case "\$*" in
    "system layout --check --all --format tsv") cat "${FIXTURE}/layout.stdout"; exit 4 ;;
    "system post-upgrade --check --all --format tsv") cat "${FIXTURE}/post-upgrade.stdout"; exit 4 ;;
    "assets list") cat "${FIXTURE}/assets.stdout"; printf 'assets: rpm -Vv was slow\n' >&2; exit 5 ;;
    "status") cat "${FIXTURE}/status.stdout"; exit 4 ;;
    "--version") printf 'ai-tools-admin 9.9.9\nextra line\n'; exit 0 ;;
    *) printf 'stub admin: unexpected arguments: %s\n' "\$*" >&2; exit 64 ;;
esac
EOF
cat > "${work}/bin/cli" <<EOF
#!/usr/bin/env bash
[[ "\$*" == audit ]] || { printf 'stub cli: unexpected arguments: %s\n' "\$*" >&2; exit 64; }
run="\$(dirname "\$(readlink /proc/\$\$/fd/1)")"
{ [[ -e "\${run}/meta" ]] && printf 'meta-present\n' || printf 'meta-absent\n'
  readlink "\${ATR_WEB_ROOT}/current" || printf 'no-current\n'; } > "${work}/observed"
printf 'ai-tools audit: the audit trail could not be read\n' >&2
exit 1
EOF
chmod 755 "${work}/bin/admin" "${work}/bin/cli"

# The group stands in for atr-web-snapshots, the group of the snapshot root, and differs from the collector's primary
# group, so a run that has it took it from the setgid root: daemon as root, else a supplementary group of the caller.
# Without one, the group is the primary group, which a run would have without the setgid bit, and the group check
# prints `skip`.
primary="$(id -gn)"
group="${primary}"
if ((EUID == 0)) && getent group daemon > /dev/null; then
    group=daemon
else
    for candidate in $(id -Gn); do
        if [[ "${candidate}" != "${primary}" ]]; then
            group="${candidate}"
            break
        fi
    done
fi

# make_root <dir>: the tmpfiles mode on a snapshot root, set before runs/ exists as on a host. Where setfacl exists
# the root also gets a default ACL that opens new files to everyone: under a default ACL a new file takes its mode
# from the ACL and not from the umask, so the mode checks below hold only if the collector sets its modes itself.
make_root() {
    mkdir "$1"
    if command -v setfacl > /dev/null; then
        setfacl -d -m u::rwx,g::rwx,o::rwx "$1"
    fi
    chgrp "${group}" "$1"
    chmod 2750 "$1"
    mkdir "$1/runs"
}

now="$(date -u +%s)"
run_id() { date -u -d "@$1" +%Y%m%dT%H%M%SZ; }
# make_run <root> <age in seconds>: a complete run that old.
make_run() {
    local run
    run="$1/runs/$(run_id $((now - $2)))"
    mkdir -p "${run}"
    printf 'STARTED_AT=x\n' > "${run}/meta"
}

root="${work}/snapshots"
make_root "${root}"
# Older runs, by age: the newest three of all runs stay, and so does any run younger than an hour.
previous="$(run_id $((now - 600)))"
for age in 600 1200 1800 5400 7200 10800; do
    make_run "${root}" "${age}"
done
mkdir "${root}/runs/notes"
ln -s "runs/${previous}" "${root}/current"

export ATR_WEB_ROOT="${root}" ATR_WEB_ADMIN="${work}/bin/admin" ATR_WEB_CLI="${work}/bin/cli"
export ATR_WEB_NOW="${now}"

# The collector runs under an open umask, which its own umask and its chmod calls have to override.
status=0
(umask 000 && "${COLLECTOR}") || status=$?
check "the collector exits 0 when reports exit 4, 5 and 1" test "${status}" -eq 0

current="$(readlink "${root}/current")"
run="${root}/${current}"
check "current links to the new run" test "${current}" != "runs/${previous}" -a -d "${run}"
check "the swap leaves no temporary link" test ! -e "${root}/.current.tmp" -a ! -L "${root}/.current.tmp"
check "the run has meta and no temporary meta" test -f "${run}/meta" -a ! -e "${run}/.meta.tmp"
check "meta was absent while the last report ran" grep -qx meta-absent "${work}/observed"
check "current still named the previous run while the last report ran" grep -qx "runs/${previous}" "${work}/observed"

for report in layout post-upgrade assets status; do
    check "${report}.stdout holds the command's bytes" cmp -s "${FIXTURE}/${report}.stdout" "${run}/${report}.stdout"
done
expected_exit() { printf '%s\n' "$1" | cmp -s - "${run}/$2.exit"; }
check "exit 4 is captured" expected_exit 4 layout
check "exit 5 is captured" expected_exit 5 assets
check "exit 1 is captured" expected_exit 1 audit
check "stderr is saved apart from stdout" grep -qx 'assets: rpm -Vv was slow' "${run}/assets.stderr"
check "an empty stderr is an empty file" test -f "${run}/layout.stderr" -a ! -s "${run}/layout.stderr"
check ".cmd holds the argument vector" grep -qx "${work}/bin/admin system layout --check --all --format tsv" "${run}/layout.cmd"
check "meta names the ATR version's first line" grep -qx 'AI_TOOLS_VERSION=ai-tools-admin 9.9.9' "${run}/meta"
check "meta has the reader's form" grep -Eqz \
    '^STARTED_AT=[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z
FINISHED_AT=[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z
AI_TOOLS_VERSION=ai-tools-admin 9.9.9
COLLECTOR_VERSION=1
$' "${run}/meta"

check "runs/ is 2750" test "$(stat -c '%a' "${root}/runs")" = 2750
check "a run directory is 2750" test "$(stat -c '%a' "${run}")" = 2750
# Every file of the run, meta included: none is left at the mode the umask or the default ACL would give.
check "every saved file is 0640" test -z "$(find "${run}" -type f ! -perm 0640 -print -quit)"
if [[ "${group}" == "${primary}" ]]; then
    printf 'skip  a run and its files take the group of the snapshot root (the caller has no group besides %s)\n' "${primary}"
else
    check "a run and its files take the group of the snapshot root" \
        test "$(stat -c '%G' "${run}") $(stat -c '%G' "${run}/layout.stdout")" = "${group} ${group}"
fi

kept() { test -d "$1/runs/$(run_id $((now - $2)))"; }
pruned() { test ! -e "$1/runs/$(run_id $((now - $2)))"; }
check "the newest runs stay (10 min)" kept "${root}" 600
check "the newest runs stay (20 min)" kept "${root}" 1200
check "a run younger than an hour stays beyond the newest three (30 min)" kept "${root}" 1800
check "a run older than an hour beyond the newest three is pruned (90 min)" pruned "${root}" 5400
check "a run older than an hour beyond the newest three is pruned (3 h)" pruned "${root}" 10800
check "a directory that is not a run is left alone" test -d "${root}/runs/notes"

# The newest three without the grace: every older run is past the hour, so only the count keeps one.
old="${work}/old"
make_root "${old}"
for age in 5400 7200 10800 14400; do
    make_run "${old}" "${age}"
done
ln -s "runs/$(run_id $((now - 5400)))" "${old}/current"
status=0
ATR_WEB_ROOT="${old}" "${COLLECTOR}" || status=$?
check "a second root's run exits 0" test "${status}" -eq 0
check "the newest three stay past the hour (90 min)" kept "${old}" 5400
check "the newest three stay past the hour (2 h)" kept "${old}" 7200
check "a run past the hour beyond the newest three is pruned (3 h)" pruned "${old}" 10800
check "a run past the hour beyond the newest three is pruned (4 h)" pruned "${old}" 14400

# A failed run in a root that holds a previous run: the first report's command deletes the run directory, so the
# collector cannot write that report's exit status and stops before it swaps current.
failing="${work}/failing"
make_root "${failing}"
make_run "${failing}" 600
ln -s "runs/${previous}" "${failing}/current"
cat > "${work}/bin/vanish" <<EOF
#!/usr/bin/env bash
rm -rf -- "\$(dirname "\$(readlink /proc/\$\$/fd/1)")"
: > "${work}/vanished"
EOF
chmod 755 "${work}/bin/vanish"
status=0
ATR_WEB_ROOT="${failing}" ATR_WEB_ADMIN="${work}/bin/vanish" "${COLLECTOR}" 2> /dev/null || status=$?
check "the failing command ran in the collector's run" test -e "${work}/vanished"
check "the collector exits non-zero when it cannot write the run" test "${status}" -ne 0
check "a failed run leaves current where it was" test "$(readlink "${failing}/current")" = "runs/${previous}"
check "a failed run leaves the previous run" kept "${failing}" 600

# The unit's RestrictSUIDSGID=yes refuses a chmod whose mode carries the set-group-ID bit, also one that only keeps
# the bit a directory has. A chmod stub stands in for that filter. On a snapshot root as tmpfiles makes it, with no
# ACL, the directories take their mode from the setgid root and the umask, and the collector has to finish two runs
# without such a call. An earlier collector that set the mode of runs/ on every run ended each one with EPERM.
if command -v setfacl > /dev/null; then
    mkdir "${work}/strictbin"
    cat > "${work}/strictbin/chmod" <<'STUB'
#!/usr/bin/env bash
for arg in "$@"; do
    case "${arg}" in
        [2467][0-7][0-7][0-7] | 0[2467][0-7][0-7][0-7])
            printf 'chmod: mode %s: Operation not permitted\n' "${arg}" >&2
            exit 1
            ;;
    esac
    if [[ -d "${arg}" && -g "${arg}" ]]; then
        printf 'chmod: %s keeps its set-group-ID bit: Operation not permitted\n' "${arg}" >&2
        exit 1
    fi
done
exec /usr/bin/chmod "$@"
STUB
    chmod 755 "${work}/strictbin/chmod"
    strict="${work}/strict"
    mkdir "${strict}"
    setfacl -b -k "${strict}"
    chgrp "${group}" "${strict}"
    chmod 2750 "${strict}"
    status=0
    PATH="${work}/strictbin:${PATH}" ATR_WEB_ROOT="${strict}" "${COLLECTOR}" || status=$?
    check "the first run under RestrictSUIDSGID exits 0" test "${status}" -eq 0
    # A run id has a resolution of one second, and the collector refuses a second run within it.
    sleep 1.1
    status=0
    PATH="${work}/strictbin:${PATH}" ATR_WEB_ROOT="${strict}" "${COLLECTOR}" || status=$?
    check "a second run, with runs/ in place, exits 0" test "${status}" -eq 0
    check "its runs/ is 2750" test "$(stat -c '%a' "${strict}/runs")" = 2750
    check "its run directory is 2750" test "$(stat -c '%a' "${strict}/$(readlink "${strict}/current")")" = 2750
    check "its files are 0640" \
        test -z "$(find "${strict}/$(readlink "${strict}/current")" -type f ! -perm 0640 -print -quit)"
else
    printf 'skip  the runs under RestrictSUIDSGID: need setfacl for a root without an ACL\n'
fi

if ((failures > 0)); then
    printf '%d check(s) failed\n' "${failures}" >&2
    exit 1
fi
printf 'all checks passed\n'
