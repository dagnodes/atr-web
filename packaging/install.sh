#!/usr/bin/env bash
# SPDX-License-Identifier: MIT
# install.sh: installs or updates ATR Web Eye, the read-only app of ATR Web, on an EL host from a checkout whose client
# and backend are built (docs/install.md). Run as root from the checkout:
#
#     sudo bash packaging/install.sh
#
# What it does:
#
#   - sets the mode of every path it installs, and as root its owner, so the host's umask, a setgid parent or
#     a default ACL does not decide them
#   - replaces /usr/local/lib/atr-web/eye with publish/ in one atomic swap, so a file a previous build shipped and this
#     one does not is gone, and the path never lacks a build. The swap is `mv --exchange` where mv has it (coreutils
#     9.5, EL10) and the same system call through python3 where it does not (EL9)
#   - installs the collector, the units, and the sysusers.d and tmpfiles.d files, then creates the atr-web-eye
#     account, the groups atr-web-snapshots and atr-web-logs, the snapshot directory and the log directory from them.
#     A host where atr-web-snapshots exists and an account holds it, as a member or as its primary group, stops the run
#     before the first change: a unit holds the group, and no account does. atr-web-logs may have members, which are
#     the operator's: the accounts of programs that read the log files
#   - gives TCP port 28626, the socket unit's ListenStream, the SELinux type nginx_upstream_port_t: nginx may connect
#     to that type and an ATR agent session may not, where an unlabeled port in that range is unreserved_port_t,
#     which ATR's localipc group opens to agent sessions. No Red Hat package defines the type, so the script first
#     loads the module that declares it, selinux/policy/nginx_upstream.cil, where the host has no module of that
#     name. Both are the first changes it makes: when either fails, the script stops before it installs a file
#   - sets up the certificate directory, /etc/atr-web/eye/ws-certs.d, with packaging/atr-web-certificate.sh, which it
#     installs beside the collector. Where the directory does not exist, as on a first install, the script generates
#     a root and a leaf, under the names --tls-org and --tls-unit give or DagNodes WEB; where it holds a pair, the pair stays
#     and is checked; where it holds no pair, the run stops and says how to put one there. A pair that fails the
#     check stops the run before the application directory is exchanged, so the previous build and units stay in
#     place. /etc/atr-web/eye becomes 0755, so that clients read the public files in place, after a check that every
#     entry it holds while still 0700 is private by its own mode
#   - creates the service's two secrets where /etc/atr-web/eye lacks them, and never replaces one that is there:
#       session-key  32 random bytes that sign the browser's session cookie. Replacing the file and restarting the
#                    service signs every browser out.
#       api-keys     one "name prefix sha256" line per API key. The key itself, atr.<prefix>.<48 random bytes in
#                    base64url>, goes to ~/.config/atr-web/eye/api-key of the operator who ran sudo, mode 0600, written
#                    as that operator; the script does not print it and root does not keep a copy. Removing a line and
#                    restarting the service revokes that key.
#     Both are root:root 0600; atr-web-eye.service receives them, and the certificate directory, through
#     LoadCredential=
#   - restores the SELinux label of every path it installs (restorecon -RF), since a copied file takes its directory's
#     label and a file moved into place keeps the one it had
#   - reloads systemd
#
# Every step leaves a path in the state it names whether or not a previous run already did, so the script runs again
# after every update of the checkout. It does not enable, start or restart a unit, and it ends with the steps that
# remain for this host.
#
# What the apps of ATR Web share carries the product's name and what one app owns lies under it: /etc/atr-web/eye,
# /usr/local/lib/atr-web/eye, /usr/local/libexec/atr-web, /var/lib/atr-web/snapshots, /var/log/atr-web/eye.
#
# --root DIR installs the files under DIR and skips the steps that act on the running host (sysusers, tmpfiles,
# semanage, restorecon, systemctl), so tests/packaging/install.sh runs it without root. --publish DIR names the
# backend's publish directory; the default is the checkout's publish/. --no-port-label leaves the port's SELinux
# type as the host has it and loads no module. --new-api-key gives the invoking operator a new API key: it replaces
# the line of that operator's name in api-keys, so the operator's previous key stops working at the next restart,
# and leaves every other operator's line. --tls-org, --tls-unit, --tls-node, --tls-host, --tls-ip and --tls-algorithm
# go to atr-web-certificate.sh generate on a run that generates the first set; on any other run they are reported
# as not used. By default nothing keeps the root's key. --tls-keep-root DIR keeps it, encrypted, in a directory of the
# operator's, --tls-root-days says how long that root lasts, and --tls-root-key FILE signs under one kept before; the
# certificate script's header states all three. The certificate is a step of its own: a pair put into
# /etc/atr-web/eye/ws-certs.d before the run is checked and used, and none is generated.
#
# After a first certificate the script asks whether this computer should trust its root, for websites alone
# (atr-web-certificate.sh trust); the answer is yes by default, and no for a kept root. --system-trust and
# --no-system-trust answer ahead. Without a terminal and without an answer, the store stays as it is.
set -euo pipefail
# The script's own umask, whatever the host or the invoking shell sets; the modes that matter are set explicitly below.
umask 022

checkout="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
readonly checkout
readonly PORT=28626 PORT_TYPE=nginx_upstream_port_t PORT_MODULE=nginx_upstream
readonly UNITS=(atr-web-eye.socket atr-web-eye.service atr-web-collector.service atr-web-collector.timer)
readonly CERT_SCRIPT="${checkout}/packaging/atr-web-certificate.sh"

die() {
    printf 'install.sh: %s\n' "$1" >&2
    exit 1
}

root=""
publish="${checkout}/publish"
label_port=yes
new_api_key=no
tls_args=()
keeps_root=no
system_trust=ask
while (($# > 0)); do
    case "$1" in
        --tls-org | --tls-unit | --tls-node | --tls-host | --tls-ip | --tls-algorithm \
            | --tls-keep-root | --tls-root-days | --tls-root-key)
            [[ $# -ge 2 && -n "$2" ]] || die "$1 needs a value"
            if [[ "$1" == --tls-keep-root || "$1" == --tls-root-key ]]; then
                keeps_root=yes
            fi
            tls_args+=("$1" "$2")
            shift 2
            ;;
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
        --system-trust)
            system_trust=yes
            shift
            ;;
        --no-system-trust)
            system_trust=no
            shift
            ;;
        --no-port-label)
            label_port=no
            shift
            ;;
        --new-api-key)
            new_api_key=yes
            shift
            ;;
        *) die "unknown argument $1; usage: install.sh [--root DIR] [--publish DIR] [--no-port-label] [--new-api-key]
  [--tls-org ORG --tls-unit UNIT [--tls-node LABEL] [--tls-host NAME]... [--tls-ip ADDRESS]... [--tls-algorithm A]
  [--tls-keep-root DIR [--tls-root-days N] | --tls-root-key FILE]] [--system-trust | --no-system-trust]" ;;
    esac
done
readonly root publish label_port new_api_key tls_args keeps_root

