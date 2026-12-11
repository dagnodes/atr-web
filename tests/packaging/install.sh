#!/usr/bin/env bash
# SPDX-License-Identifier: MIT
# Runs packaging/install.sh with --root against a scratch root and a stub publish directory: the files land at their
# paths and modes, a second run replaces the application directory whole, and a missing build or a missing root
# stops the script before it writes. The host steps (sysusers, tmpfiles, semanage, restorecon, systemctl) are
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

mode_is() { [[ -e "$2" && "$(stat -c '%a' "$2")" == "$1" ]]; }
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
check "install.sh exits 0 under --root" bash "${INSTALL}" --root "${root}" --publish "${publish}"
app="${root}/usr/local/lib/atr-webui"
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
check "a second run exits 0" bash "${INSTALL}" --root "${root}" --publish "${publish}"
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
