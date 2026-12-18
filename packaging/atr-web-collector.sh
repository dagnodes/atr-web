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
# script writes only when it sent that SIGTERM. Whatever a command leaves running in its group when it exits is ended
# the same way, and a capture is published only once its group is empty, so no process of the group writes to
# a published capture. A child that leaves the group (a session of its own) is outside this; systemd ends it with the
# unit's cgroup when the run ends. The ATR version is read once per run, bounded the same way, and written to the
# `meta` of every capture of the run.
#
# Publication, by directory names alone: a capture is written in `.partial-<id>`, a name outside the id's form, with
# `meta` last through a rename; the directory is renamed to `<id>`, and `current` is swapped to it with a rename.
# A reader therefore never finds a capture without `meta` under an id. A capture whose id sorts after `current` was
# renamed into place by a run that stopped before its swap and was never published; the next run removes it, and the
# `.partial-` and `.pruned-` directories a stopped run left, before it publishes, from a listing it checked whole.
#
# The script publishes over the form it writes alone. The snapshot root, reports/ and each report's directory are
# directories and not links; `current` is a link whose text is an id of a capture directory of the report; a report
# that holds a capture holds a `current`. Under the single writer a report reaches none of the other states, so the
# script refuses a report in one and leaves its captures as they are: moving the report's directory aside keeps them
# for inspection, and the next run starts the report again.
#
# Prune, per report, after the swap: `current` and the newest MIN_RETAINED_CAPTURES captures stay, and a replaced
# capture stays until REPLACEMENT_GRACE_SECONDS after the start of the capture that replaced it, so a reader that
# resolved `current` before the swap, or pages through a capture it was given, can finish. A pruned capture leaves the
# id's form by a rename to `.pruned-<id>` before its files are deleted.
#
# A report whose capture cannot be written, renamed or swapped is not published: it keeps its previous capture, the
# captures the run published before it stay, and the next report runs. A report published whose prune fails stays
# published. Either exits 1 at the end, naming the reports. A timeout outside its form stops the script with exit 2
# before any report runs.
#
# Timeouts (environment, whole seconds from 1 to 99999; docs/configuration.md has the rule they follow beside the
# unit's TimeoutStartSec): ATR_WEB_TIMEOUT_LAYOUT, ATR_WEB_TIMEOUT_POST_UPGRADE, ATR_WEB_TIMEOUT_ASSETS,
# ATR_WEB_TIMEOUT_STATUS, ATR_WEB_TIMEOUT_AUDIT, ATR_WEB_TIMEOUT_VERSION, and ATR_WEB_TIMEOUT_KILL_AFTER, the seconds
# from SIGTERM to SIGKILL. DEFAULT_TIMEOUTS has the values that apply without them.
#
# Test hooks (environment): ATR_WEB_ADMIN and ATR_WEB_CLI replace the ATR commands, ATR_WEB_ROOT the snapshot root,
# ATR_WEB_NOW (seconds since the epoch) the clock that names a capture, dates its `meta` and drives the prune.
set -euo pipefail
umask 027

readonly ADMIN="${ATR_WEB_ADMIN:-/usr/local/libexec/ai-tools/ai-tools-admin}"
readonly CLI="${ATR_WEB_CLI:-/usr/local/bin/ai-tools}"
readonly ROOT="${ATR_WEB_ROOT:-/var/lib/atr-web/snapshots}"
readonly COLLECTOR_VERSION=2
readonly MIN_RETAINED_CAPTURES=3
readonly REPLACEMENT_GRACE_SECONDS=3600
# After its SIGKILL a process group has this long to be gone before the capture is given up.
readonly GONE_AFTER_KILL_SECONDS=1
# The shipped timeouts, in seconds. With a second after each SIGKILL and a minute for the writes they fit
# TimeoutStartSec of the shipped atr-web-collector.service, which tests/packaging/collector.sh checks.
declare -rA DEFAULT_TIMEOUTS=(
    [layout]=90 [post-upgrade]=120 [assets]=60 [status]=60 [audit]=120 [version]=10 [kill-after]=10
)

# Modes are set, not left to the umask: under a default ACL on the snapshot root a new file takes its mode from the
# ACL and the umask is not applied. The umask above still holds a file between its creation and its chmod.
readonly DIR_MODE=2750 FILE_MODE=0640

declare -A timeouts=()
version=""
failed=()
unpruned=()
# Set by the functions that read them, each in the subshell of one report.
capture_ids=()
current_capture_id=""
command_status=0
timed_out_after_seconds=""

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
# report, the one form the reader accepts.
read_current_capture_id() {
    local dir="$1" text
    current_capture_id=""
    [[ -e "${dir}/current" || -L "${dir}/current" ]] || return 0
    if [[ -L "${dir}/current" ]]; then
        text="$(find "${dir}/current" -maxdepth 0 -printf '%l')" || return 1
        if [[ "${text}" =~ ^[0-9]{8}T[0-9]{6}Z$ ]] && is_real_directory "${dir}/${text}"; then
            current_capture_id="${text}"
            return 0
        fi
    fi
    printf 'atr-web-collector: %s/current is not a link to a capture of its report; move %s aside to keep its captures, and the next run starts the report again\n' \
        "${dir}" "${dir}" >&2
    return 1
}

# remove_capture <dir> <id>: renames the capture out of the id's form, then deletes it, so a reader finds it whole or
# not at all.
remove_capture() {
    mv -T -- "$1/$2" "$1/.pruned-$2"
    rm -rf -- "$1/.pruned-$2"
}