# --- Transition from the atr-webui names ------------------------------------------------------------------------------
# Temporary. This block, the lines below that call it (each marked "Transition"), their checks in
# tests/packaging/install.sh and docs/transition-from-atr-webui.md go before the first tagged release.
#
# The script neither reads nor changes an install under the atr-webui names: its units, directories, account and
# group. It says that such an install is there, names the units to disable, since atr-webui.socket holds the port
# atr-web-eye.socket binds, gives the captures of a tree the operator moved to /var/lib/atr-web the group the
# units read them through, and refuses a publish directory that was built before the names.
readonly EARLIER_UNITS=(atr-webui.socket atr-webui.service atr-webui-snapshot.timer atr-webui-snapshot.service)
readonly TRANSITION_DOC=docs/transition-from-atr-webui.md

# earlier_units <unit directory>: the units of EARLIER_UNITS the directory holds, on one line.
earlier_units() {
    local unit found=()
    for unit in "${EARLIER_UNITS[@]}"; do
        if [[ -e "$1/${unit}" ]]; then
            found+=("${unit}")
        fi
    done
    printf '%s' "${found[*]}"
}

# earlier_units_step <unit directory>: the closing line that disables those units, ahead of the line that enables
# the present ones.
earlier_units_step() {
    local earlier
    earlier="$(earlier_units "$1")"
    [[ -n "${earlier}" ]] || return 0
    printf '  sudo systemctl disable --now %s\n' "${earlier}"
    printf '  (the units of an install under the atr-webui names, whose socket holds the port until then: %s)\n' \
        "${TRANSITION_DOC}"
}

# The name of ATR Web Eye was atr.localhost. A certificate generated under it does not hold the present name, and the
# service does not start with a pair that lacks a name of its AllowedHosts.
readonly REPLACED_NAME=atr.localhost PRESENT_NAME=atr-eye.localhost

# replaced_name_step <certificate directory> <selected .cert>: the closing line that puts the present name into
# a pair that holds the replaced one alone. The pair keeps its other DNS names, which --tls-host states as a whole,
# and its addresses. No line for a pair with the present name, or with neither, as under a name of the operator's.
replaced_name_step() {
    local text name options="" replaced=no
    text="$(openssl x509 -in "$1/$2" -noout -ext subjectAltName 2> /dev/null)" || return 0
    while IFS= read -r name; do
        case "${name}" in
            "${PRESENT_NAME}") return 0 ;;
            "${REPLACED_NAME}")
                replaced=yes
                name="${PRESENT_NAME}"
                ;;
        esac
        options+=" --tls-host ${name}"
    done < <(tr ',' '\n' <<< "${text}" | sed -n 's/^ *DNS://p')
    [[ "${replaced}" == yes ]] || return 0
    if [[ "$2" == 0-self-signed.cert ]]; then
        printf '  sudo %s generate --replace%s\n' "${INSTALLED_CERT_SCRIPT}" "${options}"
    fi
    printf '  (%s names %s, and the service now answers to %s and does not start\n' \
        "$2" "${REPLACED_NAME}" "${PRESENT_NAME}"
    printf '   without that name in the pair: %s)\n' "${TRANSITION_DOC}"
}

# regroup_captures <tree> <group>: gives every entry of the capture tree the group, where one has another.
# tmpfiles.d sets the group of the directories it names and not of their content, so the captures of a tree that was
# moved here keep the group atr-webui, which atr-web-eye.service does not hold. The tree is the snapshot directory
# and not /var/lib/atr-web above it, so what another app keeps beside the snapshots keeps its group. -h changes
# a symbolic link itself (`current`) and not the file it names, so no path outside the tree changes. Modes stay:
# a directory keeps its set-group-ID bit under chgrp, and a capture has no such bit. A tree that has the group
# throughout prints no line, and a path that is not a directory fails.
regroup_captures() {
    local tree="$1" group="$2" other
    [[ -e "${tree}" || -L "${tree}" ]] || return 0
    if [[ -L "${tree}" || ! -d "${tree}" ]]; then
        printf 'install.sh: %s is not a directory\n' "${tree}" >&2
        return 1
    fi
    other="$(find "${tree}" ! -group "${group}" -print -quit)" || return 1
    [[ -n "${other}" ]] || return 0
    printf 'install.sh: %s holds entries of another group (%s, %s); giving the tree the group %s\n' \
        "${tree}" "${other}" "$(stat -c '%G' -- "${other}")" "${group}"
    chgrp -hR -- "${group}" "${tree}"
}

# Transition: a publish directory that was built before the present names. install.sh installs the directory as it
# is, and such a build reads its snapshots from /var/lib/atr-webui, which the move emptied and atr-web-eye.service
# does not open: the service would start and answer every report with a 503.
if grep -q 'atr-webui' -- "${publish}/appsettings.json" 2> /dev/null; then
    die "${publish} holds a build from before the present names: its appsettings.json names an atr-webui path,
  which atr-web-eye.service does not read. Build again (rm -rf publish, then the client build and dotnet publish of
  docs/install.md). Nothing was changed"
fi

# Transition: said before the first refusal, which on such a host is commonly that of a first install without a --tls-
# option, in the certificate step.
if [[ -n "$(earlier_units "${root}/etc/systemd/system")" ]]; then
    printf 'install.sh: %s holds units of an install under the atr-webui names, which this run\n' \
        "${root}/etc/systemd/system" >&2
    printf '  neither reads nor changes; %s has the move\n' "${TRANSITION_DOC}" >&2
fi
# --- End of the transition block --------------------------------------------------------------------------------------

if [[ -z "${root}" ]]; then
    ((EUID == 0)) || die "run as root (sudo bash packaging/install.sh), or with --root DIR for a scratch install"
    for tool in semanage semodule restorecon systemd-sysusers systemd-tmpfiles systemctl runuser getent flock openssl getfacl; do
        command -v "${tool}" > /dev/null || die "${tool} not found; nothing was changed"
    done
fi
[[ -f "${publish}/ATR.Web.Eye.dll" ]] \
    || die "${publish}/ATR.Web.Eye.dll not found; run dotnet publish first (docs/install.md)"
[[ -f "${publish}/wwwroot/index.html" ]] \
    || die "${publish}/wwwroot/index.html not found; build the client before dotnet publish (docs/install.md)"
[[ -f "${CERT_SCRIPT}" ]] || die "${CERT_SCRIPT} not found; nothing was changed"

# The operator an API key is for: the account that ran sudo, or root in a root shell. The name is the key's first
# field in api-keys, so it is held to the form the backend reads there. A scratch install keeps the key inside its
# root.
readonly KEY_OWNER="${SUDO_USER:-root}"
[[ "${KEY_OWNER}" =~ ^[A-Za-z0-9._@-]{1,64}$ ]] \
    || die "the account name ${KEY_OWNER} cannot name an API key (letters, digits, . _ @ -); nothing was changed"
if [[ -n "${root}" ]]; then
    key_home="${root}/root"
