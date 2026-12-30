#!/usr/bin/env bash
# SPDX-License-Identifier: MIT
# Checks packaging/'s systemd files with systemd's own tools, inside a scratch root that holds the host's unit
# directory and executable stubs at each ExecStart path: `systemd-analyze verify` over the units, beside a broken unit
# it has to reject; `systemd-sysusers --dry-run` over sysusers.d; `systemd-tmpfiles --create` over tmpfiles.d, whose
# modes it then reads back, with their owner when run as root. It also reads which unit holds the group of the
# captures, atr-web-snapshots, and that no account is made a member of it; and that the directory of the log files is the
# one path the service may write, under the name the unit, its setting and tmpfiles.d all give it. Changes nothing
# outside the scratch root.
#
#   tests/packaging/units.sh
set -euo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
readonly PACKAGING="${here}/../../packaging"
readonly UNITS=(atr-web-collector.service atr-web-collector.timer atr-web-eye.socket atr-web-eye.service)
# The units that read the captures, and the group through which they do.
readonly READERS=(atr-web-eye.service)
readonly SNAPSHOT_GROUP=atr-web-snapshots
# The directory of ATR Web Eye's log files, and the group that reads them.
readonly LOG_DIR=/var/log/atr-web/eye LOG_GROUP=atr-web-logs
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
for path in /usr/local/libexec/atr-web/atr-web-collector.sh /usr/bin/dotnet; do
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
# sysusers_creates <line>: the dry run prints the line.
sysusers_creates() {
    local output
    output="$(systemd-sysusers --dry-run --root="${root}" 2>&1)" || return 1
    grep -q -- "$1" <<< "${output}"
}

# settings <file>: the file without its comments and empty lines.
settings() { grep -v -e '^#' -e '^$' -- "$1"; }

