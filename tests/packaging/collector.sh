#!/usr/bin/env bash
# SPDX-License-Identifier: MIT
# Dry runs of packaging/atr-web-collector.sh against stub ATR commands that print the streams of the `findings` fixture
# and exit 4, 5 and 1. Asserts per report: the saved bytes and status, `meta` with the run's version; the publication
# (written as `.partial-<id>`, renamed to `<id>`, `current` swapped, an earlier report published while a later one
# runs, the command writing into a FIFO and without the lock's descriptor); the modes and the group the setgid
# snapshot root hands down; the prune by count and by the start of the capture that replaced one; the removal of what
# a stopped run left; a timeout published as failed, with the next report published after it, and the process group of
# a command ended before its capture is published; statuses a command exits with by itself that are not timeouts;
# a launch held past its deadline, a command that exits between the deadline's check and its SIGTERM, and one that
# exits 0 at its SIGTERM; a group that cannot be probed; a stream held open from outside the group, and the bound on
# a stream; a write that fails for one report while the others publish; a listing that fails; a link where
# a directory belongs; each form of tests/packaging/report-forms.sh, which tests/packaging/install.sh names alike;
# a failed timestamp and a failed prune; a second run in the same second refused, and one while another holds the
# lock; the timeouts' form and a missing setsid; the shipped timeouts against the unit's TimeoutStartSec and the
# timer; the version command.
#
# The stubs are bash scripts that the collector runs through bash: ATR_WEB_ADMIN and ATR_WEB_CLI name bash, and the
# collector runs in a directory holding a script per subcommand (`system`, `assets`, `status`, `audit`), which
# `bash system layout --check ...` opens there. The version command, which `bash --version` cannot stand in for, is
# a stub script run through bash by a setsid function. The suite so executes no file it writes, and runs from a mount
# that does not execute (/tmp on the EL10 host). The chmod that RestrictSUIDSGID=yes refuses, the failures of find,
# date, mv and kill, and the delays of setsid and kill, are functions the collector inherits (export -f).
# Runs without root; the group check then needs a supplementary group, and prints `skip` without one.
#
#   tests/packaging/collector.sh
set -euo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
readonly COLLECTOR="${here}/../../packaging/atr-web-collector.sh"
readonly UNIT="${here}/../../packaging/atr-web-collector.service"
readonly TIMER="${here}/../../packaging/atr-web-collector.timer"
readonly REPORTS=(layout post-upgrade assets status audit)
# The bound on each stream the collector saves, from the script.
eval "$(grep -E '^readonly MAX_STREAM_BYTES=' "${COLLECTOR}")"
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

# The clock of every run: ATR_WEB_NOW names each capture and drives the prune, so a capture's id is id_ago 0.
NOW="$(date -u -d 2026-11-05T12:30:00Z +%s)"
readonly NOW
id_ago() { date -u -d "@$((NOW - $1))" +%Y%m%dT%H%M%SZ; }
NEW="$(id_ago 0)"
readonly NEW

# link_text <link>: the target a symbolic link holds, as the reader compares it.
link_text() { find "$1" -maxdepth 0 -type l -printf '%l'; }
# resolves_to <root> <report> <id>: the report's `current` is a link whose text is the id, and it resolves to that
# capture directory.
resolves_to() {
    [[ "$(link_text "$1/reports/$2/current")" == "$3" && "$1/reports/$2/current" -ef "$1/reports/$2/$3" ]]
}
lacks() { ! grep -q -- "$1" "$2"; }
kept() { test -d "$1/reports/$2/$(id_ago "$3")"; }
retired() { test ! -e "$1/reports/$2/$(id_ago "$3")"; }
# leftovers <root>: what a run leaves beside the captures and the links, which a finished run leaves none of.
leftovers() { find "$1/reports" -mindepth 2 -maxdepth 2 -name '.*' -print; }

# The stubs. STUB_FIXTURE is the findings fixture; the audit stub, which runs last, writes what it observes of the
# tree to STUB_OBSERVED.
stubs="${work}/stubs"
mkdir "${stubs}"
export STUB_FIXTURE="${here}/../fixtures/snapshots/findings/reports" STUB_OBSERVED="${work}/observed"
cat > "${stubs}/system" <<'EOF'
case "$*" in
    "layout --check --all --format tsv") cat "${STUB_FIXTURE}/layout/current/layout.stdout"; exit 4 ;;
    "post-upgrade --check --all --format tsv") cat "${STUB_FIXTURE}/post-upgrade/current/post-upgrade.stdout"; exit 4 ;;
    *) printf 'stub system: unexpected arguments: %s\n' "$*" >&2; exit 64 ;;
