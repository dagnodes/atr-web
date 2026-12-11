#!/usr/bin/env bash
# SPDX-License-Identifier: MIT
# Checks packaging/'s systemd files with systemd's own tools, inside a scratch root that holds the host's unit
# directory and executable stubs at each ExecStart path: `systemd-analyze verify` over the units, beside a broken unit
# it has to reject; `systemd-sysusers --dry-run` over sysusers.d; `systemd-tmpfiles --create` over tmpfiles.d, whose
# modes it then reads back, with their owner when run as root. Changes nothing outside the scratch root.
#
#   tests/packaging/units.sh
set -euo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
readonly PACKAGING="${here}/../../packaging"
readonly UNITS=(atr-webui-snapshot.service atr-webui-snapshot.timer atr-webui.socket atr-webui.service)
root="$(mktemp -d)"
readonly root
trap 'rm -rf -- "${root}"' EXIT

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

mkdir -p "${root}/etc/systemd/system" "${root}/usr/lib/systemd" "${root}/etc/sysusers.d" "${root}/etc/tmpfiles.d"
cp -a /usr/lib/systemd/system "${root}/usr/lib/systemd/"
# EL's dracut units are symbolic links into /usr/lib/dracut, which the scratch root does not hold, so verify reports
# each one it cannot open. A link whose host target is a regular file outside the unit directory becomes a copy of
# that file, whether the link is absolute or relative. Aliases within the directory and masks (/dev/null) stay links.
readonly HOST_UNITS=/usr/lib/systemd/system
while IFS= read -r -d '' link; do
    target="$(realpath -e -- "${HOST_UNITS}/${link##*/}" 2> /dev/null)" || continue
    if [[ -f "${target}" && "${target}" != "${HOST_UNITS}/"* ]]; then
        cp --remove-destination -- "${target}" "${link}"
    fi
done < <(find "${root}${HOST_UNITS}" -maxdepth 1 -type l -print0)
for unit in "${UNITS[@]}"; do
    cp "${PACKAGING}/${unit}" "${root}/etc/systemd/system/"
done
# Stubs where the units' ExecStart lines point, since verify requires an executable there.
for path in /usr/local/libexec/atr-webui/atr-webui-snapshot.sh /usr/bin/dotnet; do
    install -D -m 755 /bin/true "${root}${path}"
done

# verify_clean <unit...>: verify exits 0 and prints nothing.
verify_clean() {
    local output status=0
    output="$(systemd-analyze verify --root="${root}" "$@" 2>&1)" || status=$?
    if ((status != 0)) || [[ -n "${output}" ]]; then
        printf '%s\n' "${output}" >&2
        return 1
    fi
}

# The output is read whole before grep: `grep -q` in a pipe exits at the first match, and the SIGPIPE it leaves
# systemd-sysusers fails the pipeline under pipefail.
sysusers_creates_account() {
    local output
    output="$(systemd-sysusers --dry-run --root="${root}" 2>&1)" || return 1
    grep -q "Creating user 'atr-webui'" <<< "${output}"
}

printf '[Service]\nType=oneshot\nExecStart=/usr/local/bin/absent\nProtectSystem=sometimes\n' \
    > "${root}/etc/systemd/system/broken.service"
if verify_clean broken.service 2> /dev/null; then
    printf 'FAIL  control: verify accepted a broken unit, so its verdict on the real units means nothing\n'
    failures=$((failures + 1))
else
    printf 'ok    control: verify rejects a broken unit\n'
fi
check "systemd-analyze verify accepts ${UNITS[*]}" verify_clean "${UNITS[@]}"

# exposure_within <unit> <ceiling>: `systemd-analyze security` rates the unit at or below the ceiling, on its 0-100
# scale (exposure 1.2 is 12). A unit change that drops a sandboxing setting raises the rating past its ceiling.
exposure_within() {
    systemd-analyze security --offline=yes --root="${root}" --threshold="$2" "$1" > /dev/null 2>&1
}

readonly WEB_CEILING=8 SNAPSHOT_CEILING=80
printf '[Service]\nExecStart=/usr/bin/dotnet\n' > "${root}/etc/systemd/system/unsandboxed.service"
if exposure_within unsandboxed.service "${WEB_CEILING}"; then
    printf 'FAIL  control: an unsandboxed unit rated within the ceiling, so the ceiling checks mean nothing\n'
    failures=$((failures + 1))
else
    printf 'ok    control: an unsandboxed unit rates above the ceiling\n'
fi
check "atr-webui.service exposure is at most ${WEB_CEILING}" exposure_within atr-webui.service "${WEB_CEILING}"
check "atr-webui-snapshot.service exposure is at most ${SNAPSHOT_CEILING}" \
    exposure_within atr-webui-snapshot.service "${SNAPSHOT_CEILING}"

cp "${PACKAGING}/sysusers.d/atr-webui.conf" "${root}/etc/sysusers.d/"
check "systemd-sysusers creates the atr-webui account" sysusers_creates_account

readonly TMPFILES="${root}/etc/tmpfiles.d/atr-webui.conf"
if ((EUID == 0)); then
    cp "${PACKAGING}/tmpfiles.d/atr-webui.conf" "${TMPFILES}"
    # tmpfiles resolves the group in the scratch root's own group file.
    printf 'root:x:0:\natr-webui:x:990:\n' > "${root}/etc/group"
    systemd-tmpfiles --root="${root}" --create "${TMPFILES}"
    check "/var/lib/atr-webui is 0750 root:atr-webui" \
        test "$(stat -c '%a %u:%g' "${root}/var/lib/atr-webui")" = "750 0:990"
    check "/var/lib/atr-webui/snapshots is 2750 root:atr-webui" \
        test "$(stat -c '%a %u:%g' "${root}/var/lib/atr-webui/snapshots")" = "2750 0:990"
else
    # Only root can give a directory to root:atr-webui. Without it the copy's owner and group become "-", the invoking
    # user's, and the modes are checked alone.
    awk '$1 == "d" { $4 = "-"; $5 = "-" } { print }' "${PACKAGING}/tmpfiles.d/atr-webui.conf" > "${TMPFILES}"
    systemd-tmpfiles --root="${root}" --create "${TMPFILES}"
    check "/var/lib/atr-webui is 0750" test "$(stat -c '%a' "${root}/var/lib/atr-webui")" = "750"
    check "/var/lib/atr-webui/snapshots is 2750" test "$(stat -c '%a' "${root}/var/lib/atr-webui/snapshots")" = "2750"
    printf 'skip  owner check (root:atr-webui) of the scratch directories: expected without root; sudo ./verify.sh packaging runs it\n'
fi

if ((failures > 0)); then
    printf '%d check(s) failed\n' "${failures}" >&2
    exit 1
fi
printf 'all checks passed\n'
