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
# It runs as root inside atr-web-collector.service alone: started otherwise, as `sudo .../atr-web-collector.sh` would,
# it would run outside the unit's sandbox, in the caller's SELinux domain and environment, so it stops with exit 2
# before it writes anything and names `sudo systemctl start atr-web-collector.service`. The test suites, which run it
# outside the unit, set ATR_WEB_ROOT, and with it the check does not apply. It guards against a mistake, not against
# root.
#
# The reports run one at a time, each command with stdin from /dev/null, in a session and process group of its own,
# under a timeout of its own. Its stdout, stderr and exit status are saved as data: an exit of 4 or 5 (findings,
# unreadable) and a failed command are captures like any other. A command still running at its timeout is sent
# SIGTERM, and what it leaves in its process group gets SIGTERM once it is gone; what is left of the group the
# kill-after time after the timeout gets SIGKILL. The capture is published with the status the command ended with
# (143 after SIGTERM, 137 after SIGKILL) and TIMED_OUT_AFTER=<seconds> in its `meta`, a mark this script writes only
# when it sent the command that SIGTERM. Whatever a command leaves running in its group when it exits by itself is
# ended the same way. The deadlines are measured on /proc/uptime, which a change of the wall clock does not move;
# a command whose clock cannot be read is ended with SIGKILL and its report keeps its previous capture. A process is
# signalled by its number only while bash's table holds its job, so a number the kernel has given to another process
# is not signalled; the readers below are never signalled.
#
# The command writes into two FIFOs, and readers of this script's own write the capture's stdout and stderr from
# them, each up to MAX_STREAM_BYTES. A capture is published only once the command's group is gone and both streams
# reached their end at those readers, so no process writes to a published capture, whatever its group or session:
# a stream that has not ended OUTPUT_CLOSE_WAIT_SECONDS after the group is gone (a process outside the group holds it
# open, as one possibility), or one longer than MAX_STREAM_BYTES, fails the report. The ATR version is read once per
# run, bounded the same way, and written to the `meta` of every capture of the run.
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
# inspection, and the next run starts the report again. The single writer is a lock: the run holds flock(2) on
# LOCK_FILE, in a directory of root's alone outside the snapshot tree (tmpfiles.d), which no unit that reads the
# snapshots can open and so hold; a second run stops without writing while another holds it. install.sh and the move
# of the install guide, "A report the collector refuses", take the same lock.
#
# Prune, per report, after the swap: `current` and the newest MIN_RETAINED_CAPTURES captures stay, and a replaced
# capture stays until REPLACEMENT_GRACE_SECONDS after the start of the capture that replaced it, so a reader that
# resolved `current` before the swap, or pages through a capture it was given, can finish. A pruned capture leaves the
# id's form by a rename to `.pruned-<id>` before its files are deleted.
#
# A report whose capture cannot be written, renamed or swapped is not published: it keeps its previous capture, the
# captures the run published before it stay, and the next report runs. A report published whose prune fails stays
# published. Either exits 1 at the end, naming the reports. A start outside the unit (above), a timeout outside its
# form, a missing setsid(1) or flock(1), or an unreadable /proc/uptime stops the script with exit 2 before it writes
# anything.
#
# Timeouts (environment, whole seconds from 1 to 99999; the guide "Configuration" has the rule they follow beside
# the unit's TimeoutStartSec): ATR_WEB_TIMEOUT_LAYOUT, ATR_WEB_TIMEOUT_POST_UPGRADE, ATR_WEB_TIMEOUT_ASSETS,
# ATR_WEB_TIMEOUT_STATUS, ATR_WEB_TIMEOUT_AUDIT, ATR_WEB_TIMEOUT_VERSION, and ATR_WEB_TIMEOUT_KILL_AFTER, the seconds
# from SIGTERM to SIGKILL. DEFAULT_TIMEOUTS has the values that apply without them.
#
# Test hooks (environment): ATR_WEB_ADMIN and ATR_WEB_CLI replace the ATR commands, ATR_WEB_ROOT the snapshot root (and
# lifts the check that the script runs in its unit), ATR_WEB_LOCK the lock file, ATR_WEB_NOW (seconds since the epoch)
# the clock that names a capture, dates its `meta` and drives the prune.
set -euo pipefail
# A background job of a shell without job control is not a group leader, so setsid(1) does not fork and $! is the
# command's process, whose id becomes its group's.
set +m
umask 027

