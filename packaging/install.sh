#!/usr/bin/env bash
# SPDX-License-Identifier: MIT
# install.sh: installs or updates ATR Web on an EL host from a checkout whose client and backend are built
# (README.md). Run as root from the checkout:
#
#     sudo bash packaging/install.sh
#
# What it does:
#
#   - sets the mode of every path it installs, and as root its owner, so the host's umask, a setgid parent or
#     a default ACL does not decide them
#   - replaces /usr/local/lib/atr-webui with publish/ in one atomic swap, so a file a previous build shipped and this
#     one does not is gone, and the path never lacks a build
#   - installs the collector, the units, and the sysusers.d and tmpfiles.d files, then creates the atr-webui account
#     and the snapshot directory from them
#   - gives TCP port 28626, the socket unit's ListenStream, the SELinux type nginx_upstream_port_t: nginx may connect
#     to that type and an ATR agent session may not, where an unlabeled port in that range is unreserved_port_t,
#     which ATR's localipc group opens to agent sessions. No Red Hat package defines the type, so the script first
#     loads the module that declares it, selinux/policy/nginx_upstream.cil, where the host has no module of that
#     name. Both are the first changes it makes: when either fails, the script stops before it installs a file
#   - restores the SELinux label of every path it installs (restorecon -RF), since a copied file takes its directory's
#     label and a file moved into place keeps the one it had
#   - reloads systemd
#
# Every step leaves a path in the state it names whether or not a previous run already did, so the script runs again
# after every update of the checkout. It does not enable, start or restart a unit, and it ends with the steps that
# remain for this host.
#
# --root DIR installs the files under DIR and skips the steps that act on the running host (sysusers, tmpfiles,
# semanage, restorecon, systemctl), so tests/packaging/install.sh runs it without root. --publish DIR names the
# backend's publish directory; the default is the checkout's publish/. --no-port-label leaves the port's SELinux
# type as the host has it and loads no module.
set -euo pipefail
# The script's own umask, whatever the host or the invoking shell sets; the modes that matter are set explicitly below.
umask 022

checkout="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
readonly checkout
readonly PORT=28626 PORT_TYPE=nginx_upstream_port_t PORT_MODULE=nginx_upstream
readonly UNITS=(atr-webui.socket atr-webui.service atr-webui-snapshot.service atr-webui-snapshot.timer)

die() {
    printf 'install.sh: %s\n' "$1" >&2
    exit 1
}

root=""
publish="${checkout}/publish"
label_port=yes
while (($# > 0)); do
    case "$1" in
        --root)
            [[ $# -ge 2 && -n "$2" ]] || die "--root needs a directory"
            root="$2"
            shift 2
            ;;
        --publish)
            [[ $# -ge 2 && -n "$2" ]] || die "--publish needs a directory"
            publish="$2"
            shift 2
            ;;
        --no-port-label)
            label_port=no
            shift
            ;;
        *) die "unknown argument $1; usage: install.sh [--root DIR] [--publish DIR] [--no-port-label]" ;;
    esac
done
readonly root publish label_port

if [[ -z "${root}" ]]; then
    ((EUID == 0)) || die "run as root (sudo bash packaging/install.sh), or with --root DIR for a scratch install"
    for tool in semanage semodule restorecon systemd-sysusers systemd-tmpfiles systemctl; do
        command -v "${tool}" > /dev/null || die "${tool} not found; nothing was changed"
    done
fi
[[ -f "${publish}/ATR.WebUI.dll" ]] || die "${publish}/ATR.WebUI.dll not found; run dotnet publish first (README.md)"
[[ -f "${publish}/wwwroot/index.html" ]] \
    || die "${publish}/wwwroot/index.html not found; build the client before dotnet publish (README.md)"

# port_type: the type a local customization gives the port, or nothing when the port has none.
port_type() {
    semanage port -l -C | awk -v port="${PORT}" '
        $2 == "tcp" { for (i = 3; i <= NF; i++) { item = $i; sub(",", "", item); if (item == port) print $1 } }'
}

# The module and the port label come before every other change, since they are the steps that depend on the host's
# policy: semanage refuses a type the policy does not define, and the script then stops with no file installed.
# A host that already has a module of this name keeps it: it is the one loaded by hand on the first host, and its
# content is this file's.
if [[ -z "${root}" && "${label_port}" == yes ]]; then
    readonly MODULE_FILE="${checkout}/selinux/policy/${PORT_MODULE}.cil"
    if semodule -l | grep -qx -- "${PORT_MODULE}"; then
        printf 'install.sh: the SELinux module %s is already loaded\n' "${PORT_MODULE}"
    else
        [[ -f "${MODULE_FILE}" ]] || die "${MODULE_FILE} not found; nothing was changed"
        printf 'install.sh: loading the SELinux module %s, which declares %s\n' "${PORT_MODULE}" "${PORT_TYPE}"
        semodule -i "${MODULE_FILE}" \
            || die "the SELinux module ${PORT_MODULE} could not be loaded from ${MODULE_FILE}; nothing was installed.
  Run install.sh with --no-port-label to install without the module and the port label."
    fi
    case "$(port_type)" in
        "${PORT_TYPE}") printf 'install.sh: tcp/%s is already %s\n' "${PORT}" "${PORT_TYPE}" ;;
        *)
            semanage port -a -t "${PORT_TYPE}" -p tcp "${PORT}" 2> /dev/null \
                || semanage port -m -t "${PORT_TYPE}" -p tcp "${PORT}" \
                || die "tcp/${PORT} could not be given the SELinux type ${PORT_TYPE}; no file was installed.
  The module ${PORT_MODULE} is loaded and stays; semodule -r ${PORT_MODULE} removes it. Run install.sh with
  --no-port-label to install without the label: the port then keeps the type the host gives it (unreserved_port_t
  when unlabeled), which ATR's localipc group lets an agent session connect to."
            ;;
    esac
