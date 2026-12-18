#!/usr/bin/env bash
# SPDX-License-Identifier: MIT
# Dry runs of packaging/atr-web-collector.sh against stub ATR commands that print the streams of the `findings` fixture
# and exit 4, 5 and 1. Asserts per report: the saved bytes and status, `meta` with the run's version; the publication
# (written as `.partial-<id>`, renamed to `<id>`, `current` swapped, an earlier report published while a later one
# runs); the modes and the group the setgid snapshot root hands down; the prune by count and by the start of the
# capture that replaced one; the removal of what a stopped run left; a timeout published as failed, with the next
# report published after it, and the process group of a command ended before its capture is published; statuses
# a command exits with by itself that are not timeouts; a write that fails for one report while the others publish;
# a listing that fails; a link where a directory belongs and a `current` of another form; captures without
# a `current`; a failed timestamp and a failed prune; a second run in the same second refused; the timeouts' form;
# and the shipped timeouts against the unit's TimeoutStartSec and the timer.
#
# The stubs are bash scripts that the collector runs through bash: ATR_WEB_ADMIN and ATR_WEB_CLI name bash, and the
# collector runs in a directory holding a script per subcommand (`system`, `assets`, `status`, `audit`), which
# `bash system layout --check ...` opens there. The suite so executes no file it writes, and runs from a mount that
# does not execute (/tmp on the EL10 host). The chmod that RestrictSUIDSGID=yes refuses, and the failures of find,
# date and mv, are functions the collector inherits (export -f). The cases that need a stub to execute, a version
# command that hangs or leaves a child behind, print `skip` where none can.
# Runs without root; the group check then needs a supplementary group, and prints `skip` without one.
#
#   tests/packaging/collector.sh
set -euo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
readonly COLLECTOR="${here}/../../packaging/atr-web-collector.sh"
readonly UNIT="${here}/../../packaging/atr-web-collector.service"
readonly TIMER="${here}/../../packaging/atr-web-collector.timer"
readonly REPORTS=(layout post-upgrade assets status audit)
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
resolves() {
    local capture
    for capture in "$1"/[0-9]*; do
        if [[ "$1/current" -ef "${capture}" ]]; then printf '%s' "${capture##*/}"; fi
    done
}
{
    printf 'layout-current=%s\n' "$(resolves "${ATR_WEB_ROOT}/reports/layout")"
    printf 'audit-current=%s\n' "$(resolves "${ATR_WEB_ROOT}/reports/audit")"
    for partial in "${ATR_WEB_ROOT}"/reports/audit/.partial-*; do
        if [[ -e "${partial}/meta" ]]; then printf 'partial-with-meta\n'; else printf 'partial=%s\n' "${partial##*/}"; fi
    done
} > "${STUB_OBSERVED}"
printf 'ai-tools audit: the audit trail could not be read\n' >&2
exit 1
EOF