else
    key_home="$(getent passwd "${KEY_OWNER}" | cut -d: -f6)" || key_home=""
    [[ "${key_home}" == /* && -d "${key_home}" ]] \
        || die "the account ${KEY_OWNER} has no home directory to hold its API key; nothing was changed"
fi
readonly OPERATOR_KEY="${key_home}/.config/atr-web/eye/api-key"

# One install.sh at a time: two runs would each read api-keys and write it back, and the later write would drop the
# line the earlier one added. The lock is taken before the first change and held until the script exits. A scratch
# install locks its root directory, so the test holds that lock to show the refusal.
if [[ -n "${root}" ]]; then
    mkdir -p -- "${root}"
    exec 9< "${root}"
else
    exec 9> /run/lock/atr-web-install.lock
fi
flock -n 9 || die "another install.sh is running on this host; nothing was changed"

# stop_after <step>: a scratch install stops here when ATR_WEB_INSTALL_STOP_AFTER names the step, as a run that
# was interrupted there would; tests/packaging/install.sh then shows what the next run makes of it. A host install
# does not read the variable.
stop_after() {
    if [[ -n "${root}" && "${ATR_WEB_INSTALL_STOP_AFTER:-}" == "$1" ]]; then
        printf 'install.sh: stopped after %s, as the test asked\n' "$1" >&2
        exit 97
    fi
}

# port_type: the type a local customization gives the port, or nothing when the port has none.
port_type() {
    semanage port -l -C | awk -v port="${PORT}" '
        $2 == "tcp" { for (i = 3; i <= NF; i++) { item = $i; sub(",", "", item); if (item == port) print $1 } }'
}

# ETC_SHARED holds one directory per app, and APP_SHARED one build per app; ETC and APP are ATR Web Eye's.
readonly ETC_SHARED="${root}/etc/atr-web"
readonly ETC="${ETC_SHARED}/eye"
readonly APP_SHARED="${root}/usr/local/lib/atr-web"
readonly APP="${APP_SHARED}/eye"
readonly LIBEXEC="${root}/usr/local/libexec/atr-web"
readonly LOG_SHARED="${root}/var/log/atr-web"
readonly SNAPSHOT_GROUP=atr-web-snapshots
# The collector's lock (tmpfiles.d), which remaining_steps and the move it prints take too.
readonly COLLECTOR_LOCK=/run/atr-web/collector.lock
readonly CERT_DIR="${ETC}/ws-certs.d" INSTALLED_CERT_SCRIPT=/usr/local/libexec/atr-web/atr-web-certificate.sh

# cert <command> [argument...]: the checkout's atr-web-certificate.sh on this install's tree. It takes over the lock
# this script holds on descriptor 9: flock belongs to an open file description, and opening the lock file again
# would wait for this script.
cert_scope=()
if [[ -n "${root}" ]]; then
    cert_scope=(--root "${root}")
fi
readonly cert_scope
cert() { bash "${CERT_SCRIPT}" "$1" "${cert_scope[@]}" --lock-fd 9 "${@:2}"; }

# owner_alone_opens <path>: no ACL entry but the owner's grants access to the path. A directory's default entries
# grant nothing on it, since they only seed the ACL of what is created in it. Without getfacl (a scratch install) the
# mode says it all.
owner_alone_opens() {
    command -v getfacl > /dev/null || return 0
    getfacl --absolute-names --omit-header -- "$1" 2> /dev/null | awk '
        /^#/ || /^$/ || /^user::/ || /^mask::/ || /^default:/ { next }
        {
            granted = $1
            sub(/^[^:]*:[^:]*:/, "", granted)
            if (match($0, /#effective:[rwx-]+/)) granted = substr($0, RSTART + 11, RLENGTH - 11)
            if (granted != "---") opened = 1
        }
        END { exit opened }'
}

# private_by_its_mode <path>: a regular file of mode 0600, or a directory of mode 0700, owned by root on the host,
# that no ACL entry opens: what it holds stays private whatever the mode of the directory around it.
private_by_its_mode() {
    local mode
    [[ ! -L "$1" ]] || return 1
    mode="$(stat -c '%a' -- "$1")"
    { [[ -f "$1" && "${mode}" == 600 ]] || [[ -d "$1" && "${mode}" == 700 ]]; } \
        && { ((EUID != 0)) || [[ "$(stat -c '%U:%G' -- "$1")" == root:root ]]; } \
        && owner_alone_opens "$1"
}

# public_certificate_file <file>: a .cert or a -ca.pem that holds PEM blocks labelled CERTIFICATE, at least one, and
# blank lines, which others may read on purpose. It is the form pem_labels of atr-web-certificate.sh accepts, held to
# that one label: a private key, a note or a certificate with text after it is not public by its suffix, and the
# certificate script's check, which runs after the directory opens, would be too late to say so. A file the script
# cannot read is not counted as one.
public_certificate_file() {
    [[ -f "$1" && ! -L "$1" && ("$1" == *.cert || "$1" == *-ca.pem) ]] || return 1
    LC_ALL=C awk '
        { sub(/\r$/, "") }
        !inside && $0 == "-----BEGIN CERTIFICATE-----" { inside = 1; next }
        !inside && /^[ \t]*$/ { next }
        !inside { bad = 1; exit }
        $0 == "-----END CERTIFICATE-----" { blocks++; inside = 0; next }
        /^[A-Za-z0-9+\/= \t]+$/ { next }
        { bad = 1; exit }
        END { if (bad || inside || blocks == 0) exit 1 }
    ' "$1" 2> /dev/null
}

# exposed_by_the_move: the entries of /etc/atr-web/eye that are private through a directory's mode alone, its own or
# that of /etc/atr-web above it, one per line. An entry stays private in a 0755 directory when it is private by its
# own mode; in ws-certs.d, whose files the move opens with it, a .cert or a -ca.pem that holds certificates alone is
# public on purpose, and every other entry, a subdirectory included, is listed: systemd loads a subdirectory's files
# as credentials too. ws-certs.new and ws-certs.previous are the certificate script's 0700 directories. The script
# does not correct a file it did not create.
exposed_by_the_move() {
    local entry name inner
    for entry in "${ETC}"/* "${ETC}"/.[!.]* "${ETC}"/..?*; do
        [[ -e "${entry}" || -L "${entry}" ]] || continue
        name="${entry##*/}"
        if [[ "${name}" == ws-certs.d && -d "${entry}" && ! -L "${entry}" ]]; then
            for inner in "${entry}"/* "${entry}"/.[!.]* "${entry}"/..?*; do
                [[ -e "${inner}" || -L "${inner}" ]] || continue
                private_by_its_mode "${inner}" && [[ -f "${inner}" ]] && continue
                public_certificate_file "${inner}" && continue
                printf '%s\n' "${name}/${inner##*/}"
            done
            continue
        fi
        if private_by_its_mode "${entry}" \
            && { [[ -f "${entry}" ]] || [[ "${name}" == ws-certs.new || "${name}" == ws-certs.previous ]]; }; then
            continue
        fi
        printf '%s\n' "${name}"
    done
}