fi

readonly APP="${root}/usr/local/lib/atr-webui"
readonly LIBEXEC="${root}/usr/local/libexec/atr-webui"
readonly UNIT_DIR="${root}/etc/systemd/system"

# Every mode and owner below is set, not inherited: the host's umask, a setgid parent directory, a default ACL or the
# group of the invoking shell does not decide what an installed path allows. A scratch install (--root) runs without
# root and keeps the caller as owner.
owner=()
if ((EUID == 0)); then
    owner=(-o root -g root)
fi
readonly owner

# own_dir <dir>: a directory of this install, 0755 after every run. The five-digit mode clears a set-group-ID bit
# the directory took from its parent, which `install -m 0755` and `chmod 0755` leave set.
own_dir() {
    install -d "${owner[@]}" -m 0755 -- "$1"
    chmod 00755 -- "$1"
}

# host_dir <dir>: a directory the host owns. It is created like own_dir when it is missing, and left as the host
# has it otherwise.
host_dir() {
    [[ -d "$1" ]] || own_dir "$1"
}

# install_file <mode> <source> <destination>
install_file() {
    install "${owner[@]}" -m "$1" -- "$2" "$3"
}

# The application directory is rebuilt beside the installed one and swapped in, so a failed copy leaves the
# previous build in place. `mv --exchange` swaps the two names in one rename (renameat2 RENAME_EXCHANGE), so the
# path always holds a whole build: a running service that loads an assembly during the update finds the old build or
# the new one, never a missing directory. The staging name then holds the old build, which the trap removes.
host_dir "${root}/usr/local/lib"
staging="$(mktemp -d "${root}/usr/local/lib/.atr-webui.XXXXXX")"
trap 'rm -rf -- "${staging}"' EXIT
cp -R --no-preserve=all -- "${publish}/." "${staging}/"
find "${staging}" -type d -exec chmod 00755 {} +
find "${staging}" -type f -exec chmod 0644 {} +
if ((EUID == 0)); then
    chown -R root:root -- "${staging}"
fi
if [[ -d "${APP}" ]]; then
    mv --exchange -T -- "${staging}" "${APP}"
else
    mv -T -- "${staging}" "${APP}"
fi
rm -rf -- "${staging}"
trap - EXIT

host_dir "${root}/usr/local/libexec"
own_dir "${LIBEXEC}"
install_file 0755 "${checkout}/packaging/atr-webui-snapshot.sh" "${LIBEXEC}/atr-webui-snapshot.sh"
host_dir "${UNIT_DIR}"
for unit in "${UNITS[@]}"; do
    install_file 0644 "${checkout}/packaging/${unit}" "${UNIT_DIR}/${unit}"
done
# EL10 does not ship /etc/sysusers.d, so it is created here.
host_dir "${root}/etc/sysusers.d"
host_dir "${root}/etc/tmpfiles.d"
install_file 0644 "${checkout}/packaging/sysusers.d/atr-webui.conf" "${root}/etc/sysusers.d/atr-webui.conf"
install_file 0644 "${checkout}/packaging/tmpfiles.d/atr-webui.conf" "${root}/etc/tmpfiles.d/atr-webui.conf"

if [[ -n "${root}" ]]; then
    printf 'install.sh: installed under %s; host steps skipped\n' "${root}"
    exit 0
fi

systemd-sysusers /etc/sysusers.d/atr-webui.conf
systemd-tmpfiles --create /etc/tmpfiles.d/atr-webui.conf

restorecon -RF -- "${APP}" "${LIBEXEC}" /etc/sysusers.d/atr-webui.conf /etc/tmpfiles.d/atr-webui.conf \
    /var/lib/atr-webui
for unit in "${UNITS[@]}"; do
    restorecon -F -- "${UNIT_DIR}/${unit}"
done
systemctl daemon-reload

printf '\nInstalled. Remaining steps:\n'
if [[ "${label_port}" == no ]]; then
    printf '  (tcp/%s was not labelled: semanage port -l | grep -w %s shows its type, and no line means\n' \
        "${PORT}" "${PORT}"
    printf '   unreserved_port_t, which an ATR agent session may connect to)\n'
fi
# Before A7 the service started at boot on its own; the socket starts it now.
if [[ -L /etc/systemd/system/multi-user.target.wants/atr-webui.service ]]; then
    printf '  systemctl disable atr-webui.service\n'
fi
printf '  systemctl enable --now atr-webui.socket atr-webui-snapshot.timer\n'
if systemctl is-active --quiet atr-webui.service; then
    printf '  systemctl restart atr-webui.service      # loads this build\n'
fi
if [[ ! -e /var/lib/atr-webui/snapshots/current ]]; then
    printf '  systemctl start atr-webui-snapshot.service  # the first snapshot\n'
fi
printf '\nThen check the host run, as root where a command reads the journal or the audit log:\n'
printf '  curl -s http://atr.localhost:%s/up          # needs "127.0.0.1 atr.localhost" in /etc/hosts\n' "${PORT}"
printf '  systemd-analyze security atr-webui.service    # the exposure rating, about 0.5\n'
printf '  journalctl -b -p warning -u atr-webui.socket -u atr-webui.service -u atr-webui-snapshot.service\n'
printf '                                                 # nothing at warning or above, no EPERM\n'
# The audit log also holds "granted" records, which an auditallow rule writes for an access it permits.
printf '  ausearch -m AVC -ts recent | grep denied       # no line that names dotnet or atr-webui\n'