esac
EOF
cat > "${stubs}/assets" <<'EOF'
[[ "$*" == list ]] || { printf 'stub assets: unexpected arguments: %s\n' "$*" >&2; exit 64; }
cat "${STUB_FIXTURE}/assets/current/assets.stdout"
printf 'assets: rpm -Vv was slow\n' >&2
exit 5
EOF
cat > "${stubs}/status" <<'EOF'
[[ $# -eq 0 ]] || { printf 'stub status: unexpected arguments: %s\n' "$*" >&2; exit 64; }
cat "${STUB_FIXTURE}/status/current/status.stdout"
exit 4
EOF
cat > "${stubs}/audit" <<'EOF'
[[ $# -eq 0 ]] || { printf 'stub audit: unexpected arguments: %s\n' "$*" >&2; exit 64; }
if [[ -p /dev/stdout ]]; then stdout_kind=fifo; else stdout_kind=other; fi
lock_descriptors="$(find "/proc/$$/fd" -mindepth 1 -lname "${ATR_WEB_LOCK}" | wc -l)"
resolves() {
    local capture
    for capture in "$1"/[0-9]*; do
        if [[ "$1/current" -ef "${capture}" ]]; then printf '%s' "${capture##*/}"; fi
    done
}
{
    printf 'stdout=%s\nlock-descriptors=%s\n' "${stdout_kind}" "${lock_descriptors}"
    printf 'layout-current=%s\n' "$(resolves "${ATR_WEB_ROOT}/reports/layout")"
    printf 'audit-current=%s\n' "$(resolves "${ATR_WEB_ROOT}/reports/audit")"
    for partial in "${ATR_WEB_ROOT}"/reports/audit/.partial-*; do
        if [[ -e "${partial}/meta" ]]; then printf 'partial-with-meta\n'; else printf 'partial=%s\n' "${partial##*/}"; fi
    done
} > "${STUB_OBSERVED}"
printf 'ai-tools audit: the audit trail could not be read\n' >&2
exit 1
EOF

# collect <root> [VAR=value...]: one run in the stub directory, with the given environment and <root>.lock for its
# lock; prints the exit status and keeps standard error in ${work}/stderr.
collect() {
    local root="$1" status=0
    shift
    (cd "${stubs}" && env ATR_WEB_ROOT="${root}" ATR_WEB_LOCK="${root}.lock" ATR_WEB_ADMIN="${BASH}" \
        ATR_WEB_CLI="${BASH}" ATR_WEB_NOW="${NOW}" "$@" bash "${COLLECTOR}") 2> "${work}/stderr" || status=$?
    printf '%s\n' "${status}"
}

# The group stands in for atr-web-snapshots, the group of the snapshot root, and differs from the collector's primary
# group, so a capture that has it took it from the setgid root: daemon as root, else a supplementary group of the
# caller. Without one, the group is the primary group, which a capture would have without the setgid bit, and the
# group check prints `skip`.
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

# make_root <dir>: the tmpfiles mode on a snapshot root. Where setfacl exists the root also gets a default ACL that
# opens new files to everyone: under a default ACL a new file takes its mode from the ACL and not from the umask, so the
# mode checks hold only if the collector sets its modes itself.
make_root() {
    mkdir "$1"
    if command -v setfacl > /dev/null; then
        setfacl -d -m u::rwx,g::rwx,o::rwx "$1"
    fi
    chgrp "${group}" "$1"
    chmod 2750 "$1"
}
# make_capture <root> <report> <age in seconds>: a capture directory of that age, holding a meta.
make_capture() {
    local capture
    capture="$1/reports/$2/$(id_ago "$3")"
    mkdir -p "${capture}"
    printf 'STARTED_AT=x\n' > "${capture}/meta"
}
# point <root> <report> <age>: the report's `current` links to the capture of that age.
point() { ln -sfn "$(id_ago "$3")" "$1/reports/$2/current"; }

# --- One run over a tree that a host has after earlier runs, and after a stopped one.
root="${work}/snapshots"
make_root "${root}"
make_capture "${root}" layout 600
make_capture "${root}" layout 1200
point "${root}" layout 600
mkdir "${root}/reports/layout/notes"
# post-upgrade: no capture yet, and what a run stopped while it wrote and a prune stopped while it deleted left.
mkdir -p "${root}/reports/post-upgrade/.partial-$(id_ago 200)" "${root}/reports/post-upgrade/.pruned-$(id_ago 7200)"
# assets: a capture newer than `current`, renamed into place by a run stopped before its swap, and a prune that
# stopped between its rename and its delete.
make_capture "${root}" assets 600
make_capture "${root}" assets 300
point "${root}" assets 600
mkdir "${root}/reports/assets/.pruned-$(id_ago 7200)"
# status: no directory yet. audit: a current the audit stub sees while it runs.
make_capture "${root}" audit 600
point "${root}" audit 600

# The collector runs under an open umask, which its own umask and its chmod calls have to override.
status="$(umask 000 && collect "${root}")"
check "the collector exits 0 when reports exit 4, 5 and 1" test "${status}" -eq 0
for report in "${REPORTS[@]}"; do
    check "${report}: current links to the new capture by its id" resolves_to "${root}" "${report}" "${NEW}"
    check "${report}: the capture has meta" test -f "${root}/reports/${report}/${NEW}/meta"
done
check "nothing is left beside the captures and the links" test -z "$(leftovers "${root}")"
check "layout keeps the capture it replaced" kept "${root}" layout 600
check "and the one before it" kept "${root}" layout 1200
check "a directory that is not a capture is left alone" test -d "${root}/reports/layout/notes"
check "a capture newer than current, which was never published, is removed" retired "${root}" assets 300
check "the capture current named stays" kept "${root}" assets 600

check "the audit stub ran" test -s "${work}/observed"
check "an earlier report was published while audit ran" grep -qx "layout-current=${NEW}" "${work}/observed"
check "audit's current named its previous capture while audit ran" \
    grep -qx "audit-current=$(id_ago 600)" "${work}/observed"
check "audit ran into .partial-<id>, without meta" grep -qx "partial=.partial-${NEW}" "${work}/observed"
check "the command wrote into a FIFO, not the capture's file" grep -qx stdout=fifo "${work}/observed"
check "and did not hold the descriptor of the lock" grep -qx lock-descriptors=0 "${work}/observed"

capture="${root}/reports/layout/${NEW}"
for report in layout post-upgrade assets status; do
    check "${report}.stdout holds the command's bytes" \
        cmp -s "${STUB_FIXTURE}/${report}/current/${report}.stdout" "${root}/reports/${report}/${NEW}/${report}.stdout"
done
expected_exit() { printf '%s\n' "$1" | cmp -s - "${root}/reports/$2/${NEW}/$2.exit"; }
check "exit 4 is captured" expected_exit 4 layout
check "exit 5 is captured" expected_exit 5 assets
check "exit 1 is captured" expected_exit 1 audit
check "stderr is saved apart from stdout" grep -qx 'assets: rpm -Vv was slow' "${root}/reports/assets/${NEW}/assets.stderr"
check "an empty stderr is an empty file" test -f "${capture}/layout.stderr" -a ! -s "${capture}/layout.stderr"
check ".cmd holds the argument vector" grep -qx "${BASH} system layout --check --all --format tsv" "${capture}/layout.cmd"
check "a capture holds meta and its report's four files alone" test "$(find "${capture}" -mindepth 1 -printf '%f\n' \
    | LC_ALL=C sort | tr '\n' ' ')" = 'layout.cmd layout.exit layout.stderr layout.stdout meta '
version="$("${BASH}" --version)"
version="${version%%$'\n'*}"
check "meta has the reader's form, the run's start and the version's first line" cmp -s "${capture}/meta" \
    <(printf 'STARTED_AT=2026-11-05T12:30:00Z\nFINISHED_AT=2026-11-05T12:30:00Z\nAI_TOOLS_VERSION=%s\nCOLLECTOR_VERSION=2\n' \
        "${version}")
check "every capture of the run has the version" \
    test "$(grep -lx "AI_TOOLS_VERSION=${version}" "${root}"/reports/*/"${NEW}"/meta | wc -l)" -eq 5

# made_by_run: reports/, each report's directory and each new capture, beside what the setup made.
made_by_run() { find "${root}/reports" -maxdepth 1 "$@"; find "${root}"/reports/*/"${NEW}" "$@"; }
check "reports/ is 2750" test "$(stat -c '%a' "${root}/reports")" = 2750
check "every directory the run made or used is 2750" test -z "$(made_by_run -type d ! -perm 2750 -print -quit)"
# Every file of every new capture, meta included: none is left at the mode the umask or the default ACL would give.
check "every saved file is 0640" \
    test -z "$(find "${root}"/reports/*/"${NEW}" -type f ! -perm 0640 -print -quit)"
if [[ "${group}" == "${primary}" ]]; then
    printf 'skip  a capture and its files take the group of the snapshot root (the caller has no group besides %s)\n' \
        "${primary}"
else
    check "every directory and file the run made takes the group of the snapshot root" \
        test -z "$(made_by_run ! -type l ! -group "${group}" -print -quit)"
fi

# --- The prune, per report.
prune="${work}/prune"
make_root "${prune}"
# layout: a current two hours old replaced at 12:00 and still kept at 12:30, beyond the newest three. Before it,
# a capture replaced 2.5 hours ago goes.
for age in 900 1800 9000 12600; do make_capture "${prune}" layout "${age}"; done
point "${prune}" layout 900
# post-upgrade and assets: the hour's boundary. The capture replaced at 3600 seconds goes, at 3599 it stays.
for age in 600 900 3600 7000; do make_capture "${prune}" post-upgrade "${age}"; done
point "${prune}" post-upgrade 600
for age in 600 900 3599 7000; do make_capture "${prune}" assets "${age}"; done
point "${prune}" assets 600
# status: every capture is past the hour, so the count alone keeps the newest three.
for age in 5400 7200 10800 14400; do make_capture "${prune}" status "${age}"; done
point "${prune}" status 5400
# audit: the id layout's prune removes, kept here: it was replaced within the hour.
for age in 600 900 1200 12600; do make_capture "${prune}" audit "${age}"; done
point "${prune}" audit 600

check "a run over the prune's tree exits 0" test "$(collect "${prune}")" -eq 0
check "the newest three stay (layout: 15 min)" kept "${prune}" layout 900
check "the newest three stay (layout: 30 min)" kept "${prune}" layout 1800
check "a capture 2.5 h old, replaced 30 min ago, stays beyond the newest three" kept "${prune}" layout 9000
check "a capture replaced 2.5 h ago goes" retired "${prune}" layout 12600
check "a capture replaced exactly an hour ago goes" retired "${prune}" post-upgrade 7000
check "the capture that replaced it stays, within the hour" kept "${prune}" post-upgrade 3600
check "a capture replaced 3599 seconds ago stays" kept "${prune}" assets 7000
check "the newest three stay past the hour (90 min)" kept "${prune}" status 5400
check "the newest three stay past the hour (2 h)" kept "${prune}" status 7200
check "a capture past the hour beyond the newest three goes (3 h)" retired "${prune}" status 10800
check "a capture past the hour beyond the newest three goes (4 h)" retired "${prune}" status 14400
check "an id another report removed stays in its own report" kept "${prune}" audit 12600
check "the prune leaves nothing beside the captures" test -z "$(leftovers "${prune}")"

# --- Reports that reach their timeout. layout ignores SIGTERM and keeps writing, so it ends by SIGKILL; post-upgrade
# ends at SIGTERM; status's leader ends at SIGTERM and leaves a child in its group that ignores it and would write after
# the SIGKILL. Each is published as failed with the mark, its group gone, and assets runs after them.
slow="${work}/slow"
make_root "${slow}"
cp -r "${stubs}" "${work}/slow-stubs"
cat > "${work}/slow-stubs/system" <<'EOF'
case "$1" in
    layout) trap '' TERM; while :; do printf 'partial\n'; sleep 0.1; done ;;
    post-upgrade) printf 'started\n'; sleep 30 ;;
esac
EOF
cat > "${work}/slow-stubs/status" <<'EOF'
( trap '' TERM; sleep 2.5; printf 'late\n' ) &
printf 'early\n'
sleep 30
EOF
status=0
(cd "${work}/slow-stubs" && ATR_WEB_ROOT="${slow}" ATR_WEB_LOCK="${slow}.lock" ATR_WEB_ADMIN="${BASH}" ATR_WEB_CLI="${BASH}" ATR_WEB_NOW="${NOW}" \
    ATR_WEB_TIMEOUT_LAYOUT=1 ATR_WEB_TIMEOUT_POST_UPGRADE=1 ATR_WEB_TIMEOUT_STATUS=1 ATR_WEB_TIMEOUT_KILL_AFTER=1 \
    bash "${COLLECTOR}") 2> /dev/null || status=$?
check "a run whose reports time out exits 0" test "${status}" -eq 0
layout_capture="${slow}/reports/layout/${NEW}"
status_capture="${slow}/reports/status/${NEW}"
check "a report that ignores SIGTERM is published, with the status of its SIGKILL" \
    grep -qx 137 "${layout_capture}/layout.exit"
check "its meta marks the timeout" grep -qx 'TIMED_OUT_AFTER=1' "${layout_capture}/meta"
check "a report that ends at SIGTERM is published with that status, 143" \
    grep -qx 143 "${slow}/reports/post-upgrade/${NEW}/post-upgrade.exit"
check "its meta marks the timeout" grep -qx 'TIMED_OUT_AFTER=1' "${slow}/reports/post-upgrade/${NEW}/meta"
check "what it wrote before the timeout is kept" grep -qx started "${slow}/reports/post-upgrade/${NEW}/post-upgrade.stdout"
check "a leader that ends at SIGTERM before its child is published with 143 and the mark" \
    test "$(cat "${status_capture}/status.exit")" = 143 -a "$(grep -c TIMED_OUT_AFTER=1 "${status_capture}/meta")" = 1
layout_size="$(stat -c '%s' "${layout_capture}/layout.stdout")"
status_bytes="$(cat "${status_capture}/status.stdout")"
# Past the time the child of status would write, had it outlived the SIGKILL of its group.
sleep 2.6
check "nothing writes to a published capture after its timeout" \
    test "${layout_size}" -gt 0 -a "$(stat -c '%s' "${layout_capture}/layout.stdout")" = "${layout_size}"
check "a child that ignored SIGTERM in the group did not write to the published capture" \
    test "${status_bytes}" = early -a "$(cat "${status_capture}/status.stdout")" = early
check "the report after them is published, without the mark" \
    resolves_to "${slow}" assets "${NEW}"
check "and its meta has no timeout mark" lacks TIMED_OUT_AFTER "${slow}/reports/assets/${NEW}/meta"

# --- Statuses a command exits with by itself before its limit are not timeouts: 124 after 0.6 seconds of a one-second
# limit, which crosses a whole second, and a SIGKILL of its own. What a command leaves running in its group when it
# exits is ended before the capture is published.
native="${work}/native"
make_root "${native}"
cp -r "${stubs}" "${work}/native-stubs"
cat > "${work}/native-stubs/system" <<'EOF'
case "$1" in
    layout) printf 'done\n'; sleep 0.6; exit 124 ;;
    post-upgrade) printf 'done\n'; kill -KILL $$ ;;
