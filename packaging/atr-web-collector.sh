#!/usr/bin/env bash
# SPDX-License-Identifier: MIT
# Saves a capture of each of ATR's reports for ATR Web, as root under atr-web-collector.service (no controlling tty, as
# ai-tools-records(5), A BACKEND CONSUMER, requires), in the layout Records/SnapshotReader.cs reads:
#
#   reports/<report>/current -> <id>   the report's published capture; <id> is its start in UTC, yyyyMMddTHHmmssZ
#   reports/<report>/<id>/             meta, <report>.cmd, <report>.stdout, <report>.stderr, <report>.exit
#
#   atr-web-collector.sh
#
# The reports run one at a time, each command with stdin from /dev/null, in a session and process group of its own,
# under a timeout of its own. Its stdout, stderr and exit status are saved as data: an exit of 4 or 5 (findings,
# unreadable) and a failed command are captures like any other. A command still running at its timeout has its
# process group sent SIGTERM and, the kill-after time later, SIGKILL; the capture is published with the status the
# command ended with (143 after SIGTERM, 137 after SIGKILL) and TIMED_OUT_AFTER=<seconds> in its `meta`, a mark this
# script writes only when its SIGTERM reached the command while it ran. Whatever a command leaves running in its group
# when it exits is ended the same way. The deadlines are measured on /proc/uptime, which a change of the wall clock
# does not move.
#
# The command writes into two FIFOs, and readers of this script's own write the capture's stdout and stderr from
# them, each up to MAX_STREAM_BYTES. A capture is published only once the command's group is gone and both streams
# reached their end at those readers, so no process writes to a published capture, whatever its group or session:
# a process outside the group that holds a stream open, or a stream longer than MAX_STREAM_BYTES, fails the report.
# The ATR version is read once per run, bounded the same way, and written to the `meta` of every capture of the run.
#
# Publication, by directory names alone: a capture is written in `.partial-<id>`, a name outside the id's form, with
# `meta` last through a rename; `.current.tmp` is made a link to the id, the directory is renamed to `<id>`, and
# `current` is swapped to it by renaming `.current.tmp`. A reader therefore never finds a capture without `meta` under
# an id. A capture whose id sorts after `current` was renamed into place by a run that stopped before its swap and was
# never published; the next run removes it, and the `.partial-<id>` and `.pruned-<id>` directories a stopped run left,
# before it publishes, from a listing it checked whole. A run stopped between the two renames of a report's first
# capture leaves a capture without `current`, which the next run refuses as below.
#
# The script publishes over the form it writes alone. The snapshot root, reports/ and each report's directory are
# directories and not links; `current` is a link whose text is an id of a capture directory of the report;
# `.current.tmp`, where there is one, is a link; a report that holds a capture holds a `current`, and at most one
# capture newer than it. Under the single writer a report reaches none of the other states, so the script refuses
# a report in one and leaves its captures as they are: moving the report's directory aside keeps them for
# inspection, and the next run starts the report again. The single writer is a lock: the run holds flock(2) on the
# snapshot root, and a second run stops without writing while another holds it.
#
# Prune, per report, after the swap: `current` and the newest MIN_RETAINED_CAPTURES captures stay, and a replaced
# capture stays until REPLACEMENT_GRACE_SECONDS after the start of the capture that replaced it, so a reader that
# resolved `current` before the swap, or pages through a capture it was given, can finish. A pruned capture leaves the
# id's form by a rename to `.pruned-<id>` before its files are deleted.
#
# A report whose capture cannot be written, renamed or swapped is not published: it keeps its previous capture, the
# captures the run published before it stay, and the next report runs. A report published whose prune fails stays
# published. Either exits 1 at the end, naming the reports. A timeout outside its form, a missing setsid(1) or
# flock(1), or an unreadable /proc/uptime stops the script with exit 2 before it writes anything.
#
# Timeouts (environment, whole seconds from 1 to 99999; docs/configuration.md has the rule they follow beside the
# unit's TimeoutStartSec): ATR_WEB_TIMEOUT_LAYOUT, ATR_WEB_TIMEOUT_POST_UPGRADE, ATR_WEB_TIMEOUT_ASSETS,
# ATR_WEB_TIMEOUT_STATUS, ATR_WEB_TIMEOUT_AUDIT, ATR_WEB_TIMEOUT_VERSION, and ATR_WEB_TIMEOUT_KILL_AFTER, the seconds
# from SIGTERM to SIGKILL. DEFAULT_TIMEOUTS has the values that apply without them.
#
# Test hooks (environment): ATR_WEB_ADMIN and ATR_WEB_CLI replace the ATR commands, ATR_WEB_ROOT the snapshot root,
# ATR_WEB_NOW (seconds since the epoch) the clock that names a capture, dates its `meta` and drives the prune.
set -euo pipefail
# A background job of a shell without job control is not a group leader, so setsid(1) does not fork and $! is the
# command's process, whose id becomes its group's.
set +m
umask 027

