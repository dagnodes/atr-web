#!/usr/bin/env bash
# SPDX-License-Identifier: MIT
# Runs packaging/install.sh with --root against a scratch root and a stub publish directory: the files land at their
# paths and modes, a second run replaces the application directory whole, and a missing build or a missing root
# stops the script before it writes. The scratch root is hostile on purpose (set-group-ID, a default ACL that opens
# new files to everyone, a umask of 077 and then 000), so the mode checks hold only if install.sh sets its modes. The host steps (sysusers, tmpfiles, semanage, restorecon, systemctl) are
# skipped under --root and are the operator's acceptance run. Changes nothing outside its scratch directory.
#
#   tests/packaging/install.sh
set -euo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
readonly INSTALL="${here}/../../packaging/install.sh"
scratch="$(mktemp -d)"
readonly scratch
trap 'rm -rf -- "${scratch}"' EXIT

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

# What a host can hand an installed path besides the script's own modes: a set-group-ID parent, and a default ACL,
# under which a new file takes its mode from the ACL and not from the umask.
chmod g+s "${scratch}"
if command -v setfacl > /dev/null; then
    setfacl -d -m u::rwx,g::rwx,o::rwx "${scratch}"
fi

# install_under <umask> <install.sh argument...>
install_under() {
    local mask="$1"
    shift
    (umask "${mask}" && bash "${INSTALL}" "$@")
}

# mode_is compares the whole mode, so a set-group-ID bit left on a directory (2755) fails a 755 check.
mode_is() { [[ -e "$2" && "$(stat -c '%a' "$2")" == "$1" ]]; }
# only_mode <mode> <type> <dir...>: no entry of that type under the directories has another mode.
only_mode() {
    local mode="$1" type="$2"
    shift 2
    [[ -z "$(find "$@" -type "${type}" ! -perm "${mode}" -print -quit)" ]]
}
absent() { [[ ! -e "$1" ]]; }
fails() { ! "$@" > /dev/null 2>&1; }

publish="${scratch}/publish"
mkdir -p "${publish}/wwwroot/media"
printf 'dll' > "${publish}/ATR.WebUI.dll"
printf '<html></html>' > "${publish}/wwwroot/index.html"
printf 'png' > "${publish}/wwwroot/media/logo.png"
chmod 0700 "${publish}/wwwroot/media"
chmod 0600 "${publish}/ATR.WebUI.dll"

root="${scratch}/root"
check "install.sh exits 0 under --root and a umask of 077" \
    install_under 077 --root "${root}" --publish "${publish}"
app="${root}/usr/local/lib/atr-webui"
libexec="${root}/usr/local/libexec/atr-webui"
check "the application directory is 0755" mode_is 755 "${app}"
check "the collector's directory is 0755" mode_is 755 "${libexec}"
check "the backend is in place, 0644" mode_is 644 "${app}/ATR.WebUI.dll"
check "the client is in place, 0644" mode_is 644 "${app}/wwwroot/media/logo.png"
check "a published directory is 0755" mode_is 755 "${app}/wwwroot/media"
check "the collector is 0755" mode_is 755 "${root}/usr/local/libexec/atr-webui/atr-webui-snapshot.sh"
for unit in atr-webui.socket atr-webui.service atr-webui-snapshot.service atr-webui-snapshot.timer; do
    check "${unit} is installed, 0644" mode_is 644 "${root}/etc/systemd/system/${unit}"
done
check "sysusers.d/atr-webui.conf is installed, 0644" mode_is 644 "${root}/etc/sysusers.d/atr-webui.conf"
check "tmpfiles.d/atr-webui.conf is installed, 0644" mode_is 644 "${root}/etc/tmpfiles.d/atr-webui.conf"

printf 'old' > "${app}/Retired.dll"
check "a second run exits 0 under a umask of 000" install_under 000 --root "${root}" --publish "${publish}"
check "every installed directory is 0755 after both runs" only_mode 0755 d "${app}" "${libexec}"
check "every application file is 0644 after both runs" only_mode 0644 f "${app}"
check "the units and the configuration files are 0644 after both runs" only_mode 0644 f \
    "${root}/etc/systemd/system" "${root}/etc/sysusers.d" "${root}/etc/tmpfiles.d"
check "a second run removes a file the build no longer ships" absent "${app}/Retired.dll"
check "a second run leaves no staging directory" \
    test -z "$(find "${root}/usr/local/lib" -maxdepth 1 -name '.atr-webui.*' -print -quit)"

rm "${publish}/wwwroot/index.html"
fresh="${scratch}/fresh"
check "a publish directory without the client is refused" \
    fails bash "${INSTALL}" --root "${fresh}" --publish "${publish}"
check "the refused run wrote nothing" absent "${fresh}"
check "an unknown argument is refused" fails bash "${INSTALL}" --root "${fresh}" --force
if ((EUID != 0)); then
    check "a run without root and without --root is refused" fails bash "${INSTALL}" --publish "${publish}"
fi

if ((failures > 0)); then
    printf '%d check(s) failed\n' "${failures}" >&2
    exit 1
fi
printf 'all checks passed\n'