esac
EOF
cat > "${work}/native-stubs/assets" <<'EOF'
( sleep 1.5; printf 'late\n' ) &
printf 'done\n'
EOF
status=0
(cd "${work}/native-stubs" && ATR_WEB_ROOT="${native}" ATR_WEB_LOCK="${native}.lock" ATR_WEB_ADMIN="${BASH}" ATR_WEB_CLI="${BASH}" \
    ATR_WEB_NOW="${NOW}" ATR_WEB_TIMEOUT_LAYOUT=1 ATR_WEB_TIMEOUT_POST_UPGRADE=2 ATR_WEB_TIMEOUT_ASSETS=2 \
    ATR_WEB_TIMEOUT_KILL_AFTER=1 bash "${COLLECTOR}") 2> /dev/null || status=$?
check "a run whose commands exit 124 and 137 by themselves exits 0" test "${status}" -eq 0
check "an exit of 124 before the limit is captured as it is" grep -qx 124 "${native}/reports/layout/${NEW}/layout.exit"
check "and is not a timeout" lacks TIMED_OUT_AFTER "${native}/reports/layout/${NEW}/meta"
check "a SIGKILL of its own is captured as 137" grep -qx 137 "${native}/reports/post-upgrade/${NEW}/post-upgrade.exit"
check "and is not a timeout" lacks TIMED_OUT_AFTER "${native}/reports/post-upgrade/${NEW}/meta"
sleep 1.6
check "a child left in the group after an exit is ended before it writes" \
    test "$(cat "${native}/reports/assets/${NEW}/assets.stdout")" = 'done'
check "and that exit is not a timeout" lacks TIMED_OUT_AFTER "${native}/reports/assets/${NEW}/meta"