# Before the first change: a directory of this install that the host already has is a directory and not a symbolic
# link, a dangling one included. The mode checks below read /etc/atr-web/eye as a directory, so a file or a link of
# that name would pass them unread and stop the run only after /etc/atr-web was opened; and a link would send the
# modes, the owners and the exchange of the build to the path it names.
for dir in "${ETC_SHARED}" "${ETC}" "${APP_SHARED}" "${APP}" "${LIBEXEC}" "${LOG_SHARED}" "${LOG_SHARED}/eye"; do
    if [[ -L "${dir}" ]] || [[ -e "${dir}" && ! -d "${dir}" ]]; then
        die "${dir} is not a directory, or is a symbolic link; install.sh makes it a directory of its own, so move
  what is there out of the way. Nothing was changed"
    fi
done

# exchange_directories <a> <b>: the two directories exchange their names in one step, renameat2(2) with
# RENAME_EXCHANGE, so neither name is without a directory at any moment. mv makes the call as --exchange from
# coreutils 9.5, which EL10 ships; EL9 ships an earlier mv, and there python3 makes the same call through the
# C library, whose renameat2 EL9's glibc has. -I keeps the environment and the working directory out of what
# python3 imports. EXCHANGE_WITH is decided below, before the first change.
exchange_directories() {
    case "${EXCHANGE_WITH}" in
        mv) mv --exchange -T -- "$1" "$2" ;;
        python3)
            python3 -I -c '
import ctypes, os, sys
libc = ctypes.CDLL(None, use_errno=True)
libc.renameat2.argtypes = [ctypes.c_int, ctypes.c_char_p, ctypes.c_int, ctypes.c_char_p, ctypes.c_uint]
AT_FDCWD, RENAME_EXCHANGE = -100, 2
if libc.renameat2(AT_FDCWD, os.fsencode(sys.argv[1]), AT_FDCWD, os.fsencode(sys.argv[2]), RENAME_EXCHANGE) != 0:
    sys.exit("install.sh: renameat2: " + os.strerror(ctypes.get_errno()))
' "$1" "$2"
            ;;
        *) return 1 ;;
    esac
}

# Before the first change too: how an installed build is exchanged for the new one. A first install renames its
# build into place and needs neither way. A scratch install takes the way from ATR_WEB_INSTALL_EXCHANGE_WITH (mv,
# python3, or none for a host with neither), so tests/packaging/install.sh runs the one this host would not choose.
exchange_with=""
if [[ -n "${root}" && -n "${ATR_WEB_INSTALL_EXCHANGE_WITH:-}" ]]; then
    exchange_with="${ATR_WEB_INSTALL_EXCHANGE_WITH}"
elif mv --help 2> /dev/null | grep -q -- '--exchange'; then
    exchange_with="mv"
elif python3 -I -c 'import ctypes; ctypes.CDLL(None).renameat2' 2> /dev/null; then
    exchange_with="python3"
fi
readonly EXCHANGE_WITH="${exchange_with}"
if [[ -d "${APP}" && "${EXCHANGE_WITH}" != mv && "${EXCHANGE_WITH}" != python3 ]]; then
    die "${APP} holds a build, which is exchanged for the new one in one step so that the path never lacks
  a build. That needs mv --exchange (coreutils 9.5) or python3 with ctypes, and this host has neither. Nothing was
  changed"
fi