readonly ADMIN="${ATR_WEB_ADMIN:-/usr/local/libexec/ai-tools/ai-tools-admin}"
readonly CLI="${ATR_WEB_CLI:-/usr/local/bin/ai-tools}"
readonly ROOT="${ATR_WEB_ROOT:-/var/lib/atr-web/snapshots}"
readonly LOCK_FILE="${ATR_WEB_LOCK:-/run/atr-web/collector.lock}"
readonly COLLECTOR_VERSION=2
readonly MIN_RETAINED_CAPTURES=3
readonly REPLACEMENT_GRACE_SECONDS=3600
# After its SIGKILL a command and its group have this long to be gone before the capture is given up.
readonly POST_KILL_WAIT_SECONDS=1
# Once its group is gone, a command's streams have this long to reach their end at this script's readers.
readonly OUTPUT_CLOSE_WAIT_SECONDS=1
# The most a capture holds of a command's stdout, and of its stderr. The largest capture of a report held about 55 KiB
# on an EL10 test host (2026-12-18), so 1 MiB a stream is some twenty times a real output. The margin is wide on
# purpose: a report whose stream passes the bound keeps its previous capture, which a page shows as a reading that
# turns stale, with the cause in the journal alone. The backend holds both streams of a report in memory and writes
# both into one JSON answer, where a control character takes six bytes, so the bound is also what one answer can cost.
# It is a constant, not a setting: the backend holds the same number (SnapshotReader.MaxStreamBytes) and does not
# read a stream past it, whatever saved the capture.
readonly MAX_STREAM_BYTES=$((1024 * 1024))
# The shipped timeouts, in seconds. With the waits after each SIGKILL and after each group and a minute for the
# writes they fit TimeoutStartSec of the shipped atr-web-collector.service, which tests/packaging/collector.sh checks.
declare -rA DEFAULT_TIMEOUTS=(
    [layout]=90 [post-upgrade]=120 [assets]=60 [status]=60 [audit]=120 [version]=10 [kill-after]=10
)

# Modes are set, not left to the umask: under a default ACL on the snapshot root a new file takes its mode from the
# ACL and the umask is not applied. The umask above still holds a file between its creation and its chmod.
readonly DIR_MODE=2750 FILE_MODE=0640

declare -A timeout_seconds_by_key=()
atr_version=""
unpublished_reports=()
prune_failed_reports=()
# The descriptor of the lock, and the run's private directory (the FIFOs, the version's output).
lock_fd=""
run_dir=""
# Set by the functions that read them, each in the subshell of one report.
capture_ids=()
current_capture_id=""
command_exit_code=0
timed_out_after_seconds=""
monotonic_centiseconds=0

# read_timeouts: timeout_seconds_by_key[<key>] for each key of DEFAULT_TIMEOUTS, from ATR_WEB_TIMEOUT_<KEY> where it is
# set and not empty. Exits 2, naming the variable, for a value that is not a whole number of seconds from 1 to 99999.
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
        timeout_seconds_by_key["${key}"]="${value}"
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