# --- Deadlines against the moments around them, each delay a function the collector inherits. layout exits 0 after
# 0.65 seconds of a one-second limit while the collector, just past a check that found its job running, is held for
# 1.2 seconds (a jobs function that sleeps once after such a check): it is past its deadline by then, and gets no
# SIGTERM and no mark. post-upgrade exits 0 at its SIGTERM: the mark is the SIGTERM's, whatever the status. assets'
# launch is held 1.5 seconds before setsid makes its group (a setsid function that sleeps first): at the deadline it is
# ended as the process it is, and the collector neither waits for it nor runs it. status still runs at its deadline,
# with a child in its group, and its SIGTERM is held 0.6 seconds (a kill function), in which status exits 0: the
# SIGTERM reaches no command, so there is no mark, and the child gets the group's SIGTERM after.
races="${work}/races"
make_root "${races}"
cp -r "${stubs}" "${work}/races-stubs"
cat > "${work}/races-stubs/system" <<'EOF'
case "$1" in
    layout) : > "${STUB_STARTED}"; sleep 0.65; printf 'done\n'; exit 0 ;;
    post-upgrade) trap 'exit 0' TERM; printf 'started\n'; sleep 30 & wait ;;
esac
EOF
cat > "${work}/races-stubs/status" <<'EOF'
sleep 30 &
sleep 0.85
: > "${STUB_LATE}"
sleep 0.45
printf 'complete\n'
exit 0
EOF
status=0
SECONDS=0
(
    # The collector calls them, through export -f, which ShellCheck does not see.
    # shellcheck disable=SC2317
    jobs() {
        builtin jobs "$@"
        if [[ -e "${STUB_STARTED}" && ! -e "${STUB_HELD}" ]]; then
            : > "${STUB_HELD}"
            command sleep 1.2
        fi
    }
    # shellcheck disable=SC2317
    kill() {
        if [[ "$1" == -s && "$2" == TERM && -e "${STUB_LATE}" && ! -e "${STUB_TERM_HELD}" ]]; then
            : > "${STUB_TERM_HELD}"
            command sleep 0.6
        fi
        builtin kill "$@"
    }
    # exec runs the program setsid, not this function, in the process the collector started: `exec command setsid`
    # would run /usr/bin/command, which starts setsid as a child of its own.
    # shellcheck disable=SC2317
    setsid() {
        if [[ " $* " == *' assets list '* ]]; then command sleep 1.5 > /dev/null 2>&1; fi
        exec setsid "$@"
    }
    export -f jobs kill setsid
    export STUB_STARTED="${work}/races-started" STUB_HELD="${work}/races-held" STUB_LATE="${work}/races-late" \
        STUB_TERM_HELD="${work}/races-term-held"
    cd "${work}/races-stubs" && ATR_WEB_ROOT="${races}" ATR_WEB_LOCK="${races}.lock" ATR_WEB_ADMIN="${BASH}" \
        ATR_WEB_CLI="${BASH}" ATR_WEB_NOW="${NOW}" ATR_WEB_TIMEOUT_LAYOUT=1 ATR_WEB_TIMEOUT_POST_UPGRADE=1 \
        ATR_WEB_TIMEOUT_ASSETS=1 ATR_WEB_TIMEOUT_STATUS=1 ATR_WEB_TIMEOUT_KILL_AFTER=1 bash "${COLLECTOR}"
) 2> "${work}/stderr" || status=$?
check "a run around its deadlines exits 0" test "${status}" -eq 0
check "the collector was held past layout's deadline" test -e "${work}/races-held"
check "a command that exited before the late SIGTERM is captured with its own status" \
    grep -qx 0 "${races}/reports/layout/${NEW}/layout.exit"
check "and no timeout mark" lacks TIMED_OUT_AFTER "${races}/reports/layout/${NEW}/meta"
check "and its output whole" grep -qx 'done' "${races}/reports/layout/${NEW}/layout.stdout"
check "a command that exits 0 at its SIGTERM has the mark" \
    grep -qx 'TIMED_OUT_AFTER=1' "${races}/reports/post-upgrade/${NEW}/meta"
check "and the status it exited with" grep -qx 0 "${races}/reports/post-upgrade/${NEW}/post-upgrade.exit"
check "a launch held past its deadline is ended there, with the mark" test "$(cat \
    "${races}/reports/assets/${NEW}/assets.exit")" = 143 -a "$(grep -c TIMED_OUT_AFTER=1 "${races}/reports/assets/${NEW}/meta")" = 1
check "and its command did not run" test ! -s "${races}/reports/assets/${NEW}/assets.stdout"
check "status's SIGTERM was held past its exit" test -e "${work}/races-term-held"
check "a command that exited before its SIGTERM was sent has no mark, though its child was signalled" \
    lacks TIMED_OUT_AFTER "${races}/reports/status/${NEW}/meta"
check "and its status and output" test "$(cat "${races}/reports/status/${NEW}/status.exit")" = 0 \
    -a "$(cat "${races}/reports/status/${NEW}/status.stdout")" = complete
check "the reports after them publish" resolves_to "${races}" audit "${NEW}"
check "and the run is not held by the launch" test "${SECONDS}" -lt 10

# --- A clock that cannot be read while a report runs (a read function the collector inherits, failing the read of
# /proc/uptime once after a stub asks for it): while layout's command runs, while post-upgrade's is ended (its TERM
# handler asks), and while assets' output is saved (its child, outside the group, asks). Each command is ended with
# SIGKILL, each report keeps its previous capture or has none, and status and audit after them publish.
clock="${work}/clock"
make_root "${clock}"
make_capture "${clock}" layout 600
point "${clock}" layout 600
cp -r "${stubs}" "${work}/clock-stubs"
cat > "${work}/clock-stubs/system" <<'EOF'
case "$1" in
    layout) : > "${STUB_CLOCK}"; sleep 5 ;;
    post-upgrade) trap ': > "${STUB_CLOCK}"' TERM; while :; do sleep 0.1; done ;;
esac
EOF
cat > "${work}/clock-stubs/assets" <<'EOF'
command setsid bash -c 'sleep 0.3; : > "${STUB_CLOCK}"; sleep 1.5' 2> /dev/null &
printf 'done\n'
EOF
SECONDS=0
status="$(
    # The collector calls it, through export -f, which ShellCheck does not see.
    # shellcheck disable=SC2317
    read() {
        if [[ "$*" == '-r uptime _' && -e "${STUB_CLOCK}" ]]; then
            rm -f -- "${STUB_CLOCK}"
            return 1
        fi
        # The caller's arguments, -r among them.
        # shellcheck disable=SC2162
        builtin read "$@"
    }
    export -f read
    export STUB_CLOCK="${work}/clock-fails"
    stubs="${work}/clock-stubs" collect "${clock}" ATR_WEB_TIMEOUT_POST_UPGRADE=1 ATR_WEB_TIMEOUT_KILL_AFTER=2
)"
check "a clock that fails while reports run exits 1" test "${status}" -eq 1
check "the reports it failed are named" \
    grep -q 'not published, each keeps its previous capture: layout post-upgrade assets$' "${work}/stderr"
check "while a command ran" \
    test "$(grep -c '/proc/uptime could not be read while .* ran; it was ended' "${work}/stderr")" -eq 2
check "while its output was saved" grep -q '/proc/uptime could not be read while the output of .* assets list' \
    "${work}/stderr"
check "the report keeps its capture" resolves_to "${clock}" layout "$(id_ago 600)"
check "no capture has a mark it did not earn" test -z "$(grep -rl TIMED_OUT_AFTER "${clock}/reports" || true)"
check "the reports after them publish" resolves_to "${clock}" audit "${NEW}"
check "and the run is not held" test "${SECONDS}" -lt 10

