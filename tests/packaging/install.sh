#!/usr/bin/env bash
# SPDX-License-Identifier: MIT
# Runs packaging/install.sh with --root against a scratch root and a stub publish directory: the files land at their
# paths and modes, a second run replaces the application directory whole, and a missing build or a missing root
# stops the script before it writes. The scratch root is hostile on purpose (set-group-ID, a default ACL that opens
# new files to everyone, a umask of 077 and then 000), so the mode checks hold only if install.sh sets its modes. The
# first run creates the session key and an API key, a second run keeps both, --new-api-key replaces the
# operator's key alone, a run stopped in the middle of that replacement is finished or undone by the next run, and
# a second install.sh does not run beside the first. The host steps (sysusers, tmpfiles, semanage, restorecon, systemctl) are skipped under --root
# and are the operator's acceptance run, as is the key file written through runuser. Changes nothing outside its
# scratch directory.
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

# A scratch install names its key after the account that ran sudo, as a host install does; the test fixes the name.
export SUDO_USER=operator
root="${scratch}/root"
first_run() { install_under 077 --root "${root}" --publish "${publish}" > "${scratch}/first-run" 2>&1; }
check "install.sh exits 0 under --root and a umask of 077" first_run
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

# The secrets of the first run: the session key, the key file's one line, and the operator's key that line is the
# hash of. ${root}/root stands in for the operator's home under --root.
etc="${root}/etc/atr-webui"
operator_key="${root}/root/.config/atr-webui/api-key"
readonly KEY_FORM='^atr\.[0-9a-f]{8}\.[A-Za-z0-9_-]{64}$' LINE_FORM='^operator [0-9a-f]{8} [0-9a-f]{64}$'
# line_matches_key: the one line of api-keys is "operator", the prefix of the operator's key and that key's SHA-256.
line_matches_key() {
    local key
    key="$(< "${operator_key}")"
    [[ "$(< "${etc}/api-keys")" == "operator ${key:4:8} $(printf '%s' "${key}" | sha256sum | cut -d' ' -f1)" ]]
}
check "the secrets directory is 0700" mode_is 700 "${etc}"
check "the session key is 0600" mode_is 600 "${etc}/session-key"
check "the session key is 32 bytes" test "$(stat -c '%s' "${etc}/session-key")" = 32
check "the key file is 0600" mode_is 600 "${etc}/api-keys"
check "the key file holds one line, 'name prefix sha256'" grep -Eqx -- "${LINE_FORM}" "${etc}/api-keys"
check "the key file holds nothing else" test "$(wc -l < "${etc}/api-keys")" = 1
check "the operator's key is 0600" mode_is 600 "${operator_key}"
check "the operator's key directory is 0700" mode_is 700 "${operator_key%/*}"
check "the operator's key is atr.<prefix>.<secret>" grep -Eqx -- "${KEY_FORM}" "${operator_key}"
check "the key file's line is the hash of the operator's key" line_matches_key
check "the run names the key's path and does not print the key" \
    grep -q -- "wrote an API key for operator to ${operator_key}" "${scratch}/first-run"