# check_invocation: exits 2 before anything is written unless the script runs as root in atr-web-collector.service,
# whose name /proc/self/cgroup ends with (cgroup v2, and v1's systemd hierarchy). With ATR_WEB_ROOT set (the test
# suites) it returns at once.
check_invocation() {
    local line
    [[ -z "${ATR_WEB_ROOT:-}" ]] || return 0
    if ((EUID == 0)) && [[ -r /proc/self/cgroup ]]; then
        while IFS= read -r line; do
            [[ "${line}" =~ ^[0-9]+:[^:]*:(/.*)?/atr-web-collector[.]service$ ]] && return 0
        done < /proc/self/cgroup
    fi
    printf 'atr-web-collector: runs as root in atr-web-collector.service alone; start a collection with: sudo systemctl start atr-web-collector.service\n' >&2
    exit 2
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

# remove_interrupted_captures <dir>: removes what a stopped run left and no reader was given: the `.partial-<id>` and
# `.pruned-<id>` directories, and the capture newer than `current`. It fails first, removing nothing, for a report
# that is not a state a stopped run leaves: captures without `current` (the history of a report whose link was
# removed, or a first capture stopped between its two renames), more than one capture newer than `current`, or
# a `.current.tmp` that is not a link.
remove_interrupted_captures() {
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

# is_running_job <pid>: true while the background job of that process has not ended, by bash's own table. bash reaps
# a child that exits when its SIGCHLD arrives and the job leaves the table then, so a number the kernel has since
# given to another process is not taken for the job's.
is_running_job() {
    local job_pid
    for job_pid in $(jobs -pr); do
        [[ "${job_pid}" == "$1" ]] && return 0
    done
    return 1
}

# is_process_group_gone <pgid>: true once kill(2) finds no process in the group. A failure for another reason, a member
# this script may not signal, is not taken for the group's absence.
is_process_group_gone() {
    local message
    message="$(
        LC_ALL=C
        kill -0 -- "-$1" 2>&1
    )" && return 1
    [[ "${message}" == *'No such process' ]]
}

# is_gone <pid | -pgid>: true for a job that has ended, or a process group with no member left.
is_gone() {
    if [[ "$1" == -* ]]; then
        is_process_group_gone "${1#-}"
    elif is_running_job "$1"; then
        return 1
    fi
}

# wait_until <deadline> <pid | -pgid>...: 0 once each job (pid) or process group (-pgid) is gone, 1 when one is still
# there at the deadline (read_monotonic_time's hundredths of a second), 2 when the clock cannot be read.
wait_until() {
    local deadline="$1" target
    shift
    for target in "$@"; do
        until is_gone "${target}"; do
            read_monotonic_time || return 2
            ((monotonic_centiseconds < deadline)) || return 1
            sleep 0.1
        done
    done
}

# signal_job <pid> <signal>: sends the signal to the command's process alone, while its job has not ended. True when
# it was sent.
signal_job() {
    is_running_job "$1" && kill -s "$2" -- "$1" 2> /dev/null
}

# kill_command <pid>: SIGKILL to what is left of the command: its process group, and its process while its job has not
# ended (setsid may not have made the group yet).
kill_command() {
    kill -s KILL -- "-$1" 2> /dev/null || true
    signal_job "$1" KILL || true
}

# give_up_on_clock <pid> <argv...>: the clock failed while the command ran: SIGKILL to what is left of it, and
# a failure.
give_up_on_clock() {
    kill_command "$1"
    printf 'atr-web-collector: /proc/uptime could not be read while %s ran; it was ended, and its capture given up\n' \
        "${*:2}" >&2
    return 1
}

# wait_for_exit_or_kill <pid> <argv...>: once the command had its SIGTERM or exited, gives it the kill-after time: what
# it left in its group gets SIGTERM once its process is gone, within the same time. Then SIGKILL to what is left, and
# POST_KILL_WAIT_SECONDS for it to go. Fails when something is still there then, or the clock cannot be read.
wait_for_exit_or_kill() {
    local deadline status=0
    read_monotonic_time || give_up_on_clock "$@" || return 1
    deadline=$((monotonic_centiseconds + ${timeout_seconds_by_key[kill-after]} * 100))
    wait_until "${deadline}" "$1" || status=$?
    if ((status == 0)); then
        kill -s TERM -- "-$1" 2> /dev/null || true
        wait_until "${deadline}" "-$1" || status=$?
    fi
    case "${status}" in
        0) return 0 ;;
        2) give_up_on_clock "$@" || return 1 ;;
    esac
    kill_command "$1"
    read_monotonic_time || give_up_on_clock "$@" || return 1
    status=0
    wait_until $((monotonic_centiseconds + POST_KILL_WAIT_SECONDS * 100)) "$1" "-$1" || status=$?
    case "${status}" in
        0) return 0 ;;
        2) give_up_on_clock "$@" || return 1 ;;
    esac
    printf 'atr-web-collector: the process group of %s is not gone after its SIGKILL\n' "${*:2}" >&2
    return 1
}