# --- A group the collector cannot probe is not taken for gone: kill(2) refusing the probe (EPERM, a kill function
# here) fails status, whose command exited, once the SIGKILL's wait is over, and audit after it publishes.
unprobed="${work}/unprobed"
make_root "${unprobed}"
make_capture "${unprobed}" status 600
point "${unprobed}" status 600
cp -r "${stubs}" "${work}/unprobed-stubs"
cat > "${work}/unprobed-stubs/status" <<'EOF'
printf '%s' "$$" > "${STUB_DENIED}"
printf 'status\n'
exit 4
EOF
status="$(
    # The collector calls it, through export -f, which ShellCheck does not see.
    # shellcheck disable=SC2317
    kill() {
        if [[ "$1" == -0 && -s "${STUB_DENIED}" && "${3-}" == "-$(< "${STUB_DENIED}")" ]]; then
            printf 'bash: kill: (%s) - Operation not permitted\n' "${3-}" >&2
            return 1
        fi
        builtin kill "$@"
    }
    export -f kill
    export STUB_DENIED="${work}/unprobed-group"
    stubs="${work}/unprobed-stubs" collect "${unprobed}" ATR_WEB_TIMEOUT_KILL_AFTER=1
)"
check "a group that cannot be probed fails its report" test "${status}" -eq 1
check "the probe was refused" test -s "${work}/unprobed-group"
check "the report keeps its capture" resolves_to "${unprobed}" status "$(id_ago 600)"
check "the error says the group is not gone" grep -q 'is not gone after its SIGKILL' "${work}/stderr"
check "the report after it publishes" resolves_to "${unprobed}" audit "${NEW}"

# --- A stream a process outside the group holds open: layout prints `start` and leaves a child in a session of its own
# that holds its stdout alone and would print `startlate` while later reports run; post-upgrade's child holds its
# stderr alone. Neither is published, layout keeps its capture, unchanged then and after the children's time, and the
# error names the stream. assets' child leaves the session without its streams, which holds nothing back. The readers
# that wait for those streams are left to end with them: no process is signalled by its number in the run (a kill
# function that logs each signal).
held="${work}/held"
make_root "${held}"
make_capture "${held}" layout 600
point "${held}" layout 600
cp -r "${stubs}" "${work}/held-stubs"
cat > "${work}/held-stubs/system" <<'EOF'
case "$1" in
    layout) printf 'start\n'; command setsid bash -c 'sleep 1.5; printf "startlate\n"' 2> /dev/null & exit 0 ;;
    post-upgrade) command setsid bash -c 'sleep 1.5; printf "startlate\n" >&2' > /dev/null & exit 0 ;;
esac
EOF
cat > "${work}/held-stubs/assets" <<'EOF'
command setsid sleep 2 < /dev/null > /dev/null 2>&1 &
printf 'done\n'
EOF
# The report's link and the capture it names, each entry by path, type, link text and size: not the report's
# directory, whose size on tmpfs counts the directory the refused run left, which the next run removes.
tree_of_layout() {
    find "${held}/reports/layout/current" "${held}/reports/layout/$(id_ago 600)" -printf '%p|%y|%l|%s\n' | LC_ALL=C sort
}
layout_before="$(tree_of_layout)"
SECONDS=0
status="$(
    # The collector calls it, through export -f, which ShellCheck does not see.
    # shellcheck disable=SC2317
    kill() {
        if [[ "$1" == -s ]]; then printf '%s\n' "$*" >> "${STUB_SIGNALS}"; fi
        builtin kill "$@"
    }
    export -f kill
    export STUB_SIGNALS="${work}/held-signals"
    stubs="${work}/held-stubs" collect "${held}"
)"
check "a stream held open from outside the group fails its report" test "${status}" -eq 1
check "the run does not wait for the children that hold them" test "${SECONDS}" -lt 6
check "the error names stdout" \
    grep -q 'the stdout of .* system layout .* did not end within 1 s of its process group' "${work}/stderr"
check "and stderr" \
    grep -q 'the stderr of .* system post-upgrade .* did not end within 1 s of its process group' "${work}/stderr"
check "and not the stream that ended" lacks 'the stderr of .* system layout' "${work}/stderr"
check "the reports refused are the two" \
    grep -q 'not published, each keeps its previous capture: layout post-upgrade$' "${work}/stderr"
check "the report keeps its capture" resolves_to "${held}" layout "$(id_ago 600)"
check "and its tree is as it was" test "$(tree_of_layout)" = "${layout_before}"
check "a child that left the session without the streams holds nothing back" resolves_to "${held}" assets "${NEW}"
check "the groups were signalled" grep -q '^-s TERM -- -[0-9]' "${work}/held-signals"
check "and no process by its number" test -z "$(grep -E '^-s [A-Z]+ -- [0-9]' "${work}/held-signals" || true)"
sleep 1.6
check "the children's late output reaches no published capture" test "$(tree_of_layout)" = "${layout_before}" \
    -a -z "$(grep -rl --exclude-dir='.partial-*' startlate "${held}/reports" || true)"

# --- The bound on a stream, 1 MiB: a stream at the bound is captured and a byte more fails the report, on stdout
# (layout, assets) and on stderr (status, post-upgrade).
check "a stream is bounded at 1 MiB" test "${MAX_STREAM_BYTES}" -eq $((1024 * 1024))
bounded="${work}/bounded"
make_root "${bounded}"
cp -r "${stubs}" "${work}/bounded-stubs"
cat > "${work}/bounded-stubs/system" <<EOF
case "\$1" in
    layout) head -c ${MAX_STREAM_BYTES} /dev/zero; exit 0 ;;
    post-upgrade) head -c $((MAX_STREAM_BYTES + 1)) /dev/zero >&2; exit 0 ;;
esac
EOF
printf 'head -c %s /dev/zero\n' $((MAX_STREAM_BYTES + 1)) > "${work}/bounded-stubs/assets"
printf 'head -c %s /dev/zero >&2\n' "${MAX_STREAM_BYTES}" > "${work}/bounded-stubs/status"
status="$(stubs="${work}/bounded-stubs" collect "${bounded}")"
check "a stream past the bound fails its report" test "${status}" -eq 1
check "the bound's bytes of stdout are a capture" \
    test "$(stat -c '%s' "${bounded}/reports/layout/${NEW}/layout.stdout")" -eq "${MAX_STREAM_BYTES}"
check "and of stderr" \
    test "$(stat -c '%s' "${bounded}/reports/status/${NEW}/status.stderr")" -eq "${MAX_STREAM_BYTES}"
check "a byte more of stderr is named, with its report" grep -q \
    "system post-upgrade .* wrote more than ${MAX_STREAM_BYTES} bytes into .*/post-upgrade.stderr\$" "${work}/stderr"
check "and of stdout" \
    grep -q "assets list wrote more than ${MAX_STREAM_BYTES} bytes into .*/assets.stdout\$" "${work}/stderr"
check "the reports past the bound are not published" \
    grep -q 'not published, each keeps its previous capture: post-upgrade assets$' "${work}/stderr"
check "the report after them publishes" resolves_to "${bounded}" audit "${NEW}"
rm -rf -- "${bounded}"

# --- One writer: a run while another holds the lock file writes nothing; a shared lock on the snapshot root, which
# a unit that reads the snapshots can take, holds nothing back; the lock file is the run's owner's alone; and a lock
# flock cannot take for another reason is named apart (a flock function).
locked="${work}/locked"
make_root "${locked}"
exec {held_lock}>> "${locked}.lock"
flock -n "${held_lock}"
check "a run while another holds the lock exits 1" test "$(collect "${locked}")" -eq 1
check "it says so" grep -qx "atr-web-collector: another collector holds ${locked}.lock; this run writes nothing" \
    "${work}/stderr"