readonly ADMIN="${ATR_WEB_ADMIN:-/usr/local/libexec/ai-tools/ai-tools-admin}"
readonly CLI="${ATR_WEB_CLI:-/usr/local/bin/ai-tools}"
readonly ROOT="${ATR_WEB_ROOT:-/var/lib/atr-web/snapshots}"
readonly COLLECTOR_VERSION=2
readonly MIN_RETAINED_CAPTURES=3
readonly REPLACEMENT_GRACE_SECONDS=3600
# After its SIGKILL a command and its group have this long to be gone before the capture is given up.
readonly POST_KILL_WAIT_SECONDS=1
# Once its group is gone, a command's streams have this long to reach their end at this script's readers.
readonly OUTPUT_CLOSE_WAIT_SECONDS=1
# The most a capture holds of a command's stdout, and of its stderr.
readonly MAX_STREAM_BYTES=$((64 * 1024 * 1024))
# The shipped timeouts, in seconds. With the waits after each SIGKILL and after each group and a minute for the
# writes they fit TimeoutStartSec of the shipped atr-web-collector.service, which tests/packaging/collector.sh checks.
declare -rA DEFAULT_TIMEOUTS=(
    [layout]=90 [post-upgrade]=120 [assets]=60 [status]=60 [audit]=120 [version]=10 [kill-after]=10
)

# Modes are set, not left to the umask: under a default ACL on the snapshot root a new file takes its mode from the
# ACL and the umask is not applied. The umask above still holds a file between its creation and its chmod.
readonly DIR_MODE=2750 FILE_MODE=0640

declare -A timeouts=()
version=""
unpublished_reports=()
prune_failed_reports=()
# The descriptor of the lock on the snapshot root, and the run's private directory (the FIFOs, the version's output).
lock_fd=""
run_dir=""
# Set by the functions that read them, each in the subshell of one report.
capture_ids=()
current_capture_id=""
command_exit_code=0
timed_out_after_seconds=""
monotonic_centiseconds=0

# read_timeouts: timeouts[<key>] for each key of DEFAULT_TIMEOUTS, from ATR_WEB_TIMEOUT_<KEY> where it is set and not
# empty. Exits 2, naming the variable, for a value that is not a whole number of seconds from 1 to 99999.
read_timeouts() {
    local key name value
    for key in "${!DEFAULT_TIMEOUTS[@]}"; do
        name="ATR_WEB_TIMEOUT_${key^^}"
        name="${name//-/_}"
        value="${!name:-${DEFAULT_TIMEOUTS[${key}]}}"
        if [[ ! "${value}" =~ ^[1-9][0-9]{0,4}$ ]]; then
            printf 'atr-web-collector: %s is not a whole number of seconds from 1 to 99999\n' "${name}" >&2
            exit 2
        fi
        timeouts["${key}"]="${value}"
    done
}