# run_command_with_timeout <seconds> <stdout path> <stderr path> <argv...>: runs the command, stdin from /dev/null, in
# a session and process group of its own (setsid), its streams through FIFOs into the two paths. At <seconds> its
# process gets SIGTERM, and timed_out_after_seconds is set where that SIGTERM was sent; what it left in its group gets
# SIGTERM once its process is gone (wait_for_exit_or_kill). Returns once the command and its group are gone and both
# streams ended, with command_exit_code the command's exit status (128 + the signal that ended it). Fails when the
# group outlives its SIGKILL, the clock cannot be read, a stream does not end within OUTPUT_CLOSE_WAIT_SECONDS of the
# group or holds more than MAX_STREAM_BYTES, or a reader fails. The readers are never signalled: one that does not
# end is left to end with the writer that holds its stream, or with the unit. Every step is checked, as the function
# also runs where errexit does not apply.
run_command_with_timeout() {
    local seconds="$1" stdout_path="$2" stderr_path="$3" deadline status=0 command_pid stdout_reader_pid
    local stderr_reader_pid stream reader path size
    local stdout_fifo="${run_dir}/${BASHPID}.stdout" stderr_fifo="${run_dir}/${BASHPID}.stderr"
    shift 3
    timed_out_after_seconds=""
    command_exit_code=0
    if ! read_monotonic_time; then
        printf 'atr-web-collector: /proc/uptime could not be read; %s did not run\n' "$*" >&2
        return 1
    fi
    deadline=$((monotonic_centiseconds + seconds * 100))
    mkfifo -m 0600 -- "${stdout_fifo}" "${stderr_fifo}" || return 1
    head -c "$((MAX_STREAM_BYTES + 1))" < "${stdout_fifo}" > "${stdout_path}" {lock_fd}<&- &
    stdout_reader_pid=$!
    head -c "$((MAX_STREAM_BYTES + 1))" < "${stderr_fifo}" > "${stderr_path}" {lock_fd}<&- &
    stderr_reader_pid=$!
    setsid -- "$@" < /dev/null > "${stdout_fifo}" 2> "${stderr_fifo}" {lock_fd}<&- &
    command_pid=$!

    wait_until "${deadline}" "${command_pid}" || status=$?
    case "${status}" in
        1)
            if signal_job "${command_pid}" TERM; then
                timed_out_after_seconds="${seconds}"
            fi
            ;;
        2) give_up_on_clock "${command_pid}" "$@" || return 1 ;;
    esac
    wait_for_exit_or_kill "${command_pid}" "$@" || return 1

    status=0
    if read_monotonic_time; then
        wait_until $((monotonic_centiseconds + OUTPUT_CLOSE_WAIT_SECONDS * 100)) "${stdout_reader_pid}" \
            "${stderr_reader_pid}" || status=$?
    else
        status=2
    fi
    if ((status == 2)); then
        printf 'atr-web-collector: /proc/uptime could not be read while the output of %s was saved\n' "$*" >&2
        return 1
    fi
    if ((status == 1)); then
        for stream in stdout stderr; do
            reader="${stream}_reader_pid"
            if is_running_job "${!reader}"; then
                printf 'atr-web-collector: the %s of %s did not end within %s s of its process group; a process outside the group may hold it open\n' \
                    "${stream}" "$*" "${OUTPUT_CLOSE_WAIT_SECONDS}" >&2
            fi
        done
        return 1
    fi
    if ! wait "${stdout_reader_pid}" || ! wait "${stderr_reader_pid}"; then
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
    wait "${command_pid}" || command_exit_code=$?
}

# read_version_line: the first line of `ai-tools-admin --version`, at most 256 characters and printable ASCII alone,
# bounded as a report is, its stderr into a file of the run's so that its size is checked too; empty when the command
# fails, outlasts its timeout or leaves its group or its output behind.
read_version_line() {
    local output="${run_dir}/version" line=""
    if run_command_with_timeout "${timeout_seconds_by_key[version]}" "${output}" "${run_dir}/version.stderr" \
        "${ADMIN}" --version && [[ -z "${timed_out_after_seconds}" && "${command_exit_code}" -eq 0 ]]; then
        IFS= read -r -n 256 line < "${output}" || true
    fi
    printf '%s' "${line}" | LC_ALL=C tr -cd '\040-\176'
}