key_secret="$(cut -d. -f3 "${operator_key}")"
check "no part of the run's output is the key" fails grep -qF -- "${key_secret}" "${scratch}/first-run"
check "no temporary file is left beside a secret" \
    test -z "$(find "${etc}" "${operator_key%/*}" -name '.*' -type f -print -quit)"
cp -- "${etc}/session-key" "${scratch}/session-key.first"
cp -- "${etc}/api-keys" "${scratch}/api-keys.first"
cp -- "${operator_key}" "${scratch}/api-key.first"

printf 'old' > "${app}/Retired.dll"
check "a second run exits 0 under a umask of 000" install_under 000 --root "${root}" --publish "${publish}"
check "a second run keeps the session key" cmp -s "${etc}/session-key" "${scratch}/session-key.first"
check "a second run keeps the key file" cmp -s "${etc}/api-keys" "${scratch}/api-keys.first"
check "a second run keeps the operator's key" cmp -s "${operator_key}" "${scratch}/api-key.first"
check "the secrets are 0600 in a 0700 directory after both runs" \
    test "$(stat -c '%a' "${etc}" "${etc}/session-key" "${etc}/api-keys" "${operator_key}" | tr '\n' ' ')" = "700 600 600 600 "
check "every installed directory is 0755 after both runs" only_mode 0755 d "${app}" "${libexec}"
check "every application file is 0644 after both runs" only_mode 0644 f "${app}"
check "the units and the configuration files are 0644 after both runs" only_mode 0644 f \
    "${root}/etc/systemd/system" "${root}/etc/sysusers.d" "${root}/etc/tmpfiles.d"
check "a second run removes a file the build no longer ships" absent "${app}/Retired.dll"
check "a second run leaves no staging directory" \
    test -z "$(find "${root}/usr/local/lib" -maxdepth 1 -name '.atr-webui.*' -print -quit)"

# The two steps that depend on the host's policy, the module and the port label, against stubs: each has to stop
# install.sh before it installs a file or runs another host step. A user namespace gives the script the root it asks
# for and no way to write the real host; as real root the checks are skipped, since a stub that failed to take effect
# would install for real.
if ((EUID != 0)) && unshare -r true 2> /dev/null; then
    stubs="${scratch}/stubs"
    mkdir "${stubs}"
    # semodule -l lists what ${scratch}/modules holds; semodule -i records the call and fails when told to.
    cat > "${stubs}/semodule" <<STUB
#!/usr/bin/env bash
if [[ "\$1" == -l ]]; then cat "${scratch}/modules"; exit 0; fi
printf '%s\\n' "\$*" >> "${scratch}/semodule-calls"
[[ ! -e "${scratch}/semodule-fails" ]]
STUB
    cat > "${stubs}/semanage" <<'STUB'
#!/usr/bin/env bash
[[ "$*" == "port -l -C" ]] && exit 0
printf 'ValueError: Type nginx_upstream_port_t is invalid, must be a port type\n' >&2
exit 1
STUB
    for tool in restorecon systemd-sysusers systemd-tmpfiles systemctl; do
        printf '#!/usr/bin/env bash\n: > "%s/host-step-ran"\n' "${scratch}" > "${stubs}/${tool}"
    done
    chmod 755 "${stubs}"/*
    # host_run: install.sh as the namespace's root with the stubs first on PATH; its output goes to ${scratch}/out.
    host_run() {
        PATH="${stubs}:${PATH}" unshare -r bash "${INSTALL}" --publish "${publish}" > "${scratch}/out" 2>&1
    }

    printf 'nginx_upstream\n' > "${scratch}/modules"
    check "a port label semanage refuses stops install.sh" fails host_run
    check "the refusal says that no file was installed" grep -q 'no file was installed' "${scratch}/out"
    check "the refusal names --no-port-label" grep -q -- '--no-port-label' "${scratch}/out"
    check "a module that is already loaded is not loaded again" absent "${scratch}/semodule-calls"
    check "the refused run ran no host step" absent "${scratch}/host-step-ran"

    : > "${scratch}/modules"
    : > "${scratch}/semodule-fails"
    check "a module that does not load stops install.sh" fails host_run
    check "the missing module is loaded from selinux/policy" \
        grep -q -- '-i .*/selinux/policy/nginx_upstream.cil' "${scratch}/semodule-calls"
    check "that refusal says that nothing was installed" grep -q 'nothing was installed' "${scratch}/out"
    check "that refused run ran no host step" absent "${scratch}/host-step-ran"
else
    printf 'skip  the module and port-label refusals: need a user namespace and a non-root caller\n'
fi
# --new-api-key: the operator's line is replaced, so the previous key is revoked, and another operator's line, a
# comment and the session key stay.
other_line="colleague 0a1b2c3d $(printf 'x' | sha256sum | cut -d' ' -f1)"
printf '# keys of this host\n%s\n' "${other_line}" >> "${etc}/api-keys"
check "--new-api-key exits 0" install_under 022 --root "${root}" --publish "${publish}" --new-api-key
check "the operator's key is a new one" fails cmp -s "${operator_key}" "${scratch}/api-key.first"
check "the new key is atr.<prefix>.<secret>, 0600" \
    test "$(grep -Ecx -- "${KEY_FORM}" "${operator_key}") $(stat -c '%a' "${operator_key}")" = "1 600"
check "the operator's previous line is gone" fails grep -qFx -- "$(< "${scratch}/api-keys.first")" "${etc}/api-keys"
check "the operator has one line" test "$(grep -Ec -- '^operator ' "${etc}/api-keys")" = 1
new_key="$(< "${operator_key}")"
check "that line is the hash of the new key" grep -qFx -- \
    "operator ${new_key:4:8} $(printf '%s' "${new_key}" | sha256sum | cut -d' ' -f1)" "${etc}/api-keys"
check "another operator's line stays" grep -qFx -- "${other_line}" "${etc}/api-keys"
check "a comment stays" grep -qFx -- '# keys of this host' "${etc}/api-keys"
check "the key file is still 0600" mode_is 600 "${etc}/api-keys"
check "--new-api-key keeps the session key" cmp -s "${etc}/session-key" "${scratch}/session-key.first"

# A run that cannot finish the key file leaves the pair as it was: the operator's key still matches its line, and
# the new key that was staged beside it is gone. Root reads a file of any mode, so the case needs another caller.
if ((EUID != 0)); then
    cp -- "${etc}/api-keys" "${scratch}/api-keys.second"
    cp -- "${operator_key}" "${scratch}/api-key.second"
    chmod 0000 "${etc}/api-keys"
    check "--new-api-key stops when the key file cannot be read" \
        fails install_under 022 --root "${root}" --publish "${publish}" --new-api-key
    chmod 0600 "${etc}/api-keys"
    check "the stopped run left the key file" cmp -s "${etc}/api-keys" "${scratch}/api-keys.second"
    check "the stopped run left the operator's key" cmp -s "${operator_key}" "${scratch}/api-key.second"
    check "the stopped run left no staged key" absent "${operator_key%/*}/.api-key.new"
else
    printf 'skip  the key file that cannot be read: root reads it\n'
fi

# A replacement that is interrupted. ATR_WEBUI_INSTALL_STOP_AFTER makes a scratch install exit where a host
# install could be stopped; the next run, without --new-api-key, has to leave a key that its line accepts.
# pair_holds <etc> <key file>: the directory's api-keys holds the operator's line for the key in the file.
pair_holds() {
    local key
    key="$(< "$2")"
    grep -qFx -- "operator ${key:4:8} $(printf '%s' "${key}" | sha256sum | cut -d' ' -f1)" "$1/api-keys"
}
staged="${operator_key%/*}/.api-key.new"
# stopped_run <step> <install.sh argument...>
stopped_run() {
    local step="$1"
    shift
    ATR_WEBUI_INSTALL_STOP_AFTER="${step}" bash "${INSTALL}" "$@"
}
check "the pair holds before the interruptions" pair_holds "${etc}" "${operator_key}"

cp -- "${etc}/api-keys" "${scratch}/api-keys.third"
cp -- "${operator_key}" "${scratch}/api-key.third"
check "a replacement stopped after the key was staged exits non-zero" \
    fails stopped_run stage --root "${root}" --publish "${publish}" --new-api-key
check "that stop left the key file" cmp -s "${etc}/api-keys" "${scratch}/api-keys.third"
check "that stop left the operator's key" cmp -s "${operator_key}" "${scratch}/api-key.third"
check "that stop left a staged key, 0600" mode_is 600 "${staged}"
check "the next run exits 0" install_under 022 --root "${root}" --publish "${publish}"
check "the next run removed the staged key" absent "${staged}"
check "the next run kept the operator's key" cmp -s "${operator_key}" "${scratch}/api-key.third"
check "the next run kept the key file" cmp -s "${etc}/api-keys" "${scratch}/api-keys.third"

check "a replacement stopped after the key file was replaced exits non-zero" \
    fails stopped_run api-keys --root "${root}" --publish "${publish}" --new-api-key
check "that stop replaced the operator's line" fails cmp -s "${etc}/api-keys" "${scratch}/api-keys.third"
check "that stop left the operator's previous key published" cmp -s "${operator_key}" "${scratch}/api-key.third"
check "the published key is the one the key file no longer holds" fails pair_holds "${etc}" "${operator_key}"
check "the staged key is the one the key file holds" pair_holds "${etc}" "${staged}"
check "the next run exits 0 and says what it finished" \
    grep -q 'an earlier run stopped before it published the API key of operator' \
    <(install_under 022 --root "${root}" --publish "${publish}" 2>&1)
check "the next run published the staged key" pair_holds "${etc}" "${operator_key}"
check "the published key is the new one, 0600" \
    test "$(cmp -s "${operator_key}" "${scratch}/api-key.third" || echo new) $(stat -c '%a' "${operator_key}")" = "new 600"
check "no staged key is left" absent "${staged}"
check "another operator's line survived both interruptions" grep -qFx -- "${other_line}" "${etc}/api-keys"

# The same stop on a first install, where the staged key is the only copy of the key the file accepts.
first="${scratch}/first"
check "a first install stopped after the key file was written exits non-zero" \
    fails stopped_run api-keys --root "${first}" --publish "${publish}"
check "that install has a key file and no published key" \
    test -s "${first}/etc/atr-webui/api-keys" -a ! -e "${first}/root/.config/atr-webui/api-key"
check "the next run exits 0" install_under 022 --root "${first}" --publish "${publish}"
check "the next run published the key the file accepts" \
    pair_holds "${first}/etc/atr-webui" "${first}/root/.config/atr-webui/api-key"
check "the key file still holds one line" test "$(wc -l < "${first}/etc/atr-webui/api-keys")" = 1

# Two installs at once: the second finds the lock the first holds on the root and does not change a file.
cp -- "${etc}/api-keys" "${scratch}/api-keys.fourth"
# locked_run: install.sh while this shell holds the lock a running install.sh would hold.
# File descriptor 8 is the root directory, opened to hold its lock and never read.
# shellcheck disable=SC2094
locked_run() {
    (
        flock -n 8 || exit 3
        bash "${INSTALL}" --root "${root}" --publish "${publish}" --new-api-key
    ) 8< "${root}" > "${scratch}/locked-run" 2>&1
}
check "a second install.sh beside a running one is refused" fails locked_run
check "the refusal names the running install" grep -q 'another install.sh is running' "${scratch}/locked-run"
check "the refused run changed no key" cmp -s "${etc}/api-keys" "${scratch}/api-keys.fourth"
check "the lock is released when its holder ends" install_under 022 --root "${root}" --publish "${publish}"

# A key file the operator emptied to revoke every key is not a missing one: the run leaves it, and the service does
# not start until --new-api-key.
: > "${etc}/api-keys"
check "a run without --new-api-key leaves an emptied key file empty" \
    install_under 022 --root "${root}" --publish "${publish}"
check "the emptied key file is still empty" test ! -s "${etc}/api-keys"

unnamed="${scratch}/unnamed"
check "an account name that cannot name a key is refused" \
    fails env SUDO_USER='ope rator' bash "${INSTALL}" --root "${unnamed}" --publish "${publish}"
check "that refused run wrote nothing" absent "${unnamed}"

check "--no-port-label is accepted" bash "${INSTALL}" --root "${scratch}/unlabelled" --publish "${publish}" --no-port-label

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