# read_monotonic_time: sets monotonic_centiseconds to the time since boot in hundredths of a second, from /proc/uptime
# (CLOCK_BOOTTIME). The deadlines are measured on it; the ids and `meta` keep UTC.
read_monotonic_time() {
    local uptime
    IFS=' ' read -r uptime _ < /proc/uptime || return 1
    [[ "${uptime}" =~ ^([0-9]+)[.]([0-9]{2})$ ]] || return 1
    monotonic_centiseconds=$((10#${BASH_REMATCH[1]} * 100 + 10#${BASH_REMATCH[2]}))
}

# check_requirements: exits 2 before anything is written where setsid(1) or flock(1) is missing, or /proc/uptime
# cannot be read. A missing setsid would otherwise be captured as each report's command not found (127), and a missing
# flock read as another collector holding the lock.
check_requirements() {
    local tool
    for tool in setsid flock; do
        if ! command -v "${tool}" > /dev/null; then
            printf 'atr-web-collector: %s is not found\n' "${tool}" >&2
            exit 2
        fi
    done
    if ! read_monotonic_time; then
        printf 'atr-web-collector: /proc/uptime cannot be read\n' >&2
        exit 2
    fi
}

# get_unix_time_seconds: ATR_WEB_NOW, or the present time, in seconds since the epoch; fails with date(1).
get_unix_time_seconds() {
    if [[ -n "${ATR_WEB_NOW:-}" ]]; then
        printf '%s\n' "${ATR_WEB_NOW}"
    else
        date -u +%s
    fi
}

# format_utc_time <seconds> <format>: the moment in UTC, in a date(1) format.
format_utc_time() { date -u -d "@$1" +"$2"; }

# capture_id_to_unix_seconds <id>: seconds since the epoch of a capture id.
capture_id_to_unix_seconds() { date -u -d "${1:0:4}-${1:4:2}-${1:6:2}T${1:9:2}:${1:11:2}:${1:13:2}Z" +%s; }

# is_newer_capture_id <id> <id>: true when the first id is the later; they compare as numbers, not by the locale.
is_newer_capture_id() { ((10#${1:0:8}${1:9:6} > 10#${2:0:8}${2:9:6})); }

# is_real_directory <path>: true for a directory that is not a symbolic link.
is_real_directory() { [[ -d "$1" && ! -L "$1" ]]; }

# ensure_dir_mode <dir>: gives the directory DIR_MODE where it has another mode, and leaves one that has it alone.
# A directory made under the setgid snapshot root with the umask above has it already. The check is what lets
# the script run in atr-web-collector.service: RestrictSUIDSGID=yes refuses a chmod that carries the set-group-ID
# bit, also one that only keeps the bit a directory has, so an unconditional chmod ends every run with EPERM.
ensure_dir_mode() {
    [[ "$(stat -c '%a' -- "$1")" == "${DIR_MODE}" ]] || chmod "${DIR_MODE}" -- "$1"
}

# new_file <path>: an empty file of FILE_MODE, which a later redirection into it keeps.
new_file() {
    : > "$1"
    chmod "${FILE_MODE}" -- "$1"
}

# refuse_report <dir> <what it holds>: fails, naming the report's directory and the move that keeps its captures.
refuse_report() {
    printf 'atr-web-collector: %s %s; move it aside to keep its captures, and the next run starts the report again\n' \
        "$1" "$2" >&2
    return 1
}

# list_capture_ids <dir>: sets capture_ids to the ids of the report's capture directories, newest first. An entry of
# that name that is not a directory, a symbolic link included, is not a capture. Fails when the directory cannot be
# listed whole: the listing is taken from a checked assignment, so a partial one never passes for all of it.
list_capture_ids() {
    local listing
    listing="$(find "$1" -mindepth 1 -maxdepth 1 -type d -regextype posix-extended -regex '.*/[0-9]{8}T[0-9]{6}Z' \
        -printf '%f\n' | LC_ALL=C sort -r)" || return 1
    capture_ids=()
    if [[ -n "${listing}" ]]; then
        mapfile -t capture_ids <<< "${listing}"
    fi
}

# read_current_capture_id <dir>: sets current_capture_id to the id `current` links to, empty where there is no
# `current`. Fails for a `current` that is not a link whose text is an id alone naming a capture directory of the
# report, the one form the reader accepts. The text is read with a character after it, since a command substitution
# drops the line feeds a text ends with.
read_current_capture_id() {
    local dir="$1" link_target candidate
    current_capture_id=""
    [[ -e "${dir}/current" || -L "${dir}/current" ]] || return 0
    if [[ -L "${dir}/current" ]]; then
        link_target="$(find "${dir}/current" -maxdepth 0 -printf '%l.')" || return 1
        if [[ "${link_target}" =~ ^([0-9]{8}T[0-9]{6}Z)[.]$ ]]; then
            candidate="${BASH_REMATCH[1]}"
            if is_real_directory "${dir}/${candidate}"; then
                current_capture_id="${candidate}"
                return 0
            fi
        fi
    fi
    refuse_report "${dir}" 'has a current that is not a link to one of its captures'
}

# remove_capture <dir> <id>: renames the capture out of the id's form, then deletes it, so a reader finds it whole or
# not at all.
remove_capture() {
    mv -T -- "$1/$2" "$1/.pruned-$2"
    rm -rf -- "$1/.pruned-$2"
}

# clean_interrupted_captures <dir>: removes what a stopped run left and no reader was given: the `.partial-<id>` and
# `.pruned-<id>` directories, and the capture newer than `current`. It fails first, removing nothing, for a report
# that is not a state a stopped run leaves: captures without `current` (the history of a report whose link was
# removed, or a first capture stopped between its two renames), more than one capture newer than `current`, or
# a `.current.tmp` that is not a link.
clean_interrupted_captures() {
    local dir="$1" id newer_ids=()
    if [[ -z "${current_capture_id}" && ${#capture_ids[@]} -gt 0 ]]; then
        refuse_report "${dir}" 'holds captures and no current'
        return 1
    fi
    if [[ -e "${dir}/.current.tmp" && ! -L "${dir}/.current.tmp" ]]; then
        refuse_report "${dir}" 'has a .current.tmp that is not a link'
        return 1
    fi
    for id in "${capture_ids[@]}"; do
        if is_newer_capture_id "${id}" "${current_capture_id}"; then
            newer_ids+=("${id}")
        fi
    done
    if ((${#newer_ids[@]} > 1)); then
        refuse_report "${dir}" 'holds more than one capture newer than current'
        return 1
    fi
    find "${dir}" -mindepth 1 -maxdepth 1 -type d -regextype posix-extended \
        -regex '.*/[.](partial|pruned)-[0-9]{8}T[0-9]{6}Z' -exec rm -rf -- {} +
    for id in "${newer_ids[@]}"; do
        remove_capture "${dir}" "${id}"
    done
}

# prune_expired_captures <dir>: removes each capture beyond the newest MIN_RETAINED_CAPTURES whose replacement started
# REPLACEMENT_GRACE_SECONDS or more ago. The captures are listed newest first, so the one before a capture in the list
# is its successor, the one that replaced it.
prune_expired_captures() {
    local dir="$1" now index=0 successor_id="" id successor_started
    read_current_capture_id "${dir}"
    list_capture_ids "${dir}"
    now="$(get_unix_time_seconds)"
    for id in "${capture_ids[@]}"; do
        index=$((index + 1))
        if [[ "${id}" != "${current_capture_id}" ]] && ((index > MIN_RETAINED_CAPTURES)); then
            successor_started="$(capture_id_to_unix_seconds "${successor_id}")"
            if ((now - successor_started >= REPLACEMENT_GRACE_SECONDS)); then
                remove_capture "${dir}" "${id}"
            fi
        fi
        successor_id="${id}"
    done
}

# is_process_gone <pid | -pgid>: true once kill(2) finds no such process, or no process in the group. A failure for
# another reason, a process this script may not signal, is not taken for its absence. bash reaps a child that exits
# when its SIGCHLD arrives, so a command that has ended is gone and not a zombie that kill(2) still finds.
is_process_gone() {
    local message
    message="$(
        LC_ALL=C
        kill -0 -- "$1" 2>&1
    )" && return 1
    [[ "${message}" == *'No such process' ]]
}

# wait_for_process_exit <seconds> <pid | -pgid>...: true once each is gone, false when one is still there at the end
# of the seconds.
wait_for_process_exit() {
    local deadline target
    read_monotonic_time || return 1
    deadline=$((monotonic_centiseconds + $1 * 100))
    shift
    for target in "$@"; do
        until is_process_gone "${target}"; do
            read_monotonic_time || return 1
            ((monotonic_centiseconds < deadline)) || return 1
            sleep 0.1
        done
    done
}

# signal_command <pid> <signal>: sends the signal to the command's process group, or to the command's process alone
# while setsid has not made the group yet. True when it reached a process.
signal_command() {
    kill -s "$2" -- "-$1" 2> /dev/null || kill -s "$2" -- "$1" 2> /dev/null
}

# terminate_process_group <pid>: once the command has had its SIGTERM, or ended, gives it and its group the kill-after
# time, then SIGKILL; fails when either is still there POST_KILL_WAIT_SECONDS after the SIGKILL.
terminate_process_group() {
    wait_for_process_exit "${timeouts[kill-after]}" "$1" "-$1" && return 0
    signal_command "$1" KILL || true
    wait_for_process_exit "${POST_KILL_WAIT_SECONDS}" "$1" "-$1" && return 0
    printf 'atr-web-collector: the process group %s is not gone after its SIGKILL\n' "$1" >&2
    return 1
}

# run_command_with_timeout <seconds> <stdout path> <stderr path> <argv...>: runs the command, stdin from /dev/null, in
# a session and process group of its own (setsid), its streams through FIFOs into the two paths. At <seconds> its
# group gets SIGTERM, and timed_out_after_seconds is set where the SIGTERM reached the command while it ran; when the
# command exits first, what it left in its group gets it. Returns once the command and its group are gone and both
# streams ended, with command_exit_code the command's exit status (128 + the signal that ended it). Fails, without
# waiting further, when the group outlives its SIGKILL, a stream is held open from outside the group or holds more than
# MAX_STREAM_BYTES, or a reader fails; every step is checked, as the function also runs where errexit does not apply.
run_command_with_timeout() {
    local seconds="$1" stdout_path="$2" stderr_path="$3" pid stdout_reader stderr_reader path size
    local stdout_fifo="${run_dir}/${BASHPID}.stdout" stderr_fifo="${run_dir}/${BASHPID}.stderr"
    shift 3
    timed_out_after_seconds=""
    command_exit_code=0
    mkfifo -m 0600 -- "${stdout_fifo}" "${stderr_fifo}" || return 1
    head -c "$((MAX_STREAM_BYTES + 1))" < "${stdout_fifo}" > "${stdout_path}" &
    stdout_reader=$!
    head -c "$((MAX_STREAM_BYTES + 1))" < "${stderr_fifo}" > "${stderr_path}" &
    stderr_reader=$!
    setsid -- "$@" < /dev/null > "${stdout_fifo}" 2> "${stderr_fifo}" {lock_fd}<&- &
    pid=$!

    if ! wait_for_process_exit "${seconds}" "${pid}" && kill -0 -- "${pid}" 2> /dev/null; then
        if signal_command "${pid}" TERM; then
            timed_out_after_seconds="${seconds}"
        fi
    else
        kill -s TERM -- "-${pid}" 2> /dev/null || true
    fi
    if ! terminate_process_group "${pid}"; then
        kill -s KILL -- "${stdout_reader}" "${stderr_reader}" 2> /dev/null || true
        return 1
    fi
    if ! wait_for_process_exit "${OUTPUT_CLOSE_WAIT_SECONDS}" "${stdout_reader}" "${stderr_reader}"; then
        kill -s KILL -- "${stdout_reader}" "${stderr_reader}" 2> /dev/null || true
        printf 'atr-web-collector: a process outside the group of %s holds its output open\n' "$*" >&2
        return 1
    fi
    if ! wait "${stdout_reader}" || ! wait "${stderr_reader}"; then
        printf 'atr-web-collector: the output of %s could not be saved\n' "$*" >&2
        return 1
    fi
    for path in "${stdout_path}" "${stderr_path}"; do
        size="$(stat -c '%s' -- "${path}")" || return 1
        if ((size > MAX_STREAM_BYTES)); then
            printf 'atr-web-collector: %s wrote more than %s bytes into %s\n' "$*" "${MAX_STREAM_BYTES}" "${path}" >&2
            return 1
        fi
    done
    rm -f -- "${stdout_fifo}" "${stderr_fifo}"
    wait "${pid}" || command_exit_code=$?
}

# read_version_line: the first line of `ai-tools-admin --version`, at most 256 characters and printable ASCII alone,
# bounded as a report is; empty when the command fails, outlasts its timeout or leaves its group or its output behind.
read_version_line() {
    local output="${run_dir}/version" line=""
    if run_command_with_timeout "${timeouts[version]}" "${output}" /dev/null "${ADMIN}" --version \
        && [[ -z "${timed_out_after_seconds}" && "${command_exit_code}" -eq 0 ]]; then
        IFS= read -r -n 256 line < "${output}" || true
    fi
    printf '%s' "${line}" | LC_ALL=C tr -cd '\040-\176'
}

# capture_report <report> <argv...>: runs the report's command into a new capture and publishes it. Every failure ends
# it under the errexit of collect_report's subshell, before the swap or at it, so the report keeps its previous capture.
capture_report() {
    local report="$1" report_dir="${ROOT}/reports/$1" timeout_seconds="${timeouts[$1]}" id staging_dir started finished
    local started_at finished_at suffix
    shift
    if [[ -e "${report_dir}" || -L "${report_dir}" ]]; then
        if ! is_real_directory "${report_dir}"; then
            refuse_report "${report_dir}" 'is a link or not a directory'
            return 1
        fi
    else
        mkdir -- "${report_dir}"
    fi
    ensure_dir_mode "${report_dir}"
    read_current_capture_id "${report_dir}"
    list_capture_ids "${report_dir}"
    clean_interrupted_captures "${report_dir}"

    started="$(get_unix_time_seconds)"
    id="$(format_utc_time "${started}" '%Y%m%dT%H%M%SZ')"
    started_at="$(format_utc_time "${started}" '%Y-%m-%dT%H:%M:%SZ')"
    # An id that is not the newest would be pruned as replaced, or replace a capture: a second run in the same second,
    # or a clock set back.
    if [[ -n "${current_capture_id}" ]] && ! is_newer_capture_id "${id}" "${current_capture_id}"; then
        printf 'atr-web-collector: %s: the capture %s is not newer than current, %s\n' "${report}" "${id}" \
            "${current_capture_id}" >&2
        return 1
    fi
    staging_dir="${report_dir}/.partial-${id}"
    mkdir -- "${staging_dir}"
    ensure_dir_mode "${staging_dir}"
    for suffix in cmd stdout stderr exit; do
        new_file "${staging_dir}/${report}.${suffix}"
    done
    printf '%s\n' "$*" > "${staging_dir}/${report}.cmd"

    run_command_with_timeout "${timeout_seconds}" "${staging_dir}/${report}.stdout" "${staging_dir}/${report}.stderr" "$@"
    finished="$(get_unix_time_seconds)"
    finished_at="$(format_utc_time "${finished}" '%Y-%m-%dT%H:%M:%SZ')"
    printf '%s\n' "${command_exit_code}" > "${staging_dir}/${report}.exit"

    new_file "${staging_dir}/.meta.tmp"
    {
        printf 'STARTED_AT=%s\nFINISHED_AT=%s\nAI_TOOLS_VERSION=%s\nCOLLECTOR_VERSION=%s\n' \
            "${started_at}" "${finished_at}" "${version}" "${COLLECTOR_VERSION}"
        if [[ -n "${timed_out_after_seconds}" ]]; then
            printf 'TIMED_OUT_AFTER=%s\n' "${timed_out_after_seconds}"
        fi
    } > "${staging_dir}/.meta.tmp"
    mv -f -- "${staging_dir}/.meta.tmp" "${staging_dir}/meta"

    # mv -T would replace an empty directory of the same name: a capture is never replaced.
    if [[ -e "${report_dir}/${id}" || -L "${report_dir}/${id}" ]]; then
        printf 'atr-web-collector: %s: %s exists\n' "${report}" "${id}" >&2
        return 1
    fi
    # The link is made first, so the two renames that publish follow each other. -T replaces a link a stopped run
    # left and refuses a directory.
    ln -sfnT -- "${id}" "${report_dir}/.current.tmp"
    mv -T -- "${staging_dir}" "${report_dir}/${id}"
    mv -T -- "${report_dir}/.current.tmp" "${report_dir}/current"
}

# collect_report <report> <argv...>: capture_report, then prune_expired_captures once it published, each in
# a subshell under errexit, so a failure ends that step of that report and the run goes on to the next report. The
# report is added to unpublished_reports when it was not published, to prune_failed_reports when it was and its prune
# failed. It is called as a statement of its own: in a condition or a list, bash ignores errexit inside the subshells
# too.
collect_report() {
    local status
    set +e
    (
        set -e
        capture_report "$@"
    )
    status=$?
    set -e
    if ((status != 0)); then
        unpublished_reports+=("$1")
        return 0
    fi
    set +e
    (
        set -e
        prune_expired_captures "${ROOT}/reports/$1"
    )
    status=$?
    set -e
    ((status == 0)) || prune_failed_reports+=("$1")
}

main() {
    read_timeouts
    check_requirements
    if ! is_real_directory "${ROOT}"; then
        printf 'atr-web-collector: the snapshot root %s is not a directory\n' "${ROOT}" >&2
        exit 1
    fi
    # The lock is held on the root's open file description; the commands do not inherit the descriptor
    # (run_command_with_timeout), so none of them holds it past the run.
    exec {lock_fd}< "${ROOT}"
    if ! flock -n "${lock_fd}"; then
        printf 'atr-web-collector: another collector holds %s; this run writes nothing\n' "${ROOT}" >&2
        exit 1
    fi
    run_dir="$(mktemp -d)"
    trap 'rm -rf -- "${run_dir}"' EXIT
    if [[ -e "${ROOT}/reports" || -L "${ROOT}/reports" ]]; then
        if ! is_real_directory "${ROOT}/reports"; then
            printf 'atr-web-collector: %s/reports is not a directory\n' "${ROOT}" >&2
            exit 1
        fi
    else
        mkdir -- "${ROOT}/reports"
    fi
    ensure_dir_mode "${ROOT}/reports"
    version="$(read_version_line)"

    collect_report layout "${ADMIN}" system layout --check --all --format tsv
    collect_report post-upgrade "${ADMIN}" system post-upgrade --check --all --format tsv
    collect_report assets "${ADMIN}" assets list
    collect_report status "${ADMIN}" status
    collect_report audit "${CLI}" audit

    if ((${#unpublished_reports[@]} > 0)); then
        printf 'atr-web-collector: not published, each keeps its previous capture: %s\n' "${unpublished_reports[*]}" >&2
    fi
    if ((${#prune_failed_reports[@]} > 0)); then
        printf 'atr-web-collector: published, but its earlier captures were not pruned: %s\n' \
            "${prune_failed_reports[*]}" >&2
    fi
    if ((${#unpublished_reports[@]} + ${#prune_failed_reports[@]} > 0)); then
        exit 1
    fi
}

main "$@"