check "and writes nothing" test ! -e "${locked}/reports"
exec {held_lock}>&-
exec {reader_lock}< "${locked}"
flock -s -n "${reader_lock}"
check "a shared lock on the snapshot root does not stop a run" test "$(collect "${locked}")" -eq 0
exec {reader_lock}<&-
check "the lock file is 0600" test "$(stat -c '%a' "${locked}.lock")" = 600
status="$(
    # The collector calls it, through export -f, which ShellCheck does not see.
    # shellcheck disable=SC2317
    flock() { return 74; }
    export -f flock
    collect "${locked}" ATR_WEB_NOW=$((NOW + 1))
)"
check "a lock flock cannot take for another reason exits 1" test "${status}" -eq 1
check "naming flock's exit" \
    grep -qx "atr-web-collector: flock could not take ${locked}.lock (exit 74); this run writes nothing" "${work}/stderr"

# --- A start outside atr-web-collector.service, as `sudo .../atr-web-collector.sh` would be, stops the run before
# anything is written and names the unit's start. The suite runs outside the unit, as this user or as root, so without
# ATR_WEB_ROOT, which lifts the check, a run here is one; the lock it would take is a scratch one.
status=0
(cd "${stubs}" && env -u ATR_WEB_ROOT ATR_WEB_LOCK="${work}/outside.lock" ATR_WEB_ADMIN="${BASH}" ATR_WEB_CLI="${BASH}" \
    ATR_WEB_NOW="${NOW}" bash "${COLLECTOR}") 2> "${work}/stderr" || status=$?
check "a start outside the collector's unit exits 2" test "${status}" -eq 2
check "naming the unit's start" test "$(cat "${work}/stderr")" = \
    'atr-web-collector: runs as root in atr-web-collector.service alone; start a collection with: sudo systemctl start atr-web-collector.service'
check "before it takes the lock" test ! -e "${work}/outside.lock"

# --- A host without setsid stops the run before anything is written: its 127 would pass for each report's command.
unlaunched="${work}/unlaunched"
make_root "${unlaunched}"
status=0
(cd "${stubs}" && env PATH=/nonexistent ATR_WEB_ROOT="${unlaunched}" ATR_WEB_LOCK="${unlaunched}.lock" \
    ATR_WEB_ADMIN="${BASH}" ATR_WEB_CLI="${BASH}" ATR_WEB_NOW="${NOW}" "${BASH}" "${COLLECTOR}") \
    2> "${work}/stderr" || status=$?
check "a host without setsid stops the run with exit 2" test "${status}" -eq 2
check "naming it, before anything is written" \
    test "$(cat "${work}/stderr")" = 'atr-web-collector: setsid is not found' -a ! -e "${unlaunched}/reports"

# --- A capture that cannot be written: layout's command removes the directory it writes into. layout keeps its
# previous capture, the other reports publish, and the run exits 1 naming layout.
failing="${work}/failing"
make_root "${failing}"
make_capture "${failing}" layout 600
point "${failing}" layout 600
cp -r "${stubs}" "${work}/failing-stubs"
cat > "${work}/failing-stubs/system" <<'EOF'
case "$1" in
    layout) rm -rf -- "${ATR_WEB_ROOT}"/reports/layout/.partial-* ;;
    post-upgrade) exit 0 ;;
esac
EOF
status=0
(cd "${work}/failing-stubs" && ATR_WEB_ROOT="${failing}" ATR_WEB_LOCK="${failing}.lock" ATR_WEB_ADMIN="${BASH}" ATR_WEB_CLI="${BASH}" \
    ATR_WEB_NOW="${NOW}" bash "${COLLECTOR}") 2> "${work}/stderr" || status=$?
check "the collector exits 1 when a capture cannot be written" test "${status}" -eq 1
check "the report keeps its previous capture" resolves_to "${failing}" layout "$(id_ago 600)"
check "the report after it is published" resolves_to "${failing}" post-upgrade "${NEW}"
check "and so is the last" resolves_to "${failing}" audit "${NEW}"
check "the error names the report" grep -q 'not published, each keeps its previous capture: layout$' "${work}/stderr"

# --- A listing of a report's captures that fails, with nothing or after part of it, stops that report before it
# publishes: a capture newer than current, which a stopped run left, would otherwise sort below the new current and
# pass as published. find is a function the collector inherits, failing the first listing of layout's captures.
for mode in empty partial; do
    unlisted="${work}/unlisted-${mode}"
    make_root "${unlisted}"
    make_capture "${unlisted}" layout 600
    point "${unlisted}" layout 600
    make_capture "${unlisted}" layout 300
    status="$(
        # The collector calls it, through export -f, which ShellCheck does not see.
        # shellcheck disable=SC2317
        find() {
            if [[ "$1" == "${FAIL_DIR}" && " $* " == *" -regextype "* && ! -e "${FAIL_MARK}" ]]; then
                : > "${FAIL_MARK}"
                if [[ "${FAIL_MODE}" == partial ]]; then printf '%s\n' "${FAIL_FIRST}"; fi
                return 1
            fi
            command find "$@"
        }
        export -f find
        export FAIL_DIR="${unlisted}/reports/layout" FAIL_MARK="${work}/listed-${mode}" FAIL_MODE="${mode}"
        FAIL_FIRST="$(id_ago 600)"
        export FAIL_FIRST
        collect "${unlisted}"
    )"
    check "a listing that fails (${mode}) exits 1" test "${status}" -eq 1
    check "the listing failed once (${mode})" test -e "${work}/listed-${mode}"
    check "layout keeps its current (${mode})" resolves_to "${unlisted}" layout "$(id_ago 600)"
    check "the capture newer than current stays where it was, unpublished (${mode})" kept "${unlisted}" layout 300
    check "the next report publishes (${mode})" resolves_to "${unlisted}" post-upgrade "${NEW}"
    check "the error names layout (${mode})" \
        grep -q 'not published, each keeps its previous capture: layout$' "${work}/stderr"
done

# --- A link where a directory belongs is refused before anything is written through it, and so is a current of
# another form than the one the reader accepts.
elsewhere="${work}/elsewhere"
mkdir -p "${elsewhere}/reports-target" "${elsewhere}/layout-target"
: > "${elsewhere}/reports-target/sentinel"
: > "${elsewhere}/layout-target/sentinel"
linked="${work}/linked"
make_root "${linked}"
ln -s "${elsewhere}/reports-target" "${linked}/reports"
check "a reports/ that is a link stops the run with exit 1" test "$(collect "${linked}")" -eq 1
check "the error names it" grep -q 'reports is not a directory$' "${work}/stderr"
check "and nothing is written where it links" test "$(ls -A "${elsewhere}/reports-target")" = sentinel

