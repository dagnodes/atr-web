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
# The reports run one at a time, each command with stdin from /dev/null and a timeout of its own. Its stdout, stderr
# and exit status are saved as data: an exit of 4 or 5 (findings, unreadable) and a failed command are captures like
# any other. A command still running at its timeout receives SIGTERM, its process group SIGKILL the kill-after time
# later, and the capture is published with the status `timeout` returned (124, or 137 after SIGKILL) and
# TIMED_OUT_AFTER=<seconds> in its `meta`. The ATR version is read once per run, under a timeout, and written to the
# `meta` of every capture of the run.
#
# Publication, by directory names alone: a capture is written in `.partial-<id>`, a name outside the id's form, with
# `meta` last through a rename; the directory is renamed to `<id>`, and `current` is swapped to it with a rename.
# A reader therefore never finds a capture without `meta` under an id. A capture whose id sorts after `current` was
# renamed into place by a run that stopped before its swap and was never published; the next run removes it, and
# the `.partial-` and `.pruned-` directories a stopped run left, before it publishes.
#
# Prune, per report, after the swap: `current` and the newest KEEP_CAPTURES captures stay, and a replaced capture stays
# until KEEP_SECONDS after the start of the capture that replaced it, so a reader that resolved `current` before the
# swap, or pages through a capture it was given, can finish. A pruned capture leaves the id's form by a rename to
# `.pruned-<id>` before its files are deleted.
#
# A report whose capture cannot be written, renamed or swapped is not published: it keeps its previous capture, the
# captures the run published before it stay, the next report runs, and the script exits 1 at the end. A timeout outside
# its form stops the script with exit 2 before any report runs.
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
readonly KEEP_CAPTURES=3
readonly KEEP_SECONDS=3600
# The shipped timeouts, in seconds. With a minute for the writes they fit TimeoutStartSec of the shipped
# atr-web-collector.service, which tests/packaging/collector.sh checks.
declare -rA DEFAULT_TIMEOUTS=(
    [layout]=90 [post-upgrade]=120 [assets]=60 [status]=60 [audit]=120 [version]=10 [kill-after]=10
)

# Modes are set, not left to the umask: under a default ACL on the snapshot root a new file takes its mode from the
# ACL and the umask is not applied. The umask above still holds a file between its creation and its chmod.
readonly DIR_MODE=2750 FILE_MODE=0640

declare -A limit=()
version=""
failed=()

# read_timeouts: limit[<key>] for each key of DEFAULT_TIMEOUTS, from ATR_WEB_TIMEOUT_<KEY> where it is set and not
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
        limit["${key}"]="${value}"
    done
}

# epoch_now: ATR_WEB_NOW, or the present time, in seconds since the epoch.
epoch_now() { printf '%s\n' "${ATR_WEB_NOW:-$(date -u +%s)}"; }

# utc <epoch> <format>: the moment in UTC, in a date(1) format.
utc() { date -u -d "@$1" +"$2"; }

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