# publish_report_capture <report> <argv...>: runs the report's command into a new capture and publishes it. Every
# failure ends it under the errexit of collect_and_prune_report's subshell, before the swap or at it, so the report
# keeps its previous capture.
publish_report_capture() {
    local report="$1" report_dir="${ROOT}/reports/$1" timeout_seconds="${timeout_seconds_by_key[$1]}" id staging_dir
    local started_unix_seconds finished_unix_seconds started_at finished_at suffix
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
    remove_interrupted_captures "${report_dir}"

    started_unix_seconds="$(get_unix_time_seconds)"
    id="$(format_utc_time "${started_unix_seconds}" '%Y%m%dT%H%M%SZ')"
    started_at="$(format_utc_time "${started_unix_seconds}" '%Y-%m-%dT%H:%M:%SZ')"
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
    finished_unix_seconds="$(get_unix_time_seconds)"
    finished_at="$(format_utc_time "${finished_unix_seconds}" '%Y-%m-%dT%H:%M:%SZ')"
    printf '%s\n' "${command_exit_code}" > "${staging_dir}/${report}.exit"

    new_file "${staging_dir}/.meta.tmp"
    {
        printf 'STARTED_AT=%s\nFINISHED_AT=%s\nAI_TOOLS_VERSION=%s\nCOLLECTOR_VERSION=%s\n' \
            "${started_at}" "${finished_at}" "${atr_version}" "${COLLECTOR_VERSION}"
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

# collect_and_prune_report <report> <argv...>: publish_report_capture, then prune_expired_captures once it published,
# each in a subshell under errexit, so a failure ends that step of that report and the run goes on to the next report.
# The report is added to unpublished_reports when it was not published, to prune_failed_reports when it was and its
# prune failed. It is called as a statement of its own: in a condition or a list, bash ignores errexit inside the
# subshells too.
collect_and_prune_report() {
    local status
    set +e
    (
        set -e
        publish_report_capture "$@"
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
    local lock_status
    check_invocation
    read_timeouts
    check_requirements
    if ! is_real_directory "${ROOT}"; then
        printf 'atr-web-collector: the snapshot root %s is not a directory\n' "${ROOT}" >&2
        exit 1
    fi
    # The lock file is root's alone, 0600, in /run/atr-web (tmpfiles.d, 0700); one the script makes, or finds with
    # another mode, is given that mode. Neither the commands nor the readers inherit the descriptor
    # (run_command_with_timeout), so none of them holds the lock past the run. flock -E tells a lock another collector
    # holds from a failure.
    if ! exec {lock_fd}>> "${LOCK_FILE}"; then
        printf 'atr-web-collector: the lock %s cannot be opened; this run writes nothing\n' "${LOCK_FILE}" >&2
        exit 1
    fi
    [[ "$(stat -c '%a' -- "${LOCK_FILE}")" == 600 ]] || chmod 0600 -- "${LOCK_FILE}"
    lock_status=0
    flock -n -E 75 "${lock_fd}" || lock_status=$?
    if ((lock_status == 75)); then
        printf 'atr-web-collector: another collector holds %s; this run writes nothing\n' "${LOCK_FILE}" >&2
        exit 1
    elif ((lock_status != 0)); then
        printf 'atr-web-collector: flock could not take %s (exit %s); this run writes nothing\n' "${LOCK_FILE}" \
            "${lock_status}" >&2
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
    atr_version="$(read_version_line)"

    collect_and_prune_report layout "${ADMIN}" system layout --check --all --format tsv
    collect_and_prune_report post-upgrade "${ADMIN}" system post-upgrade --check --all --format tsv
    collect_and_prune_report assets "${ADMIN}" assets list
    collect_and_prune_report status "${ADMIN}" status
    collect_and_prune_report audit "${CLI}" audit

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
