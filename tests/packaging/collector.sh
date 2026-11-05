#!/usr/bin/env bash
# SPDX-License-Identifier: MIT
# Dry run of packaging/atr-webui-snapshot.sh against stub ATR commands that print the `findings` fixture's streams and
# exit 4, 5 and 1. Asserts the exit capture, the saved bytes, `meta` written last, the `current` swap, the group the
# setgid root hands down, the prune grace, and a failed run leaving `current` alone. Runs without root.
#
#   tests/packaging/collector.sh
set -euo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
readonly COLLECTOR="${here}/../../packaging/atr-webui-snapshot.sh"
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
run="\$(dirname "\$(readlink /proc/self/fd/1)")"
{ [[ -e "\${run}/meta" ]] && printf 'meta-present\n' || printf 'meta-absent\n'
  readlink "\${ATR_WEBUI_ROOT}/current" || printf 'no-current\n'; } > "${work}/observed"
printf 'ai-tools audit: the audit trail could not be read\n' >&2
exit 1
EOF
chmod 755 "${work}/bin/admin" "${work}/bin/cli"

# The tmpfiles mode on the root, set before runs/ exists as on a host. The group stands in for atr-webui: daemon when
# the test runs as root, so the group differs from the collector's own, else the caller's group.
root="${work}/snapshots"
mkdir "${root}"
group="$(id -gn)"
if ((EUID == 0)) && getent group daemon > /dev/null; then
    group=daemon
fi
chgrp "${group}" "${root}"
chmod 2750 "${root}"
mkdir "${root}/runs"

now="$(date -u +%s)"
run_id() { date -u -d "@$1" +%Y%m%dT%H%M%SZ; }
make_run() {
    mkdir -p "${root}/runs/$1"
    printf 'STARTED_AT=x\n' > "${root}/runs/$1/meta"
}
# Older runs, by age: the newest three of all runs stay, and so does any run younger than an hour.
previous="$(run_id $((now - 600)))"
for age in 600 1200 1800 5400 7200 10800; do
    make_run "$(run_id $((now - age)))"
done
mkdir "${root}/runs/notes"
ln -s "runs/${previous}" "${root}/current"

export ATR_WEBUI_ROOT="${root}" ATR_WEBUI_ADMIN="${work}/bin/admin" ATR_WEBUI_CLI="${work}/bin/cli"
export ATR_WEBUI_NOW="${now}"

status=0
"${COLLECTOR}" || status=$?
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

check "a run directory is 2750 and keeps the root's group" test "$(stat -c '%a %G' "${run}")" = "2750 ${group}"
check "a saved file is 0640 and keeps the root's group" test "$(stat -c '%a %G' "${run}/layout.stdout")" = "640 ${group}"

kept() { test -d "${root}/runs/$(run_id $((now - $1)))"; }
pruned() { test ! -e "${root}/runs/$(run_id $((now - $1)))"; }
check "the newest runs stay (10 min)" kept 600
check "the newest runs stay (20 min)" kept 1200
check "a run younger than an hour stays beyond the newest three (30 min)" kept 1800
check "a run older than an hour beyond the newest three is pruned (90 min)" pruned 5400
check "a run older than an hour beyond the newest three is pruned (3 h)" pruned 10800
check "a directory that is not a run is left alone" test -d "${root}/runs/notes"

# A failed run: the root cannot hold a run directory, so the collector stops before touching current.
printf 'not a directory\n' > "${work}/blocked"
status=0
ATR_WEBUI_ROOT="${work}/blocked/snapshots" "${COLLECTOR}" 2> /dev/null || status=$?
check "the collector exits non-zero when it cannot create the run" test "${status}" -ne 0
check "a failed run leaves current where it was" test "$(readlink "${root}/current")" = "${current}"

if ((failures > 0)); then
    printf '%d check(s) failed\n' "${failures}" >&2
    exit 1
fi
printf 'all checks passed\n'