# collect <root> [VAR=value...]: one run in the stub directory, with the given environment; prints the exit status and
# keeps standard error in ${work}/stderr.
collect() {
    local root="$1" status=0
    shift
    (cd "${stubs}" && env ATR_WEB_ROOT="${root}" ATR_WEB_ADMIN="${BASH}" ATR_WEB_CLI="${BASH}" ATR_WEB_NOW="${NOW}" \
        "$@" bash "${COLLECTOR}") 2> "${work}/stderr" || status=$?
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
(cd "${work}/slow-stubs" && ATR_WEB_ROOT="${slow}" ATR_WEB_ADMIN="${BASH}" ATR_WEB_CLI="${BASH}" ATR_WEB_NOW="${NOW}" \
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
(cd "${work}/native-stubs" && ATR_WEB_ROOT="${native}" ATR_WEB_ADMIN="${BASH}" ATR_WEB_CLI="${BASH}" \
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
(cd "${work}/failing-stubs" && ATR_WEB_ROOT="${failing}" ATR_WEB_ADMIN="${BASH}" ATR_WEB_CLI="${BASH}" \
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
linked_report="${work}/linked-report"
make_root "${linked_report}"
mkdir "${linked_report}/reports"
ln -s "${elsewhere}/layout-target" "${linked_report}/reports/layout"
check "a report directory that is a link fails that report" test "$(collect "${linked_report}")" -eq 1
check "nothing is written where it links" test "$(ls -A "${elsewhere}/layout-target")" = sentinel
check "the report after it publishes" resolves_to "${linked_report}" post-upgrade "${NEW}"
forms="${work}/forms"
make_root "${forms}"
for report in layout post-upgrade assets; do make_capture "${forms}" "${report}" 600; done
ln -s "./$(id_ago 600)" "${forms}/reports/layout/current"
ln -s "${forms}/reports/post-upgrade/$(id_ago 600)" "${forms}/reports/post-upgrade/current"
printf '%s\n' "$(id_ago 600)" > "${forms}/reports/assets/current"
check "a current of another form fails its report" test "$(collect "${forms}")" -eq 1
check "./<id>, a path and a file named current are each refused" \
    grep -q 'not published, each keeps its previous capture: layout post-upgrade assets$' "${work}/stderr"
check "the link of ./<id> is left as it was" test "$(link_text "${forms}/reports/layout/current")" = "./$(id_ago 600)"
check "and the captures stay" test -d "${forms}/reports/assets/$(id_ago 600)" -a -f "${forms}/reports/assets/current"
check "the reports beside them publish" resolves_to "${forms}" status "${NEW}"

# --- Captures without a current, as a current removed by hand leaves them, and a current that names no capture: the
# report is refused and every capture stays, for the operator to inspect or move aside.
unlinked="${work}/unlinked"
make_root "${unlinked}"
make_capture "${unlinked}" layout 600
make_capture "${unlinked}" layout 1200
make_capture "${unlinked}" post-upgrade 600
make_capture "${unlinked}" assets 600
ln -s "$(id_ago 300)" "${unlinked}/reports/assets/current"
check "captures without a current fail their report" test "$(collect "${unlinked}")" -eq 1
check "the error says so and what to do" \
    grep -q "reports/layout holds captures and no current; move it aside" "${work}/stderr"
check "the reports refused are the three" \
    grep -q 'not published, each keeps its previous capture: layout post-upgrade assets$' "${work}/stderr"
check "two captures without a current stay (600)" kept "${unlinked}" layout 600
check "and both stay (1200)" kept "${unlinked}" layout 1200
check "one capture without a current stays" kept "${unlinked}" post-upgrade 600
check "no current is made for them" test ! -e "${unlinked}/reports/layout/current" -a ! -L "${unlinked}/reports/layout/current"
check "a capture beside a current that names none stays" kept "${unlinked}" assets 600
check "and the link is left as it was" test "$(link_text "${unlinked}/reports/assets/current")" = "$(id_ago 300)"
check "the reports beside them publish" resolves_to "${unlinked}" audit "${NEW}"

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

# --- The shipped timeouts: each report's, the version's, for each of the six commands the kill-after time and the time
# its group has to be gone after its SIGKILL, and a minute for the writes fit the unit's TimeoutStartSec, which is
# shorter than the timer's interval.
eval "$(sed -n '/^declare -rA DEFAULT_TIMEOUTS=($/,/^)$/p' "${COLLECTOR}")"
eval "$(grep -E '^readonly GONE_AFTER_KILL_SECONDS=[0-9]+$' "${COLLECTOR}")"
check "every report has a shipped timeout" test "${#DEFAULT_TIMEOUTS[@]}" -eq 7
version_limit="${DEFAULT_TIMEOUTS[version]}" kill_after="${DEFAULT_TIMEOUTS[kill-after]}"
budget=$((version_limit + 6 * (kill_after + GONE_AFTER_KILL_SECONDS) + 60))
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
# a child holding its output is not waited for past the end of its group. It needs a stub the collector executes,
# which a mount that does not execute refuses.
mkdir "${work}/bin"
cat > "${work}/bin/admin" <<EOF
#!/usr/bin/env bash
case "\$1" in
    --probe) exit 0 ;;
    --version)
        if [[ -n "\${STUB_VERSION_CHILD:-}" ]]; then
            ( trap '' TERM; sleep 30 ) &
            printf 'admin 1\n'
            exit 0
        fi
        sleep 30
        ;;
    *) cd "${stubs}" && exec "${BASH}" "\$@" ;;
esac
EOF
chmod 755 "${work}/bin/admin"
if "${work}/bin/admin" --probe 2> /dev/null; then
    hang="${work}/hang"
    make_root "${hang}"
    SECONDS=0
    check "a run whose version command hangs exits 0" test "$(collect "${hang}" ATR_WEB_ADMIN="${work}/bin/admin" \
        ATR_WEB_TIMEOUT_VERSION=1 ATR_WEB_TIMEOUT_KILL_AFTER=1)" -eq 0
    check "the version command is ended at its timeout" test "${SECONDS}" -lt 10
    check "meta then has an empty version" grep -qx 'AI_TOOLS_VERSION=' "${hang}/reports/layout/${NEW}/meta"
    check "and every report is published" test "$(find "${hang}/reports" -name current | wc -l)" -eq 5
    child="${work}/child"
    make_root "${child}"
    SECONDS=0
    check "a run whose version command leaves a child exits 0" test "$(collect "${child}" \
        ATR_WEB_ADMIN="${work}/bin/admin" STUB_VERSION_CHILD=1 ATR_WEB_TIMEOUT_VERSION=5 ATR_WEB_TIMEOUT_KILL_AFTER=1)" -eq 0
    check "the child is ended with its group, and not waited for" test "${SECONDS}" -lt 10
    check "the version line it printed is kept" grep -qx 'AI_TOOLS_VERSION=admin 1' "${child}/reports/layout/${NEW}/meta"
else
    printf 'skip  a version command that hangs, and one that leaves a child (a stub in %s does not execute)\n' "${work}"
fi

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