# Before the first change too: /etc/atr-web and /etc/atr-web/eye become 0755 below, the first as the path to each app's
# directory, the second so that clients read the certificates in place. What either holds while it has another mode
# may be private through that mode alone, so it is checked first: beside ATR Web Eye's directory an entry stays private
# only by a mode of its own, a file's 0600 or a directory's 0700, and ATR Web Eye's directory is read entry by entry,
# also where its own mode is 0755 already and the mode above it is what kept others out.
etc_opens=no
if [[ -d "${ETC_SHARED}" && "$(stat -c '%a' -- "${ETC_SHARED}")" != 755 ]]; then
    etc_opens=yes
    exposed=()
    for entry in "${ETC_SHARED}"/* "${ETC_SHARED}"/.[!.]* "${ETC_SHARED}"/..?*; do
        [[ -e "${entry}" || -L "${entry}" ]] || continue
        [[ "${entry}" != "${ETC}" ]] || continue
        private_by_its_mode "${entry}" || exposed+=("${entry##*/}")
    done
    ((${#exposed[@]} == 0)) || die "${ETC_SHARED} becomes 0755, as the path to each app's directory, and these entries
  are private through its mode alone: ${exposed[*]}. An entry stays when it is a regular file of mode 0600 or
  a directory of mode 0700, owned by root, that no ACL entry opens; move the others out of ${ETC_SHARED} or make them
  so. Nothing was changed"
fi
if [[ -d "${ETC}" && "$(stat -c '%a' -- "${ETC}")" != 755 ]]; then
    etc_opens=yes
fi
if [[ -d "${ETC}" && "${etc_opens}" == yes ]]; then
    mapfile -t exposed < <(exposed_by_the_move)
    ((${#exposed[@]} == 0)) || die "${ETC} becomes 0755 so that clients read the certificates in place, and these
  entries are private through its mode alone: ${exposed[*]}. An entry stays when it is a regular file of mode 0600,
  owned by root, that no ACL entry opens; move the others out of ${ETC} or make them so. Nothing was changed"
fi

# snapshot_group_holders: the names that hold the group of the snapshots outside a unit, on one line: the members
# the group's record lists, and each account whose primary group it is. Prints no name and succeeds where the host
# does not have the group, which getent reports with status 2; any other failure of either lookup fails the
# function, so a database that cannot be read is not taken for a host without the group. The two lookups are what
# the host lists: docs/install.md states what a directory service can leave out of them.
snapshot_group_holders() {
    local entry accounts status=0
    entry="$(getent group "${SNAPSHOT_GROUP}")" || status=$?
    ((status != 2)) || return 0
    ((status == 0)) || return 1
    accounts="$(getent passwd)" || return 1
    {
        cut -d: -f4 <<< "${entry}" | tr ',' '\n'
        awk -F: -v gid="$(cut -d: -f3 <<< "${entry}")" '$4 == gid { print $1 }' <<< "${accounts}"
    } | awk 'NF { printf "%s%s", separator, $1; separator = " " }'
}

# snapshot_group_refusal: prints why a host run stops over the group, and fails; prints no line and succeeds where
# no name holds it. sysusers.d creates the group where it is missing and leaves one that is there as it is, with
# its members. The units hold the group through SupplementaryGroups= and no account does, so an account that
# already holds it would read every snapshot outside a unit. A member the group's record names is listed whether
# or not the host has an account of that name: the record is what a later account of the name would inherit.
snapshot_group_refusal() {
    local holders
    if ! holders="$(snapshot_group_holders)"; then
        printf 'the group %s or the accounts of this host could not be read with getent, so who holds the group is
  not known. Nothing was changed' "${SNAPSHOT_GROUP}"
        return 1
    fi
    [[ -n "${holders}" ]] || return 0
    printf 'the group %s exists on this host, and its record names these members, or these accounts have it as
  their primary group: %s. Its one use is the read of the snapshots by a unit that names it in SupplementaryGroups=,
  and no account holds it. Take each name out of the group (gpasswd -d NAME %s), or give the account another
  primary group, then run install.sh again. Nothing was changed' "${SNAPSHOT_GROUP}" "${holders}" "${SNAPSHOT_GROUP}"
    return 1
}

# Before the first change too, on a host: the group of the snapshots is one no account holds.
if [[ -z "${root}" ]]; then
    refusal="$(snapshot_group_refusal)" || die "${refusal}"
fi

# Before the first change too: the certificate step, decided by what the certificate directory holds once a stopped
# publication is finished or undone, which the certificate script's state command reads without changing anything.
cert_state="$(cert state 2>&1)" || die "atr-web-certificate.sh state: ${cert_state}
  Nothing was changed"
case "${cert_state%%$'\n'*}" in
    absent)
        # A first generation that was stopped and is no longer intact or valid is withdrawn or undone by the next
        # run of the certificate script, which generates nothing in that run: that run is the operator's, before this
        # one changes anything.
        if [[ "${cert_state}" == *$'\n'"pending withdraw"* || "${cert_state}" == *$'\n'"pending undo"* ]]; then
            die "an earlier first generation stopped, and its set is no longer intact or valid; nothing was changed.
  sudo bash ${CERT_SCRIPT} generate withdraws it and changes nothing else; then run install.sh again"
        fi
        # No certificate directory, as on a first install: the generated set, whose inputs and tools the dry run
        # checks before the first change.
        certificate_step=generate
        # Transition: beside an install under the atr-webui names, a run that states no certificate is taken for one
        # that was meant to follow the move, and not for a first install with a new root.
        if ((${#tls_args[@]} == 0)) && [[ -n "$(earlier_units "${root}/etc/systemd/system")" ]]; then
            die "this host has an install under the earlier names. To keep its certificate and keys, follow
  docs/transition-from-atr-webui.md. To install from scratch beside it, pass --tls-org and --tls-unit. Nothing was
  changed"
        fi
        dry_run="$(cert generate --dry-run "${tls_args[@]}" 2>&1)" || die "${dry_run}
  Nothing was changed"
        ;;
    "pair "*)
        certificate_step=check
        if ((${#tls_args[@]} > 0)); then
            printf 'install.sh: %s holds a pair, so the --tls- options, which apply to a first generation, are not used\n' \
                "${CERT_DIR}"
        fi
        ;;
    none)
        die "${CERT_DIR} holds no certificate. The directory is the record that TLS was set up, so its loss is not
  answered with a new root unasked: ${INSTALLED_CERT_SCRIPT} generate [--tls-org ORG --tls-unit UNIT] puts
  a generated pair there, or the operator copies a pair there (docs/https-and-certificates.md); then run install.sh
  again. Nothing was changed"
        ;;
    partial)
        die "${CERT_DIR} holds a key or a root of the generated set without its certificate, which is no pair: move
  those files out, then ${INSTALLED_CERT_SCRIPT} generate [--tls-org ORG --tls-unit UNIT], or put an
  operator's pair there; then run install.sh again. Nothing was changed"
        ;;
    *) die "atr-web-certificate.sh state printed ${cert_state%%$'\n'*}; nothing was changed" ;;
esac
readonly certificate_step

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

readonly UNIT_DIR="${root}/etc/systemd/system"

# Every mode and owner below is set, not inherited: the host's umask, a setgid parent directory, a default ACL or the
# group of the invoking shell does not decide what an installed path allows. A scratch install (--root) runs without
# root and keeps the caller as owner.
owner=()
if ((EUID == 0)); then
    owner=(-o root -g root)
fi
readonly owner

# own_dir <dir> [mode]: a directory of this install, 0755 or the given four-digit mode after every run. The
# five-digit mode clears a set-group-ID bit the directory took from its parent, which `install -m 0755` and
# `chmod 0755` leave set.
own_dir() {
    local mode="${2:-0755}"
    install -d "${owner[@]}" -m "${mode}" -- "$1"
    chmod "0${mode}" -- "$1"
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

# /etc/atr-web and /etc/atr-web/eye become 0755: clients read the public files of the certificate directory in place,
# and api-keys and session-key are 0600 of their own. The entries either held under another mode were checked before
# the first change.
host_dir "${root}/etc"
own_dir "${ETC_SHARED}" 0755
own_dir "${ETC}" 0755

# The certificate step comes before the application directory is exchanged, so a pair that fails its check stops the
# run with the previous build and units in place. check finishes or undoes a stopped publication first, and generate
# does the same before it draws a set.
if [[ "${certificate_step}" == generate ]]; then
    cert generate "${tls_args[@]}" \
        || die "atr-web-certificate.sh generate failed; the previous build and units are in place"
fi
cert check || die "the selected pair fails atr-web-certificate.sh check above, so the previous build and units stay
  in place; correct or replace the pair, then run install.sh again"

# The application directory is rebuilt beside the installed one and swapped in, so a failed copy leaves the
# previous build in place. exchange_directories swaps the two names in one rename (renameat2 RENAME_EXCHANGE), so
# the path always holds a whole build: a running service that loads an assembly during the update finds the old build or
# the new one, never a missing directory. The staging name then holds the old build, which the trap removes. The
# staging directory lies beside the build, in the directory of this install, so the exchange stays on one file system.
host_dir "${root}/usr/local/lib"
own_dir "${APP_SHARED}"
staging="$(mktemp -d "${APP_SHARED}/.eye.XXXXXX")"
trap 'rm -rf -- "${staging}"' EXIT
cp -R --no-preserve=all -- "${publish}/." "${staging}/"
find "${staging}" -type d -exec chmod 00755 {} +
find "${staging}" -type f -exec chmod 0644 {} +
if ((EUID == 0)); then
    chown -R root:root -- "${staging}"
fi
if [[ -d "${APP}" ]]; then
    exchange_directories "${staging}" "${APP}"
else
    mv -T -- "${staging}" "${APP}"
fi
rm -rf -- "${staging}"
trap - EXIT

host_dir "${root}/usr/local/libexec"
own_dir "${LIBEXEC}"
install_file 0755 "${checkout}/packaging/atr-web-collector.sh" "${LIBEXEC}/atr-web-collector.sh"
install_file 0755 "${CERT_SCRIPT}" "${LIBEXEC}/atr-web-certificate.sh"
host_dir "${UNIT_DIR}"
for unit in "${UNITS[@]}"; do
    install_file 0644 "${checkout}/packaging/${unit}" "${UNIT_DIR}/${unit}"
done
# EL10 does not ship /etc/sysusers.d, so it is created here.
host_dir "${root}/etc/sysusers.d"
host_dir "${root}/etc/tmpfiles.d"
install_file 0644 "${checkout}/packaging/sysusers.d/atr-web.conf" "${root}/etc/sysusers.d/atr-web.conf"
install_file 0644 "${checkout}/packaging/tmpfiles.d/atr-web.conf" "${root}/etc/tmpfiles.d/atr-web.conf"

# The secrets come after the steps that depend on the host's policy and after the files, so a run that stops
# earlier has created none.
readonly SESSION_KEY_FILE="${ETC}/session-key" API_KEYS_FILE="${ETC}/api-keys"

# write_secret <path> [bytes]: standard input becomes <path>, root:root 0600; with a byte count, only when the input
# has that length. mktemp creates the file 0600, so no moment has it readable by another account, and the rename
# comes last: a step that fails leaves <path> as it was.
write_secret() {
    local new
    new="$(mktemp "${1%/*}/.new.XXXXXX")" || return 1
    if ! {
        cat > "${new}" \
            && { [[ -z "${2:-}" ]] || [[ "$(stat -c '%s' "${new}")" == "$2" ]]; } \
            && chmod 0600 -- "${new}" \
            && { ((EUID != 0)) || chown root:root -- "${new}"; } \
            && mv -f -T -- "${new}" "$1"
    }; then
        rm -f -- "${new}"
        return 1
    fi
}

# The operator's key file is written by three small scripts that take the key's directory as "$1". A host install
# runs them as the operator's account through runuser: root does not follow a path inside a home directory, and the
# file is the operator's without a chown. A scratch install runs the same scripts as the caller.
#   STAGE_KEY    standard input becomes .api-key.new. The file is created empty and set to 0600 before the key is
#                written, and the directory is set to 0700, so a default ACL or a set-group-ID bit on ~/.config
#                does not decide who reads the key.
#   PUBLISH_KEY  renames .api-key.new to api-key.
#   DISCARD_KEY  removes .api-key.new.
#   READ_STAGED  prints .api-key.new, and fails when there is none.
#   READ_KEY     prints api-key.
# The single quotes are the inner shell's scripts: "$1" is expanded by that shell, not by this script.
# shellcheck disable=SC2016
readonly STAGE_KEY='umask 077 && mkdir -p -- "$1" && chmod 00700 -- "$1" && rm -f -- "$1/.api-key.new" \
    && : > "$1/.api-key.new" && chmod 0600 -- "$1/.api-key.new" && cat > "$1/.api-key.new"'
# shellcheck disable=SC2016
readonly PUBLISH_KEY='mv -f -- "$1/.api-key.new" "$1/api-key"'
# shellcheck disable=SC2016
readonly DISCARD_KEY='rm -f -- "$1/.api-key.new"'
# shellcheck disable=SC2016
readonly READ_STAGED='[ -f "$1/.api-key.new" ] && cat -- "$1/.api-key.new"'
# shellcheck disable=SC2016
readonly READ_KEY='cat -- "$1/api-key"'

# as_operator <script>: runs one of those scripts on the key's directory.
as_operator() {
    if [[ -n "${root}" ]]; then
        sh -c "$1" sh "${OPERATOR_KEY%/*}"
    else
        runuser -u "${KEY_OWNER}" -- sh -c "$1" sh "${OPERATOR_KEY%/*}"
    fi
}

# key_line <key>: prints the api-keys line of KEY_OWNER for a key, and fails for text that is not a key. The key is
# an argument of a shell function and of the printf builtin, neither of which is a process with a command line.
key_line() {
    [[ "$1" =~ ^atr\.[0-9a-f]{8}\.[A-Za-z0-9_-]{64}$ ]] || return 1
    printf '%s %s %s\n' "${KEY_OWNER}" "${1:4:8}" "$(printf '%s' "$1" | sha256sum | cut -d' ' -f1)"
}

# create_api_key: draws a key for KEY_OWNER, hands it to that operator, and puts its line in api-keys in place of
# the operator's previous one. The key passes through shell variables and pipes alone, never through a command
# line, which other accounts can read, and never to the terminal.
#
# The operator's file and api-keys are two files in two directories, and no step replaces them together. The order
# is: stage the new key beside the old one, replace api-keys, rename the staged key. A run that stops before
# api-keys is replaced leaves the old key and its line. A run that stops after it leaves the new line in api-keys
# and the new key staged, which finish_interrupted_replacement publishes on the next run. The pair is read back
# before the function reports it.
create_api_key() {
    local prefix secret key line kept="" published
    while :; do
        prefix="$(od -An -N4 -tx1 /dev/urandom | tr -d ' \n')"
        # A prefix names one key in a log line.
        if [[ ! -e "${API_KEYS_FILE}" ]] || ! grep -q -- " ${prefix} " "${API_KEYS_FILE}"; then
            break
        fi
    done
    secret="$(head -c 48 /dev/urandom | base64 -w0 | tr '+/' '-_')"
    key="atr.${prefix}.${secret}"
    line="$(key_line "${key}")" || die "could not draw an API key from /dev/urandom"
    printf '%s\n' "${key}" | as_operator "${STAGE_KEY}" \
        || die "the API key could not be written under ${OPERATOR_KEY%/*}; ${API_KEYS_FILE} was not changed"
    stop_after stage
    # The other operators' lines are read before the file is replaced.
    if [[ -e "${API_KEYS_FILE}" ]] && ! kept="$(awk -v name="${KEY_OWNER}" '$1 != name' "${API_KEYS_FILE}")"; then
        as_operator "${DISCARD_KEY}" || true
        die "${API_KEYS_FILE} could not be read; it and ${OPERATOR_KEY} are as they were"
    fi
    if ! printf '%s%s\n' "${kept:+${kept}$'\n'}" "${line}" | write_secret "${API_KEYS_FILE}"; then
        as_operator "${DISCARD_KEY}" || true
        die "${API_KEYS_FILE} could not be written; it and ${OPERATOR_KEY} are as they were"
    fi
    stop_after api-keys
    as_operator "${PUBLISH_KEY}" \
        || die "${API_KEYS_FILE} holds the new key's line, but ${OPERATOR_KEY%/*}/.api-key.new could not be renamed
  to api-key; the next run of install.sh renames it"
    published="$(as_operator "${READ_KEY}")" || published=""
    if [[ "$(key_line "${published}" || true)" != "${line}" ]] || ! grep -qFx -- "${line}" "${API_KEYS_FILE}"; then
        die "${OPERATOR_KEY} and its line in ${API_KEYS_FILE} do not match after the replacement;
  run install.sh --new-api-key"
    fi
    printf 'install.sh: wrote an API key for %s to %s; its line in %s has the prefix %s\n' \
        "${KEY_OWNER}" "${OPERATOR_KEY}" "${API_KEYS_FILE}" "${prefix}"
}

# finish_interrupted_replacement: completes or undoes what a run of create_api_key left when it was stopped, for the
# operator who runs this one. A staged key whose line api-keys holds was stopped after api-keys was replaced: it is
# the key that line accepts, so it is published. Any other staged key was stopped before that: api-keys still holds
# the line of the operator's published key, and the staged one is removed.
finish_interrupted_replacement() {
    local staged line
    staged="$(as_operator "${READ_STAGED}" 2> /dev/null)" || return 0
    if line="$(key_line "${staged}")" && [[ -e "${API_KEYS_FILE}" ]] && grep -qFx -- "${line}" "${API_KEYS_FILE}"; then
        as_operator "${PUBLISH_KEY}" \
            || die "${OPERATOR_KEY%/*}/.api-key.new is the key ${API_KEYS_FILE} accepts for ${KEY_OWNER} and could
  not be renamed to api-key; rename it as ${KEY_OWNER}"
        printf 'install.sh: an earlier run stopped before it published the API key of %s; %s holds it now\n' \
            "${KEY_OWNER}" "${OPERATOR_KEY}"
    else
        as_operator "${DISCARD_KEY}" || die "${OPERATOR_KEY%/*}/.api-key.new could not be removed"
        printf 'install.sh: removed a staged API key of %s that %s does not hold; an earlier run stopped before it\n' \
            "${KEY_OWNER}" "${API_KEYS_FILE}"
        printf '            replaced that file, so the key in %s is unchanged\n' "${OPERATOR_KEY}"
    fi
}

if [[ ! -e "${SESSION_KEY_FILE}" ]]; then
    head -c 32 /dev/urandom | write_secret "${SESSION_KEY_FILE}" 32 \
        || die "the session key could not be drawn from /dev/urandom into ${SESSION_KEY_FILE}"
    printf 'install.sh: created the session key %s\n' "${SESSION_KEY_FILE}"
fi
finish_interrupted_replacement
if [[ "${new_api_key}" == yes || ! -e "${API_KEYS_FILE}" ]]; then
    create_api_key
fi

# ask_system_trust: system_trust becomes yes or no, from the terminal. A scratch install asks where the test says so.
ask_system_trust() {
    local default=yes choices='[Y/n]' answer
    if [[ "${keeps_root}" == yes ]]; then
        default=no choices='[y/N]'
    fi
    if [[ -n "${root}" && -z "${ATR_WEB_INSTALL_ASK:-}" ]] || ! { : < /dev/tty; } 2> /dev/null; then
        system_trust=no
        return 0
    fi
    while :; do
        printf '\nTrust this certificate on this computer, for websites only, so browsers show no warning? %s ' \
            "${choices}" > /dev/tty
        # An end of input is no answer, and the store stays as it is.
        IFS= read -r answer < /dev/tty || { system_trust=no && return 0; }
        case "${answer,,}" in
            '') system_trust="${default}" && return 0 ;;
            y | yes) system_trust=yes && return 0 ;;
            n | no) system_trust=no && return 0 ;;
        esac
    done
}

# trust_step: asked after a first certificate alone. An update says nothing new about the store, and an explicit
# --system-trust is followed on any run. A refusal does not undo the install.
trust_step() {
    if [[ "${system_trust}" == ask ]]; then
        if [[ "${certificate_step}" == generate ]]; then
            ask_system_trust
        else
            system_trust=no
        fi
    fi
    if [[ "${system_trust}" == yes ]]; then
        cert trust || printf 'install.sh: this computer does not trust the certificate yet, see the message above. The install itself continues\n' >&2
    fi
}

if [[ -n "${root}" ]]; then
    trust_step
    printf 'install.sh: installed under %s; host steps skipped\n' "${root}"
    exit 0
fi

systemd-sysusers /etc/sysusers.d/atr-web.conf
systemd-tmpfiles --create /etc/tmpfiles.d/atr-web.conf
# Transition: after tmpfiles has made the two directories and given them the group.
regroup_captures /var/lib/atr-web/snapshots atr-web-snapshots \
    || die "the captures under /var/lib/atr-web/snapshots could not be given the group atr-web-snapshots, which
  atr-web-eye.service reads them through; the files, the units and the secrets are installed. Run install.sh again"

# The directories the apps share take their own label alone, and the label goes down only into the paths this run
# installs: what another app keeps beside ATR Web Eye's directory is not this run's to relabel.
# The log directory is the service's, so root does not walk into it: a file takes its directory's type when it is created.
restorecon -F -- "${APP_SHARED}" "${ETC_SHARED}" /var/lib/atr-web "${LOG_SHARED}" "${LOG_SHARED}/eye"
restorecon -RF -- "${APP}" "${LIBEXEC}" "${ETC}" /etc/sysusers.d/atr-web.conf /etc/tmpfiles.d/atr-web.conf \
    /var/lib/atr-web/snapshots
for unit in "${UNITS[@]}"; do
    restorecon -F -- "${UNIT_DIR}/${unit}"
done
systemctl daemon-reload

# get_unusable_parent <snapshot root>: the snapshot root, or its reports/, where one is a link or not a directory,
# under which atr-web-collector.sh writes no report; nothing where both are directories, or reports/ is absent.
get_unusable_parent() {
    local path
    for path in "$1" "$1/reports"; do
        if [[ -L "${path}" || (-e "${path}" && ! -d "${path}") ]]; then
            printf '%s\n' "${path}"
            return 0
        fi
    done
}

# get_collection_state <snapshot root> <report>: what atr-web-collector.sh finds of the report, by its rules:
#   collected    the collector publishes over it: `current` is a link whose text is an id alone, naming a capture
#                directory of the report, and at most one capture is newer
#   uncollected  no capture and no current, which the collector starts
#   damaged      a form the collector refuses and leaves as it is: captures and no current, a current of another form,
#                a .current.tmp that is not a link, more than one capture newer than current, or a report directory
#                that is a link or not a directory
#   unreadable   the report's directory or its link could not be read
#   parent       the snapshot root or its reports/ is a link or not a directory (get_unusable_parent)
# The link's text is read with a character after it: a command substitution drops the line feeds a text ends with.
get_collection_state() {
    local dir="$1/reports/$2" target current_id="" listing id newer=0
    if [[ -n "$(get_unusable_parent "$1")" ]]; then
        printf 'parent\n'
        return 0
    fi
    if [[ ! -e "${dir}" && ! -L "${dir}" ]]; then
        printf 'uncollected\n'
        return 0
    fi
    if [[ -L "${dir}" || ! -d "${dir}" || (-e "${dir}/.current.tmp" && ! -L "${dir}/.current.tmp") ]]; then
        printf 'damaged\n'
        return 0
    fi
    if [[ -L "${dir}/current" ]]; then
        if ! target="$(find "${dir}/current" -maxdepth 0 -printf '%l.')"; then
            printf 'unreadable\n'
            return 0
        fi
        if [[ "${target}" =~ ^([0-9]{8}T[0-9]{6}Z)[.]$ ]]; then
            current_id="${BASH_REMATCH[1]}"
        fi
        if [[ -z "${current_id}" || ! -d "${dir}/${current_id}" || -L "${dir}/${current_id}" ]]; then
            printf 'damaged\n'
            return 0
        fi
    elif [[ -e "${dir}/current" ]]; then
        printf 'damaged\n'
        return 0
    fi
    if ! listing="$(find "${dir}" -mindepth 1 -maxdepth 1 -type d -regextype posix-extended \
        -regex '.*/[0-9]{8}T[0-9]{6}Z' -printf '%f\n')"; then
        printf 'unreadable\n'
        return 0
    fi
    if [[ -z "${current_id}" ]]; then
        if [[ -n "${listing}" ]]; then printf 'damaged\n'; else printf 'uncollected\n'; fi
        return 0
    fi
    while IFS= read -r id; do
        if ((10#${id:0:8}${id:9:6} > 10#${current_id:0:8}${current_id:9:6})); then
            newer=$((newer + 1))
        fi
    done <<< "${listing}"
    if ((newer > 1)); then printf 'damaged\n'; else printf 'collected\n'; fi
}

# remaining_steps: what a host install prints last, the commands that remain and the ones that check the run. It
# does not change a file or start a unit. It is a function so that tests/packaging/install.sh, where no case runs
# a host install to its end, calls it against a scratch certificate directory.
trust_step

remaining_steps() {
    # The selected pair: its root, where it has one, is what curl and the browsers below trust. A DNS name of the
    # certificate that does not resolve here is a hint, not a failure: the test that counts is the HTTPS request
    # from the client that uses the name, and /etc/hosts is the operator's.
    local selected cacert="" name
    selected="$(cert state 2> /dev/null | head -n 1)"
    selected="${selected#pair }"
    if [[ -f "${CERT_DIR}/${selected%.cert}-ca.pem" ]]; then
        cacert="--cacert ${CERT_DIR}/${selected%.cert}-ca.pem "
    fi
    while IFS= read -r name; do
        getent hosts "${name}" > /dev/null || printf 'install.sh: %s, a name of %s, does not resolve on this host\n' \
            "${name}" "${selected}"
    done < <(openssl x509 -in "${CERT_DIR}/${selected}" -noout -ext subjectAltName 2> /dev/null | tr ',' '\n' \
        | sed -n 's/^ *DNS://p')

    # The operator pastes the lines below into a shell of their own account, so each command that needs root carries
    # sudo, as docs/install.md has it. journalctl is one of them: for an account outside the journal's groups it
    # prints that account's entries alone, which reads as "no warning" when the units logged one.
    # A report the collector refuses is named here, with the move that keeps its captures: flock(1) on the collector's
    # lock waits for a collection that holds it, and the date names a destination no earlier move took. The next
    # collection then starts the report again. The reports are judged under that lock, since a collection passes
    # through forms the collector refuses from another writer (a first capture between its two renames); while
    # a collection holds it, none is judged, and the collector's journal names a report it refuses. A snapshot
    # directory or reports/ that is a link or not a directory is named alone: no report is collected under it, and
    # a move of a report through it would move another tree.
    local report uncollected=no parent lock_fd="" lock_status=0
    if exec {lock_fd}>> "${COLLECTOR_LOCK}"; then
        flock -n -E 75 "${lock_fd}" || lock_status=$?
    else
        lock_status=1
    fi
    parent="$(get_unusable_parent /var/lib/atr-web/snapshots)"
    if ((lock_status == 75)); then
        printf 'install.sh: a collection is running, and the reports are not judged; sudo journalctl -u atr-web-collector.service names a report it refuses\n'
    elif ((lock_status != 0)); then
        printf 'install.sh: the collector'\''s lock %s could not be taken, and the reports are not judged\n' \
            "${COLLECTOR_LOCK}"
    elif [[ -n "${parent}" ]]; then
        printf 'install.sh: %s is a link or not a directory, and the collector writes no report under it\n' \
            "${parent}"
    else
        for report in layout post-upgrade assets status audit; do
            case "$(get_collection_state /var/lib/atr-web/snapshots "${report}")" in
                uncollected) uncollected=yes ;;
                damaged)
                    printf 'install.sh: the collector does not publish over /var/lib/atr-web/snapshots/reports/%s, a form it did not write;\n' \
                        "${report}"
                    # The operator's shell runs the date.
                    # shellcheck disable=SC2016
                    printf '            sudo flock %s mv -T /var/lib/atr-web/snapshots/reports/%s "/var/lib/atr-web/set-aside-%s-$(date +%%Y%%m%%dT%%H%%M%%S)"\n' \
                        "${COLLECTOR_LOCK}" "${report}" "${report}"
                    printf '            keeps its captures, and the next collection starts the report again\n'
                    ;;
                unreadable)
                    printf 'install.sh: /var/lib/atr-web/snapshots/reports/%s could not be read, and the collector refuses it\n' \
                        "${report}"
                    ;;
            esac
        done
    fi
    if [[ -n "${lock_fd}" ]]; then
        exec {lock_fd}>&-
    fi
    printf '\nInstalled. Remaining steps:\n'
    if [[ "${label_port}" == no ]]; then
        printf '  (tcp/%s was not labelled: sudo semanage port -l | grep -w %s shows its type, and no line means\n' \
            "${PORT}" "${PORT}"
        printf '   unreserved_port_t, which an ATR agent session may connect to)\n'
    fi
    # Transition: the units of an install under the atr-webui names are disabled first.
    earlier_units_step "${UNIT_DIR}"
    # Transition: a pair under the replaced name is generated again before the service starts.
    replaced_name_step "${CERT_DIR}" "${selected}"
    printf '  sudo systemctl enable --now atr-web-eye.socket atr-web-collector.timer\n'
    if systemctl is-active --quiet atr-web-eye.service; then
        printf '  sudo systemctl restart atr-web-eye.service  # loads this build, the keys and the certificates in %s\n' \
            "${ETC}"
    fi
    if [[ "${uncollected}" == yes ]]; then
        printf '  sudo systemctl start atr-web-collector.service  # the first capture of each report\n'
    fi
    if [[ "${selected}" == 0-self-signed.cert && -d "${root}/etc/pki/ca-trust/source" \
        && ! -e "${root}/etc/pki/ca-trust/source/atr-web-eye-ca.pem" ]]; then
        printf '  sudo %s trust  # browsers on this computer then show no warning\n' "${INSTALLED_CERT_SCRIPT}"
    fi
    printf '\nThen check the host run:\n'
    printf '  curl -s %shttps://atr-eye.localhost:%s/up\n' "${cacert}" "${PORT}"
    # The key reaches curl as a header file on a file descriptor: a key in curl's arguments would be readable by other
    # accounts while curl runs.
    printf "  curl -s %s-H @<(sed 's/^/X-Api-Key: /' ~/.config/atr-web/eye/api-key) https://atr-eye.localhost:%s/api/overview\n" \
        "${cacert}" "${PORT}"
    printf '                                                 # as the operator, not root: the reports, and 401 without the header\n'
    printf '  sudo %s check   # the pair, and an openssl s_client line that verifies the connection\n' \
        "${INSTALLED_CERT_SCRIPT}"
    printf '  systemd-analyze security atr-web-eye.service  # the exposure rating, about 0.6\n'
    printf '  sudo journalctl -b -p warning -u atr-web-eye.socket -u atr-web-eye.service -u atr-web-collector.service\n'
    printf '                                                 # the requests that were refused, such as a 401, and no\n'
    printf '                                                 # other line at warning or above, no EPERM\n'
    printf '  sudo ls -l /var/log/atr-web/eye               # atr-web-eye-<date>.log, 0640 atr-web-eye:atr-web-logs\n'
    # The audit log also holds "granted" records, which an auditallow rule writes for an access it permits.
    printf '  sudo ausearch -m AVC -ts recent | grep denied  # no line that names dotnet or atr-web\n'
}
remaining_steps
