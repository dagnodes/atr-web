#!/usr/bin/env bash
# SPDX-License-Identifier: MIT
# Saves one run of ATR's reports for ATR Web, as root under atr-webui-snapshot.service (no controlling tty, as
# ai-tools-records(5), A BACKEND CONSUMER, requires). A run is the layout Records/SnapshotReader.cs reads: `current`
# linking to `runs/<id>`, and in the run `meta` plus `<report>.cmd`, `.stdout`, `.stderr` and `.exit`.
#
#   atr-webui-snapshot.sh
#
# Each report's command runs with stdin from /dev/null; its stdout, stderr and exit status are saved as data, so an
# exit of 4 or 5 (findings, unreadable) is a successful run. `meta` is written last, through a rename, and only then is
# `current` swapped to the run with a rename, so a reader never sees a run without `meta` or a missing `current`.
# The script exits non-zero, leaving `current` on the previous run, when it cannot create or write the run.
#
# Prune: the newest KEEP_RUNS runs stay, and so does every run younger than KEEP_SECONDS, so a reader that resolved
# `current` before a swap can finish reading the run it chose. A run without `meta` is pruned by the same rule.
#
# Test hooks (environment): ATR_WEBUI_ADMIN and ATR_WEBUI_CLI replace the ATR commands, ATR_WEBUI_ROOT the snapshot
# root, ATR_WEBUI_NOW (seconds since the epoch) the clock the prune reads.
set -euo pipefail
umask 027

readonly ADMIN="${ATR_WEBUI_ADMIN:-/usr/local/libexec/ai-tools/ai-tools-admin}"
readonly CLI="${ATR_WEBUI_CLI:-/usr/local/bin/ai-tools}"
readonly ROOT="${ATR_WEBUI_ROOT:-/var/lib/atr-webui/snapshots}"
readonly COLLECTOR_VERSION=1
readonly KEEP_RUNS=3
readonly KEEP_SECONDS=3600

utc_now() { date -u +"$1"; }

# Modes are set, not left to the umask: under a default ACL on the snapshot root a new file takes its mode from the
# ACL and the umask is not applied. The umask above still holds a file between its creation and its chmod.
readonly DIR_MODE=2750 FILE_MODE=0640

# ensure_dir_mode <dir>: gives the directory DIR_MODE where it has another mode, and leaves one that has it alone.
# A directory made under the setgid snapshot root with the umask above has it already. The check is what lets
# the script run in atr-webui-snapshot.service: RestrictSUIDSGID=yes refuses a chmod that carries the set-group-ID
# bit, also one that only keeps the bit a directory has, so an unconditional chmod ends every run with EPERM.
ensure_dir_mode() {
    [[ "$(stat -c '%a' -- "$1")" == "${DIR_MODE}" ]] || chmod "${DIR_MODE}" -- "$1"
}

# new_file <path>: an empty file of FILE_MODE, which a later redirection into it keeps.
new_file() {
    : > "$1"
    chmod "${FILE_MODE}" -- "$1"
}

# collect <run> <report> <argv...>: run the command and save .cmd, .stdout, .stderr and .exit.
collect() {
    local run="$1" report="$2" status=0 suffix
    shift 2
    for suffix in cmd stdout stderr exit; do
        new_file "${run}/${report}.${suffix}"
    done
    printf '%s\n' "$*" > "${run}/${report}.cmd"
    "$@" < /dev/null > "${run}/${report}.stdout" 2> "${run}/${report}.stderr" || status=$?
    printf '%s\n' "${status}" > "${run}/${report}.exit"
}

# version_line: the first line of `ai-tools-admin --version`, printable ASCII alone, or empty when it fails.
version_line() {
    local line
    line="$("${ADMIN}" --version < /dev/null 2> /dev/null | head -n 1)" || line=""
    printf '%s' "${line}" | LC_ALL=C tr -cd '\040-\176'
}

# run_epoch <run-id>: seconds since the epoch of a yyyyMMddTHHmmssZ run id.
run_epoch() {
    local id="$1"
    date -u -d "${id:0:4}-${id:4:2}-${id:6:2}T${id:9:2}:${id:11:2}:${id:13:2}Z" +%s
}

prune() {
    local now="$1" current="$2" index=0 id
    local -a ids=()
    # Run ids sort by time as strings; newest first.
    mapfile -t ids < <(find "${ROOT}/runs" -mindepth 1 -maxdepth 1 -type d -regextype posix-extended \
        -regex '.*/[0-9]{8}T[0-9]{6}Z' -printf '%f\n' | LC_ALL=C sort -r)
    for id in "${ids[@]}"; do
        index=$((index + 1))
        if ((index <= KEEP_RUNS)) || [[ "${id}" == "${current}" ]]; then
            continue
        fi
        if ((now - $(run_epoch "${id}") >= KEEP_SECONDS)); then
            rm -rf -- "${ROOT:?}/runs/${id}"
        fi
    done
}

main() {
    local id started run
    id="$(utc_now '%Y%m%dT%H%M%SZ')"
    started="$(utc_now '%Y-%m-%dT%H:%M:%SZ')"
    mkdir -p "${ROOT}/runs"
    ensure_dir_mode "${ROOT}/runs"
    run="${ROOT}/runs/${id}"
    # No -p: a second run in the same second fails here instead of writing into the first.
    mkdir "${run}"
    ensure_dir_mode "${run}"

    collect "${run}" layout "${ADMIN}" system layout --check --all --format tsv
    collect "${run}" post-upgrade "${ADMIN}" system post-upgrade --check --all --format tsv
    collect "${run}" assets "${ADMIN}" assets list
    collect "${run}" status "${ADMIN}" status
    collect "${run}" audit "${CLI}" audit

    new_file "${run}/.meta.tmp"
    printf 'STARTED_AT=%s\nFINISHED_AT=%s\nAI_TOOLS_VERSION=%s\nCOLLECTOR_VERSION=%s\n' \
        "${started}" "$(utc_now '%Y-%m-%dT%H:%M:%SZ')" "$(version_line)" "${COLLECTOR_VERSION}" > "${run}/.meta.tmp"
    mv -f -- "${run}/.meta.tmp" "${run}/meta"

    ln -sfn "runs/${id}" "${ROOT}/.current.tmp"
    mv -T -- "${ROOT}/.current.tmp" "${ROOT}/current"

    prune "${ATR_WEBUI_NOW:-$(date -u +%s)}" "${id}"
}

main "$@"