# clean_interrupted_captures <dir>: removes what a stopped run left and no reader was given: the `.partial-` and
# `.pruned-` directories, and each capture newer than `current`. A report with captures and no `current` is not
# a state a stopped run leaves beside more than one capture, and one capture without it may be the history of
# a report whose link was removed: it fails, and nothing is removed.
clean_interrupted_captures() {
    local dir="$1" id
    if [[ -z "${current_capture_id}" && ${#capture_ids[@]} -gt 0 ]]; then
        printf 'atr-web-collector: %s holds captures and no current; move it aside to keep them, and the next run starts the report again\n' \
            "${dir}" >&2
        return 1
    fi
    find "${dir}" -mindepth 1 -maxdepth 1 \( -name '.partial-*' -o -name '.pruned-*' \) -exec rm -rf -- {} +
    for id in "${capture_ids[@]}"; do
        if is_newer_capture_id "${id}" "${current_capture_id}"; then
            remove_capture "${dir}" "${id}"
        fi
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

# wait_until_group_gone <pgid> <seconds>: true once no process of the group is left, false at the end of the time.
wait_until_group_gone() {
    local deadline=$((${EPOCHREALTIME//[!0-9]/} + $2 * 1000000))
    while kill -0 -- "-$1" 2> /dev/null; do
        ((${EPOCHREALTIME//[!0-9]/} < deadline)) || return 1
        sleep 0.1
    done
}

# end_process_group <pgid>: ends what is left of the group, SIGTERM and then SIGKILL the kill-after time later; fails
# when the group is still there GONE_AFTER_KILL_SECONDS after its SIGKILL.
end_process_group() {
    kill -0 -- "-$1" 2> /dev/null || return 0
    kill -TERM -- "-$1" 2> /dev/null || true
    wait_until_group_gone "$1" "${timeouts[kill-after]}" && return 0
    kill -KILL -- "-$1" 2> /dev/null || true
    wait_until_group_gone "$1" "${GONE_AFTER_KILL_SECONDS}" && return 0
    printf 'atr-web-collector: process group %s outlived its SIGKILL\n' "$1" >&2
    return 1
}

# run_bounded <seconds> <stdout> <stderr> <argv...>: runs the command, stdin from /dev/null, in a session and process
# group of its own (setsid), whose id is the command's: a background job of a shell without job control is not a group
# leader, so setsid does not fork. At <seconds> the group is ended (end_process_group) and
# timed_out_after_seconds set to them; when the command exits first, what it left in its group is ended the same way.
# Returns once the group is empty, with command_status the command's exit status (128 + the signal that ended it);
# fails when the group outlives its SIGKILL.
run_bounded() {
    local seconds="$1" out="$2" err="$3" pid deadline
    shift 3
    timed_out_after_seconds=""
    setsid -- "$@" < /dev/null > "${out}" 2> "${err}" &
    pid=$!
    deadline=$((${EPOCHREALTIME//[!0-9]/} + seconds * 1000000))
    while kill -0 "${pid}" 2> /dev/null; do
        if ((${EPOCHREALTIME//[!0-9]/} >= deadline)); then
            timed_out_after_seconds="${seconds}"
            break
        fi
        sleep 0.1
    done
    end_process_group "${pid}" || return 1
    command_status=0
    wait "${pid}" || command_status=$?
}

# read_version_line: the first line of `ai-tools-admin --version`, printable ASCII alone, bounded as a report is; empty
# when the command fails, outlasts its timeout or leaves its group behind. It writes to a file and not a pipe: a child
# that kept a pipe open would hold the command substitution past the timeout.
read_version_line() {
    local output line=""
    output="$(mktemp)" || return 0
    if run_bounded "${timeouts[version]}" "${output}" /dev/null "${ADMIN}" --version \
        && [[ -z "${timed_out_after_seconds}" && "${command_status}" -eq 0 ]]; then
        IFS= read -r line < "${output}" || true
    fi
    rm -f -- "${output}"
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
            printf 'atr-web-collector: %s is not a directory\n' "${report_dir}" >&2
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

    run_bounded "${timeout_seconds}" "${staging_dir}/${report}.stdout" "${staging_dir}/${report}.stderr" "$@"
    finished="$(get_unix_time_seconds)"
    finished_at="$(format_utc_time "${finished}" '%Y-%m-%dT%H:%M:%SZ')"
    printf '%s\n' "${command_status}" > "${staging_dir}/${report}.exit"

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
    mv -T -- "${staging_dir}" "${report_dir}/${id}"
    ln -sfn -- "${id}" "${report_dir}/.current.tmp"
    mv -T -- "${report_dir}/.current.tmp" "${report_dir}/current"
}

# collect_report <report> <argv...>: capture_report, then prune_expired_captures once it published, each in
# a subshell under errexit, so a failure ends that step of that report and the run goes on to the next report. The
# report is added to `failed` when it was not published, to `unpruned` when it was and its prune failed. It is called as
# a statement of its own: in a condition or a list, bash ignores errexit inside the subshells too.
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
        failed+=("$1")
        return 0
    fi
    set +e
    (
        set -e
        prune_expired_captures "${ROOT}/reports/$1"
    )
    status=$?
    set -e
    ((status == 0)) || unpruned+=("$1")
}

main() {
    read_timeouts
    if ! is_real_directory "${ROOT}"; then
        printf 'atr-web-collector: the snapshot root %s is not a directory\n' "${ROOT}" >&2
        exit 1
    fi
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

    if ((${#failed[@]} > 0)); then
        printf 'atr-web-collector: not published, each keeps its previous capture: %s\n' "${failed[*]}" >&2
    fi
    if ((${#unpruned[@]} > 0)); then
        printf 'atr-web-collector: published, but its earlier captures were not pruned: %s\n' "${unpruned[*]}" >&2
    fi
    if ((${#failed[@]} + ${#unpruned[@]} > 0)); then
        exit 1
    fi
}

main "$@"