# assigned <unit> <section> <key>: the assignments of the key in that section of the unit file, each as `key=value`,
# in the file's order. A check compares the output with one line, so a second assignment fails it: an empty
# `SupplementaryGroups=` after the group's line resets the list, and the line that names the group would still be
# there to find. systemd ignores white space around the line and around the equals sign (systemd.syntax(7)), so
# the helper drops it before it compares the key: `SupplementaryGroups =` is an assignment too. An assignment is
# printed with its key because a command substitution drops an empty last line.
assigned() {
    awk -v section="[$2]" -v key="$3" '
        {
            line = $0
            gsub(/^[ \t]+|[ \t]+$/, "", line)
        }
        line ~ /^\[/ { inside = (line == section); next }
        inside {
            split_at = index(line, "=")
            if (split_at == 0) next
            name = substr(line, 1, split_at - 1)
            value = substr(line, split_at + 1)
            sub(/[ \t]+$/, "", name)
            sub(/^[ \t]+/, "", value)
            if (name == key) print name "=" value
        }' "${PACKAGING}/$1"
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
check "atr-web-eye.service exposure is at most ${WEB_CEILING}" exposure_within atr-web-eye.service "${WEB_CEILING}"
check "atr-web-collector.service exposure is at most ${SNAPSHOT_CEILING}" \
    exposure_within atr-web-collector.service "${SNAPSHOT_CEILING}"

cp "${PACKAGING}/sysusers.d/atr-web.conf" "${root}/etc/sysusers.d/"
check "systemd-sysusers creates the atr-web-eye account" sysusers_creates "Creating user 'atr-web-eye'"
check "systemd-sysusers creates the group atr-web-snapshots" sysusers_creates "Creating group '${SNAPSHOT_GROUP}'"
check "systemd-sysusers creates the group atr-web-logs" sysusers_creates "Creating group '${LOG_GROUP}'"
# The dry run does not print a membership, so the file is read: the account, the group, and no other line. An m line
# would give the account the group in every process, where the unit alone is meant to hold it.
check "sysusers.d holds the account's line and the two groups' lines, and no m line" test "$(settings \
    "${PACKAGING}/sysusers.d/atr-web.conf" | tr -s ' ' | cut -d' ' -f1,2 | tr '\n' ';')" = \
    "u atr-web-eye;g ${SNAPSHOT_GROUP};g ${LOG_GROUP};"

# The group's one grant is to read the captures, so one setting in one unit names it: SupplementaryGroups= of each
# unit that reads them. No other setting of a unit or a socket does (Group=, SocketGroup=, a path's group), and the
# reading unit keeps the account's own group as its primary one.
for unit in "${READERS[@]}"; do
    check "${unit} assigns SupplementaryGroups= once, to ${SNAPSHOT_GROUP}" \
        test "$(assigned "${unit}" Service SupplementaryGroups)" = "SupplementaryGroups=${SNAPSHOT_GROUP}"
    check "${unit} names the group in that setting alone" \
        test "$(settings "${PACKAGING}/${unit}" | grep -c -- "${SNAPSHOT_GROUP}")" = 1
    check "${unit} assigns User= once, to the app's account" \
        test "$(assigned "${unit}" Service User)" = "User=${unit%.service}"
    check "${unit} assigns Group= once, to the account's own group" \
        test "$(assigned "${unit}" Service Group)" = "Group=${unit%.service}"
done
# The checks of this file read the units UNITS lists, so a unit file added to packaging/ and not to the list would
# go unread, the check that it does not name the group among them. packaging/ holds scripts and units directly and
# no other file, so every file there that is not a script is held to the list, whatever its unit type.
check "UNITS lists every file of packaging/ that is not a script" test "$(find "${PACKAGING}" -maxdepth 1 -type f \
    ! -name '*.sh' -printf '%f\n' | LC_ALL=C sort | tr '\n' ' ')" = \
    "$(printf '%s\n' "${UNITS[@]}" | LC_ALL=C sort | tr '\n' ' ')"
for unit in "${UNITS[@]}"; do
    [[ " ${READERS[*]} " != *" ${unit} "* ]] || continue
    check "${unit} names the group in no setting" \
        test "$(settings "${PACKAGING}/${unit}" | grep -c -- "${SNAPSHOT_GROUP}")" = 0
done
# The service writes in one directory. The unit names it as the setting the backend reads and as the path the sandbox
# leaves writable, where nothing is executable. The files are for the group of the directory, by the umask, and no unit
# holds that group: LogsDirectory= would replace it at each start.
check "atr-web-eye.service writes in ${LOG_DIR} alone" \
    test "$(assigned atr-web-eye.service Service ReadWritePaths)" = "ReadWritePaths=${LOG_DIR}"
check "atr-web-eye.service executes nothing there" \
    test "$(assigned atr-web-eye.service Service NoExecPaths)" = "NoExecPaths=${LOG_DIR}"
check "atr-web-eye.service gives the backend that directory" \
    test "$(assigned atr-web-eye.service Service Environment | grep -c -- 'LogFile__')" = 1 -a \
    "$(assigned atr-web-eye.service Service Environment | grep -- 'LogFile__')" = "Environment=LogFile__Directory=${LOG_DIR}"
check "atr-web-eye.service creates files of 0640" \
    test "$(assigned atr-web-eye.service Service UMask)" = "UMask=0027"
check "atr-web-eye.service has no LogsDirectory=" test -z "$(assigned atr-web-eye.service Service LogsDirectory)"
for unit in "${UNITS[@]}"; do
    check "${unit} does not hold ${LOG_GROUP}" \
        test "$(settings "${PACKAGING}/${unit}" | grep -c -- "${LOG_GROUP}")" = 0
done
# systemd 252 (EL9) ignores PrivateUsers=identity and runs the unit without a user namespace, so a unit both run
# does not carry the value.
check "no unit sets PrivateUsers=identity" \
    test -z "$(for unit in "${UNITS[@]}"; do settings "${PACKAGING}/${unit}"; done | grep -i '^PrivateUsers=identity' || true)"

readonly LOG_ACL=u::rwx,g::r-x,o::---,d:u::rwx,d:g::r-x,d:o::---
check "tmpfiles.d gives the snapshots to root and ${SNAPSHOT_GROUP}, the lock's directory to root alone, and the log to the service and ${LOG_GROUP}" \
    test "$(settings "${PACKAGING}/tmpfiles.d/atr-web.conf" | tr -s ' ' | tr '\n' ';')" = \
    "d /var/lib/atr-web 0750 root ${SNAPSHOT_GROUP} -;d /var/lib/atr-web/snapshots 2750 root ${SNAPSHOT_GROUP} -;d /run/atr-web 0700 root root -;d /var/log/atr-web 0755 root root -;d ${LOG_DIR} 2750 atr-web-eye ${LOG_GROUP} -;a ${LOG_DIR} - - - - ${LOG_ACL};"
readonly TMPFILES="${root}/etc/tmpfiles.d/atr-web.conf"
# What an administrator can put on /var/log for a log reader: a default ACL, which a directory made there takes with
# every file in it, and by which a file takes its mode in place of the umask.
mkdir -p "${root}/var/log"
if command -v setfacl > /dev/null && command -v getfacl > /dev/null; then
    setfacl -d -m u::rwx,u:65534:rwx,g::rwx,o::rwx "${root}/var/log"
    acl_checked=yes
else
    acl_checked=no
fi
if ((EUID == 0)); then
    cp "${PACKAGING}/tmpfiles.d/atr-web.conf" "${TMPFILES}"
    # tmpfiles resolves the names in the scratch root's own files.
    printf 'root:x:0:\n%s:x:990:\n%s:x:989:\natr-web-eye:x:988:\n' "${SNAPSHOT_GROUP}" "${LOG_GROUP}" > "${root}/etc/group"
    printf 'root:x:0:0::/:/bin/sh\natr-web-eye:x:988:988::/:/usr/sbin/nologin\n' > "${root}/etc/passwd"
    systemd-tmpfiles --root="${root}" --create "${TMPFILES}"
    check "/var/lib/atr-web is 0750 root:${SNAPSHOT_GROUP}" \
        test "$(stat -c '%a %u:%g' "${root}/var/lib/atr-web")" = "750 0:990"
    check "/var/lib/atr-web/snapshots is 2750 root:${SNAPSHOT_GROUP}" \
        test "$(stat -c '%a %u:%g' "${root}/var/lib/atr-web/snapshots")" = "2750 0:990"
    check "/run/atr-web is 0700 root:root" test "$(stat -c '%a %u:%g' "${root}/run/atr-web")" = "700 0:0"
    check "/var/log/atr-web is 0755 root:root" test "$(stat -c '%a %u:%g' "${root}/var/log/atr-web")" = "755 0:0"
    check "${LOG_DIR} is 2750 atr-web-eye:${LOG_GROUP}" \
        test "$(stat -c '%a %u:%g' "${root}${LOG_DIR}")" = "2750 988:989"
else
    # Only root can give a directory to another owner or group. Without it the copy's owner and group become "-", the
    # invoking user's, and the modes are checked alone.
    awk '$1 == "d" { $4 = "-"; $5 = "-" } { print }' "${PACKAGING}/tmpfiles.d/atr-web.conf" > "${TMPFILES}"
    systemd-tmpfiles --root="${root}" --create "${TMPFILES}"
    check "/var/lib/atr-web is 0750" test "$(stat -c '%a' "${root}/var/lib/atr-web")" = "750"
    check "/var/lib/atr-web/snapshots is 2750" test "$(stat -c '%a' "${root}/var/lib/atr-web/snapshots")" = "2750"
    check "/run/atr-web is 0700" test "$(stat -c '%a' "${root}/run/atr-web")" = "700"
    check "/var/log/atr-web is 0755" test "$(stat -c '%a' "${root}/var/log/atr-web")" = "755"
    check "${LOG_DIR} is 2750" test "$(stat -c '%a' "${root}${LOG_DIR}")" = "2750"
    printf 'skip  owner check of the scratch directories: expected without root; sudo ./verify.sh packaging runs it\n'
fi

# acl_of <path>: its ACL without the file's name, on one line, the default entries included.
acl_of() { getfacl --absolute-names --omit-header --numeric -- "$1" | sed '/^$/d' | tr '\n' ','; }
# A control first, or a file system without ACLs would pass the checks: a directory made beside the log's takes the
# named account.
if [[ "${acl_checked}" == yes ]]; then
    mkdir "${root}/var/log/control"
    check "control: a directory made in /var/log takes its default ACL" \
        grep -q '^user:65534:rwx,\|,user:65534:rwx,' <<< "$(acl_of "${root}/var/log/control")"
    check "${LOG_DIR} has the ACL of tmpfiles.d alone" test "$(acl_of "${root}${LOG_DIR}")" = \
        "user::rwx,group::r-x,other::---,default:user::rwx,default:group::r-x,default:other::---,"
    (umask 0; : > "${root}${LOG_DIR}/file.log")
    check "a file there is 0640 under a umask of 0, for no other account" \
        test "$(stat -c '%a' "${root}${LOG_DIR}/file.log") $(acl_of "${root}${LOG_DIR}/file.log")" = \
        "640 user::rw-,group::r--,other::---,"
else
    printf 'skip  the ACL of %s: setfacl or getfacl is missing\n' "${LOG_DIR}"
fi

if ((failures > 0)); then
    printf '%d check(s) failed\n' "${failures}" >&2
    exit 1
fi
printf 'all checks passed\n'