# newer <id> <id>: true when the first id is the later; the ids compare as numbers, not by the locale's collation.
newer() { ((10#${1:0:8}${1:9:6} > 10#${2:0:8}${2:9:6})); }

# id_epoch <id>: seconds since the epoch of an id.
id_epoch() { date -u -d "${1:0:4}-${1:4:2}-${1:6:2}T${1:9:2}:${1:11:2}:${1:13:2}Z" +%s; }

# captures <dir>: the ids of the report's capture directories, newest first. An entry of that name that is not
# a directory, a symbolic link included, is not a capture.
captures() {
    find "$1" -mindepth 1 -maxdepth 1 -type d -regextype posix-extended -regex '.*/[0-9]{8}T[0-9]{6}Z' -printf '%f\n' \
        | LC_ALL=C sort -r
}

# current_id <dir>: the id of the capture `current` resolves to, and nothing where there is no `current`. Fails for
# a `current` that resolves to no capture directory of the report (dangling, or naming another directory): the run
# does not publish over a link it cannot place among the captures.
current_id() {
    local dir="$1" id
    [[ -e "${dir}/current" || -L "${dir}/current" ]] || return 0
    if [[ -L "${dir}/current" ]]; then
        while IFS= read -r id; do
            if [[ "${dir}/current" -ef "${dir}/${id}" ]]; then
                printf '%s\n' "${id}"
                return 0
            fi
        done < <(captures "${dir}")
    fi
    printf 'atr-web-collector: %s/current does not link to a capture of its report\n' "${dir}" >&2
    return 1
}

# retire <dir> <id>: renames the capture out of the id's form, then deletes it, so a reader finds it whole or not at
# all.
retire() {
    mv -T -- "$1/$2" "$1/.pruned-$2"
    rm -rf -- "$1/.pruned-$2"
}

# drop_unpublished <dir> <current>: removes what was never published: the `.partial-` and `.pruned-` directories of
# a stopped run, and each capture newer than <current>, which a stopped run renamed into place before its swap (each
# capture, where there is no `current`).
drop_unpublished() {
    local dir="$1" current="$2" id
    find "${dir}" -mindepth 1 -maxdepth 1 \( -name '.partial-*' -o -name '.pruned-*' \) -exec rm -rf -- {} +
    while IFS= read -r id; do
        if [[ -z "${current}" ]] || newer "${id}" "${current}"; then
            retire "${dir}" "${id}"
        fi
    done < <(captures "${dir}")
}

# prune <dir> <current> <now>: retires each capture beyond the newest KEEP_CAPTURES whose replacement started
# KEEP_SECONDS or more before <now>. The captures are listed newest first, so the one before a capture in the list is
# the one that replaced it.
prune() {
    local dir="$1" current="$2" now="$3" index=0 replaced_by="" id started
    while IFS= read -r id; do
        index=$((index + 1))
        if [[ "${id}" != "${current}" ]] && ((index > KEEP_CAPTURES)); then
            started="$(id_epoch "${replaced_by}")"
            if ((now - started >= KEEP_SECONDS)); then
                retire "${dir}" "${id}"
            fi
        fi
        replaced_by="${id}"
    done < <(captures "${dir}")
}

# version_line: the first line of `ai-tools-admin --version`, printable ASCII alone; empty when the command fails or
# outlasts its timeout.
version_line() {
    local output
    output="$(timeout --kill-after="${limit[kill-after]}" "${limit[version]}" "${ADMIN}" --version \
        < /dev/null 2> /dev/null)" || output=""
    printf '%s' "${output%%$'\n'*}" | LC_ALL=C tr -cd '\040-\176'
}

# capture <report> <argv...>: runs the report's command into a new capture, publishes it and prunes the report. Every
# failure ends it under the errexit of attempt's subshell.
capture() {
    local report="$1" dir="${ROOT}/reports/$1" seconds="${limit[$1]}" current id work started finished before
    local status=0 timed_out="" suffix
    shift
    [[ -d "${dir}" ]] || mkdir -- "${dir}"
    ensure_dir_mode "${dir}"
    current="$(current_id "${dir}")"
    drop_unpublished "${dir}" "${current}"

    started="$(epoch_now)"
    id="$(utc "${started}" '%Y%m%dT%H%M%SZ')"
    # An id that is not the newest would be pruned as replaced, or replace a capture: a second run in the same second,
    # or a clock set back.
    if [[ -n "${current}" ]] && ! newer "${id}" "${current}"; then
        printf 'atr-web-collector: %s: the capture %s is not newer than current, %s\n' "${report}" "${id}" "${current}" >&2
        return 1
    fi
    work="${dir}/.partial-${id}"
    mkdir -- "${work}"
    ensure_dir_mode "${work}"
    for suffix in cmd stdout stderr exit; do
        new_file "${work}/${report}.${suffix}"
    done
    printf '%s\n' "$*" > "${work}/${report}.cmd"

    # timeout's status alone does not tell a timeout from a command that exits 124 or dies of SIGKILL; the time it
    # took does. Both readings of SECONDS are whole seconds, so a timeout has taken at least the limit.
    before="${SECONDS}"
    timeout --kill-after="${limit[kill-after]}" "${seconds}" "$@" \
        < /dev/null > "${work}/${report}.stdout" 2> "${work}/${report}.stderr" || status=$?
    if ((status == 124 || status == 137)) && ((SECONDS - before >= seconds)); then
        timed_out="${seconds}"
    fi
    finished="$(epoch_now)"
    printf '%s\n' "${status}" > "${work}/${report}.exit"

    new_file "${work}/.meta.tmp"
    {
        printf 'STARTED_AT=%s\nFINISHED_AT=%s\nAI_TOOLS_VERSION=%s\nCOLLECTOR_VERSION=%s\n' \
            "$(utc "${started}" '%Y-%m-%dT%H:%M:%SZ')" "$(utc "${finished}" '%Y-%m-%dT%H:%M:%SZ')" "${version}" \
            "${COLLECTOR_VERSION}"
        if [[ -n "${timed_out}" ]]; then
            printf 'TIMED_OUT_AFTER=%s\n' "${timed_out}"
        fi
    } > "${work}/.meta.tmp"
    mv -f -- "${work}/.meta.tmp" "${work}/meta"

    # mv -T would replace an empty directory of the same name: a capture is never replaced.
    if [[ -e "${dir}/${id}" || -L "${dir}/${id}" ]]; then
        printf 'atr-web-collector: %s: %s exists\n' "${report}" "${id}" >&2
        return 1
    fi
    mv -T -- "${work}" "${dir}/${id}"
    ln -sfn -- "${id}" "${dir}/.current.tmp"
    mv -T -- "${dir}/.current.tmp" "${dir}/current"

    prune "${dir}" "${id}" "$(epoch_now)"
}

# attempt <report> <argv...>: capture() in a subshell under errexit, so a failed write ends that report's capture and
# the run goes on to the next report; the report is added to `failed`. It is called as a statement of its own: in
# a condition or a list, bash ignores errexit inside the subshell too.
attempt() {
    local status
    set +e
    (
        set -e
        capture "$@"
    )
    status=$?
    set -e
    ((status == 0)) || failed+=("$1")
}

main() {
    read_timeouts
    version="$(version_line)"
    [[ -d "${ROOT}/reports" ]] || mkdir -- "${ROOT}/reports"
    ensure_dir_mode "${ROOT}/reports"

    attempt layout "${ADMIN}" system layout --check --all --format tsv
    attempt post-upgrade "${ADMIN}" system post-upgrade --check --all --format tsv
    attempt assets "${ADMIN}" assets list
    attempt status "${ADMIN}" status
    attempt audit "${CLI}" audit

    if ((${#failed[@]} > 0)); then
        printf 'atr-web-collector: not published, each keeps its previous capture: %s\n' "${failed[*]}" >&2
        exit 1
    fi
}

main "$@"