# --- Each form of tests/packaging/report-forms.sh, five reports to a run: the collector publishes over the collected
# and uncollected ones, and refuses each damaged one, naming it and what to do, and leaves its tree as it was, while
# the reports beside it publish.
# shellcheck source=tests/packaging/report-forms.sh disable=SC1091
source "${here}/report-forms.sh"
# tree_of <root> <report>: each entry of the report's tree and of what its form keeps elsewhere, by path, type, link
# text and size; NUL-separated, so a link text that ends in a line feed compares whole.
tree_of() {
    { find "$1/reports/$2" "$1/elsewhere/$2" -printf '%p|%y|%l|%s\0' 2> /dev/null || true; } | LC_ALL=C sort -z
}
mapfile -t forms < <(printf '%s\n' "${!REPORT_FORMS[@]}" | LC_ALL=C sort)
check "every form is a case" test "${#forms[@]}" -eq 23
batch=0
for ((first = 0; first < ${#forms[@]}; first += ${#REPORTS[@]})); do
    batch=$((batch + 1))
    tree="${work}/forms-${batch}"
    make_root "${tree}"
    refused=()
    for ((index = 0; index < ${#REPORTS[@]} && first + index < ${#forms[@]}; index++)); do
        form="${forms[first + index]}" report="${REPORTS[index]}"
        make_report_form "${tree}" "${report}" "${form}"
        tree_of "${tree}" "${report}" > "${work}/tree-${form}"
        if [[ "${REPORT_FORMS[${form}]}" == damaged ]]; then refused+=("${report}"); fi
    done
    status="$(collect "${tree}")"
    check "forms ${batch}: the run exits 1 where it refuses a form, else 0" test "${status}" -eq $((${#refused[@]} > 0))
    check "forms ${batch}: it names the reports it refuses" test "$(sed -n \
        's/^atr-web-collector: not published, each keeps its previous capture: //p' "${work}/stderr")" = "${refused[*]}"
    for ((index = 0; index < ${#REPORTS[@]} && first + index < ${#forms[@]}; index++)); do
        form="${forms[first + index]}" report="${REPORTS[index]}" dir="${tree}/reports/${REPORTS[index]}"
        if [[ "${REPORT_FORMS[${form}]}" == damaged ]]; then
            check "${form}: refused, and its tree left as it was" \
                cmp -s "${work}/tree-${form}" <(tree_of "${tree}" "${report}")
            check "${form}: the error names the report and the move" \
                grep -q "^atr-web-collector: ${dir} .*; move it aside to keep its captures" "${work}/stderr"
        else
            check "${form}: published" resolves_to "${tree}" "${report}" "${NEW}"
        fi
        case "${form}" in
            partial-only)
                check "${form}: the stopped run's directory is removed" test ! -e "${dir}/.partial-${FORM_NEWER}"
                ;;
            newer-than-current)
                check "${form}: the capture never published is removed" test ! -e "${dir}/${FORM_NEWER}"
                check "${form}: the one current named stays" test -d "${dir}/${FORM_OLDER}"
                ;;
            stale-swap-link)
                check "${form}: no .current.tmp is left" test ! -e "${dir}/.current.tmp" -a ! -L "${dir}/.current.tmp"
                ;;
            unrelated-dot-entries)
                check "${form}: the stopped run's directories are removed" \
                    test ! -e "${dir}/.partial-${FORM_NEWER}" -a ! -e "${dir}/.pruned-${FORM_NEWEST}"
                check "${form}: a directory the collector never names stays" test -d "${dir}/.partial-backup"
                check "${form}: and a file" test -f "${dir}/.pruned-notes"
                check "${form}: and a link of a stopped run's name" test -L "${dir}/.partial-${FORM_NEWEST}"
                ;;
        esac
    done
done

# --- A timestamp that cannot be formatted fails the report before its capture is written, and a prune that fails
# after the swap leaves the report published and says so apart.
dated="${work}/dated"
make_root "${dated}"
make_capture "${dated}" layout 600
point "${dated}" layout 600
status="$(
    # The collector calls it, through export -f, which ShellCheck does not see.
    # shellcheck disable=SC2317
    date() {
        if [[ "$*" == *'%Y-%m-%dT'* ]]; then return 1; fi
        command date "$@"
    }
    export -f date
    collect "${dated}"
)"
check "a timestamp that cannot be formatted exits 1" test "${status}" -eq 1
check "the report keeps its capture" resolves_to "${dated}" layout "$(id_ago 600)"
check "no report is published without its times" test "$(find "${dated}/reports" -name current | wc -l)" -eq 1
check "and nothing is left half written" test -z "$(leftovers "${dated}")"
unprunable="${work}/unprunable"
make_root "${unprunable}"
for age in 5400 7200 10800 14400; do make_capture "${unprunable}" layout "${age}"; done
point "${unprunable}" layout 5400
status="$(
    # The collector calls it, through export -f, which ShellCheck does not see.
    # shellcheck disable=SC2317
    mv() {
        if [[ "${!#}" == */.pruned-* ]]; then
            printf 'mv: refused\n' >&2
            return 1
        fi
        command mv "$@"
    }
    export -f mv
    collect "${unprunable}"
)"
check "a prune that fails exits 1" test "${status}" -eq 1
check "and the report it followed stays published" resolves_to "${unprunable}" layout "${NEW}"
check "the error says it was published and not pruned" \
    grep -q 'published, but its earlier captures were not pruned: layout$' "${work}/stderr"
check "and not that it was not published" lacks 'not published' "${work}/stderr"
check "the captures the prune would remove are still there" kept "${unprunable}" layout 14400

# --- A second run in the same second, or under a clock set back: no capture replaces or precedes current.
again="${work}/again"
make_root "${again}"
check "a first run with an empty timeout variable takes the default" \
    test "$(collect "${again}" ATR_WEB_TIMEOUT_LAYOUT=)" -eq 0
check "a second run in the same second exits 1" test "$(collect "${again}")" -eq 1
check "it says the capture is not newer than current" grep -q "layout: the capture ${NEW} is not newer than current" \
    "${work}/stderr"
for report in "${REPORTS[@]}"; do
    check "${report}: current is the first run's capture" resolves_to "${again}" "${report}" "${NEW}"
done
check "and nothing is left beside it" test -z "$(leftovers "${again}")"

# --- A timeout outside its form stops the run before any report.
for value in abc 0 1.5 100000 ' 5'; do
    form="${work}/form"
    make_root "${form}"
    check "ATR_WEB_TIMEOUT_AUDIT='${value}' exits 2" test "$(collect "${form}" ATR_WEB_TIMEOUT_AUDIT="${value}")" -eq 2
    check "naming the variable, before any report runs" \
        test "$(cat "${work}/stderr")" = 'atr-web-collector: ATR_WEB_TIMEOUT_AUDIT is not a whole number of seconds from 1 to 99999' \
        -a ! -e "${form}/reports"
    rm -rf -- "${form}"
done
check "ATR_WEB_TIMEOUT_KILL_AFTER is read too" test "$(collect "${work}/absent" ATR_WEB_TIMEOUT_KILL_AFTER=0)" -eq 2

# --- The shipped timeouts: each report's, the version's, for each of the six commands the kill-after time, the time
# its group has to be gone after its SIGKILL and the time its streams have to end after that, and a minute for the
# writes fit the unit's TimeoutStartSec, which is shorter than the timer's interval.
eval "$(sed -n '/^declare -rA DEFAULT_TIMEOUTS=($/,/^)$/p' "${COLLECTOR}")"
eval "$(grep -E '^readonly (POST_KILL_WAIT_SECONDS|OUTPUT_CLOSE_WAIT_SECONDS)=[0-9]+$' "${COLLECTOR}")"
check "every report has a shipped timeout" test "${#DEFAULT_TIMEOUTS[@]}" -eq 7
version_limit="${DEFAULT_TIMEOUTS[version]}" kill_after="${DEFAULT_TIMEOUTS[kill-after]}"
budget=$((version_limit + 6 * (kill_after + POST_KILL_WAIT_SECONDS + OUTPUT_CLOSE_WAIT_SECONDS) + 60))
for report in "${REPORTS[@]}"; do
    report_limit="${DEFAULT_TIMEOUTS[${report}]}"
    budget=$((budget + report_limit))
done
# seconds_of <file> <key>: a systemd time span of the forms the units use (600, 600s, 10min), in seconds.
seconds_of() {
    local value
    value="$(sed -n "s/^$2=//p" "$1")"
    case "${value}" in
        *min) printf '%s\n' $((${value%min} * 60)) ;;
        *s) printf '%s\n' "${value%s}" ;;
        *) printf '%s\n' "${value}" ;;
    esac
}
start_limit="$(seconds_of "${UNIT}" TimeoutStartSec)"
check "the shipped timeouts fit TimeoutStartSec (${budget} of ${start_limit} s)" test "${budget}" -le "${start_limit}"
check "TimeoutStartSec is shorter than the timer's interval" \
    test "${start_limit}" -lt "$(seconds_of "${TIMER}" OnUnitActiveSec)"

# --- A version command that hangs is ended at its timeout, and every report still publishes; one that exits and leaves
# a child in its group is not waited for past the end of its group, and its line is kept; one whose child leaves the
# session holding its output gives no line, and the reports publish; one that writes past the bound on stderr gives no
# line either. ATR_WEB_ADMIN and ATR_WEB_CLI name a stub script,
# and a setsid function the collector inherits runs it through bash: for the collector's `setsid -- <command>` it
# execs `setsid -- bash <command>`, in the process the collector supervises.
cat > "${work}/admin" <<EOF
case "\$1" in
    --version)
        if [[ -n "\${STUB_VERSION_CHILD:-}" ]]; then
            ( trap '' TERM; sleep 30 ) &
            printf 'admin 1\n'
            exit 0
        fi
        if [[ -n "\${STUB_VERSION_STDERR:-}" ]]; then
            head -c $((MAX_STREAM_BYTES + 1)) /dev/zero >&2
            printf 'OVER\n'
            exit 0
        fi
        if [[ -n "\${STUB_VERSION_DETACHED:-}" ]]; then
            command setsid sleep 10 &
            printf 'admin 1\n'
            exit 0
        fi
        sleep 30
        ;;
    *) cd "${stubs}" && exec "${BASH}" "\$@" ;;
esac
EOF
# version_run <root> [VAR=value...]: collect, with the stub as both ATR commands, run through bash.
version_run() {
    (
        # The collector calls it, through export -f, which ShellCheck does not see. exec runs the program setsid, not
        # this function.
        # shellcheck disable=SC2317
        setsid() {
            [[ "$1" != -- ]] || shift
            exec setsid -- "${BASH}" "$@"
        }
        export -f setsid
        collect "$@" ATR_WEB_ADMIN="${work}/admin" ATR_WEB_CLI="${work}/admin"
    )
}
hang="${work}/hang"
make_root "${hang}"
SECONDS=0
check "a run whose version command hangs exits 0" \
    test "$(version_run "${hang}" ATR_WEB_TIMEOUT_VERSION=1 ATR_WEB_TIMEOUT_KILL_AFTER=1)" -eq 0
check "the version command is ended at its timeout" test "${SECONDS}" -lt 10
check "meta then has an empty version" grep -qx 'AI_TOOLS_VERSION=' "${hang}/reports/layout/${NEW}/meta"
check "and every report is published" test "$(find "${hang}/reports" -name current | wc -l)" -eq 5
check "the reports ran through the stub" grep -qx "${work}/admin system layout --check --all --format tsv" \
    "${hang}/reports/layout/${NEW}/layout.cmd"
child="${work}/child"
make_root "${child}"
SECONDS=0
check "a run whose version command leaves a child exits 0" test "$(version_run "${child}" STUB_VERSION_CHILD=1 \
    ATR_WEB_TIMEOUT_VERSION=5 ATR_WEB_TIMEOUT_KILL_AFTER=1)" -eq 0
check "the child is ended with its group, and not waited for" test "${SECONDS}" -lt 10
check "the version line it printed is kept" grep -qx 'AI_TOOLS_VERSION=admin 1' "${child}/reports/layout/${NEW}/meta"
detached="${work}/detached-version"
make_root "${detached}"
SECONDS=0
check "a run whose version command leaves a child outside its session exits 0" \
    test "$(version_run "${detached}" STUB_VERSION_DETACHED=1 ATR_WEB_TIMEOUT_KILL_AFTER=1)" -eq 0
check "the child is not waited for" test "${SECONDS}" -lt 6
check "the line is not taken from output still held open" \
    grep -qx 'AI_TOOLS_VERSION=' "${detached}/reports/layout/${NEW}/meta"
check "and the journal says why" grep -q 'the stdout of .*admin --version did not end' "${work}/stderr"
loud="${work}/loud-version"
make_root "${loud}"
check "a run whose version command writes past the bound on stderr exits 0" \
    test "$(version_run "${loud}" STUB_VERSION_STDERR=1)" -eq 0
check "the line it printed is not taken" grep -qx 'AI_TOOLS_VERSION=' "${loud}/reports/layout/${NEW}/meta"
check "and the journal names the stream" grep -q "admin --version wrote more than ${MAX_STREAM_BYTES} bytes into .*/version.stderr\$" \
    "${work}/stderr"

# --- The unit's RestrictSUIDSGID=yes refuses a chmod whose mode carries the set-group-ID bit, also one that only keeps
# the bit a directory has. A chmod function, which the collector inherits, stands in for that filter. On a snapshot
# root as tmpfiles makes it, with no ACL, the directories take their mode from the setgid root and the umask, and the
# collector has to finish two runs without such a call.
if command -v setfacl > /dev/null; then
    strict="${work}/strict"
    mkdir "${strict}"
    setfacl -b -k "${strict}"
    chgrp "${group}" "${strict}"
    chmod 2750 "${strict}"
    strict_run() {
        (
            # The collector calls it, through export -f, which ShellCheck does not see.
            # shellcheck disable=SC2317
            chmod() {
                local arg
                for arg in "$@"; do
                    case "${arg}" in
                        [2467][0-7][0-7][0-7] | 0[2467][0-7][0-7][0-7])
                            printf 'chmod: mode %s: Operation not permitted\n' "${arg}" >&2
                            return 1
                            ;;
                    esac
                    if [[ -d "${arg}" && -g "${arg}" ]]; then
                        printf 'chmod: %s keeps its set-group-ID bit: Operation not permitted\n' "${arg}" >&2
                        return 1
                    fi
                done
                command chmod "$@"
            }
            export -f chmod
            collect "${strict}" "$@"
        )
    }
    check "the first run under RestrictSUIDSGID exits 0" test "$(strict_run)" -eq 0
    check "a second run, with the report directories in place, exits 0" \
        test "$(strict_run ATR_WEB_NOW=$((NOW + 1)))" -eq 0
    check "its directories are 2750" test -z "$(find "${strict}/reports" -type d ! -perm 2750 -print -quit)"
    check "its files are 0640" test -z "$(find "${strict}/reports" -type f ! -perm 0640 -print -quit)"
    check "both runs published" test "$(find "${strict}/reports" -mindepth 2 -maxdepth 2 -type d | wc -l)" -eq 10
else
    printf 'skip  the runs under RestrictSUIDSGID: need setfacl for a root without an ACL\n'
fi

if ((failures > 0)); then
    printf '%d check(s) failed\n' "${failures}" >&2
    exit 1
fi
printf 'all checks passed\n'
