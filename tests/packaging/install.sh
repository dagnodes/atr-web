#!/usr/bin/env bash
# SPDX-License-Identifier: MIT
# Runs packaging/install.sh with --root against a scratch root and a stub publish directory: the files land at their
# paths and modes, a second run replaces the application directory whole, and a missing build or a missing root
# stops the script before it writes. The scratch root is hostile on purpose (set-group-ID, a default ACL that opens
# new files to everyone, a umask of 077 and then 000), so the mode checks hold only if install.sh sets its modes. The
# first run creates the session key and an API key, a second run keeps both, --new-api-key replaces the
# operator's key alone, a run stopped in the middle of that replacement is finished or undone by the next run, and
# a second install.sh does not run beside the first. The certificate step: a first install generates the set and
# names it DagNodes WEB unless --tls-org and --tls-unit say otherwise, a run with a pair keeps it, an operator's pair is checked and never replaced, an
# emptied directory or leftover files stop the run, a pair that fails its check stops it before the build is
# exchanged, a stopped publication is finished or undone, /etc/atr-web and /etc/atr-web/eye open to 0755 only after
# their entries are private by their own modes or certificates by their content, a file or a link at a path of this
# install stops the run, and a socket drop-in outlasts an install. The host steps (sysusers, tmpfiles,
# semanage, restorecon, systemctl) are skipped under --root and are the operator's acceptance run, as is the key file
# written through runuser. What install.sh prints after those steps is checked twice: remaining_steps is called with
# the host's answers stubbed, and every printed command is read from the script, where each one that needs root
# begins with sudo. Changes nothing outside its scratch directory.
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
    # The command's own output goes to a file, and its last lines follow a FAIL, where they say why.
    if "$@" > "${scratch}/check-output" 2>&1; then
        printf 'ok    %s\n' "${label}"
    else
        printf 'FAIL  %s\n' "${label}"
        tail -n 5 -- "${scratch}/check-output" | sed 's/^/      /'
        failures=$((failures + 1))
    fi
}

# What a host can hand an installed path besides the script's own modes: a set-group-ID parent, and a default ACL,
# under which a new file takes its mode from the ACL and not from the umask.
chmod g+s "${scratch}"
if command -v setfacl > /dev/null; then
    setfacl -d -m u::rwx,g::rwx,o::rwx "${scratch}"
fi

# Every install generates or checks a certificate, which reads the files named *.key it writes. A session whose
# sandbox keeps such files from it can run none of the checks below, so the run says so and stops: status 77 tells
# a gate that nothing ran.
printf 'probe\n' > "${scratch}/probe.key"
if ! head -c1 "${scratch}/probe.key" > /dev/null 2>&1; then
    printf 'skip  every check: this account cannot read the files named *.key it writes\n'
    exit 77
fi
rm -f "${scratch}/probe.key"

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
# into_out <command...>: the command, its output in ${scratch}/out for the checks that read it.
into_out() { "$@" > "${scratch}/out" 2>&1; }

publish="${scratch}/publish"
mkdir -p "${publish}/wwwroot/media"
printf 'dll' > "${publish}/ATR.Web.Eye.dll"
printf '<html></html>' > "${publish}/wwwroot/index.html"
printf 'png' > "${publish}/wwwroot/media/logo.png"
chmod 0700 "${publish}/wwwroot/media"
chmod 0600 "${publish}/ATR.Web.Eye.dll"

# A scratch install names its key after the account that ran sudo, as a host install does; the test fixes the name.
export SUDO_USER=operator
root="${scratch}/root"
readonly TLS=(--tls-org DagNodes --tls-unit TEST --tls-node scratch)
first_run() { install_under 077 --root "${root}" --publish "${publish}" "${TLS[@]}" > "${scratch}/first-run" 2>&1; }
check "install.sh exits 0 under --root and a umask of 077" first_run
app="${root}/usr/local/lib/atr-web/eye"
libexec="${root}/usr/local/libexec/atr-web"
check "the application directory is 0755" mode_is 755 "${app}"
check "the directory above it holds ATR Web Eye's build alone" test "$(ls -A "${root}/usr/local/lib/atr-web")" = eye
check "the collector's directory is 0755" mode_is 755 "${libexec}"
check "the backend is in place, 0644" mode_is 644 "${app}/ATR.Web.Eye.dll"
check "the client is in place, 0644" mode_is 644 "${app}/wwwroot/media/logo.png"
check "a published directory is 0755" mode_is 755 "${app}/wwwroot/media"
check "the collector is 0755" mode_is 755 "${root}/usr/local/libexec/atr-web/atr-web-collector.sh"
for unit in atr-web-eye.socket atr-web-eye.service atr-web-collector.service atr-web-collector.timer; do
    check "${unit} is installed, 0644" mode_is 644 "${root}/etc/systemd/system/${unit}"
done
check "sysusers.d/atr-web.conf is installed, 0644" mode_is 644 "${root}/etc/sysusers.d/atr-web.conf"
check "tmpfiles.d/atr-web.conf is installed, 0644" mode_is 644 "${root}/etc/tmpfiles.d/atr-web.conf"

# The secrets of the first run: the session key, the key file's one line, and the operator's key that line is the
# hash of. ${root}/root stands in for the operator's home under --root.
etc="${root}/etc/atr-web/eye"
operator_key="${root}/root/.config/atr-web/eye/api-key"
readonly KEY_FORM='^atr\.[0-9a-f]{8}\.[A-Za-z0-9_-]{64}$' LINE_FORM='^operator [0-9a-f]{8} [0-9a-f]{64}$'
# line_matches_key: the one line of api-keys is "operator", the prefix of the operator's key and that key's SHA-256.
line_matches_key() {
    local key
    key="$(< "${operator_key}")"
    [[ "$(< "${etc}/api-keys")" == "operator ${key:4:8} $(printf '%s' "${key}" | sha256sum | cut -d' ' -f1)" ]]
}
check "the configuration directory is 0755" mode_is 755 "${etc}"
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
cp -- "${etc}/ws-certs.d/0-self-signed.cert" "${scratch}/leaf.first"

printf 'old' > "${app}/Retired.dll"
check "a second run exits 0 under a umask of 000" install_under 000 --root "${root}" --publish "${publish}"
check "a second run keeps the session key" cmp -s "${etc}/session-key" "${scratch}/session-key.first"
check "a second run keeps the key file" cmp -s "${etc}/api-keys" "${scratch}/api-keys.first"
check "a second run keeps the operator's key" cmp -s "${operator_key}" "${scratch}/api-key.first"
check "the secrets are 0600 in a 0755 directory after both runs" \
    test "$(stat -c '%a' "${etc}" "${etc}/session-key" "${etc}/api-keys" "${operator_key}" | tr '\n' ' ')" = "755 600 600 600 "
check "every installed directory is 0755 after both runs" only_mode 0755 d "${app}" "${libexec}"
check "every application file is 0644 after both runs" only_mode 0644 f "${app}"
check "the units and the configuration files are 0644 after both runs" only_mode 0644 f \
    "${root}/etc/systemd/system" "${root}/etc/sysusers.d" "${root}/etc/tmpfiles.d"
check "a second run removes a file the build no longer ships" absent "${app}/Retired.dll"
check "a second run leaves no staging directory" \
    test -z "$(find "${root}/usr/local/lib/atr-web" -maxdepth 1 -name '.*' -print -quit)"
# The directories the apps share, made under the scratch directory's set-group-ID bit and default ACL.
check "the directory that holds each app's build is 0755 after both runs" mode_is 755 "${root}/usr/local/lib/atr-web"
check "the directory that holds each app's configuration is 0755 after both runs" mode_is 755 "${root}/etc/atr-web"

# An installed build is exchanged for the new one in one step. mv has that as --exchange from coreutils 9.5 (EL10);
# where it does not (EL9), install.sh makes the same system call through python3. A scratch install takes the way
# from ATR_WEB_INSTALL_EXCHANGE_WITH, so both run here whichever this host would choose, and a host with neither
# is refused before the first change.
for way in mv python3; do
    if [[ "${way}" == mv ]] && ! mv --help 2> /dev/null | grep -q -- '--exchange'; then
        printf 'skip  an update exchanged with mv --exchange: this mv does not have the option\n'
        continue
    fi
    if [[ "${way}" == python3 ]] && ! python3 -I -c 'import ctypes; ctypes.CDLL(None).renameat2' 2> /dev/null; then
        printf 'skip  an update exchanged through python3: python3 with ctypes is not on this host\n'
        continue
    fi
    printf 'old' > "${app}/Retired.dll"
    printf 'old' > "${app}/ATR.Web.Eye.dll"
    check "an update exchanged with ${way} exits 0" \
        env ATR_WEB_INSTALL_EXCHANGE_WITH="${way}" bash "${INSTALL}" --root "${root}" --publish "${publish}"
    check "the build exchanged with ${way} is the published one" cmp -s "${app}/ATR.Web.Eye.dll" "${publish}/ATR.Web.Eye.dll"
    check "the build exchanged with ${way} holds no file of the one before" absent "${app}/Retired.dll"
    check "the exchange with ${way} leaves the build directory 0755 and no staging directory" \
        test "$(stat -c '%a' "${app}")" = 755 -a -z "$(find "${root}/usr/local/lib/atr-web" -maxdepth 1 -name '.*' -print -quit)"
done
printf 'previous' > "${app}/Previous.dll"
env ATR_WEB_INSTALL_EXCHANGE_WITH=none bash "${INSTALL}" --root "${root}" --publish "${publish}" \
    > "${scratch}/out" 2>&1 && status=0 || status=$?
check "an update on a host with no way to exchange the build is refused" test "${status}" != 0
check "the refusal names both ways and that the host is unchanged" \
    grep -q 'mv --exchange (coreutils 9.5) or python3 with ctypes.*Nothing was *changed' <(tr '\n' ' ' < "${scratch}/out")
check "the refused update left the build in place" test -f "${app}/Previous.dll"
rm -f -- "${app}/Previous.dll"
check "a first install needs no exchange, and runs on such a host" env ATR_WEB_INSTALL_EXCHANGE_WITH=none \
    bash "${INSTALL}" --root "${scratch}/first-without-exchange" --publish "${publish}" "${TLS[@]}"

# --- The certificate directory ----------------------------------------------------------------------------------------
stopped_before_the_build() { [[ -e "$1/usr/local/lib/atr-web/eye/Previous.dll" ]]; }
certs="${etc}/ws-certs.d"
GEN=0-self-signed
# certificate <root> <command...>: the checkout's certificate script on a scratch root.
readonly CERT_SCRIPT="${here}/../../packaging/atr-web-certificate.sh"
certificate() { bash "${CERT_SCRIPT}" "$2" --root "$1" "${@:3}"; }
check "the first run generated the set" \
    test -f "${certs}/${GEN}.cert" -a -f "${certs}/${GEN}.key" -a -f "${certs}/${GEN}-ca.pem"
check "the certificate directory is 0755" mode_is 755 "${certs}"
check "the generated key is 0600" mode_is 600 "${certs}/${GEN}.key"
check "the generated certificates are 0644" \
    test "$(stat -c '%a' "${certs}/${GEN}.cert" "${certs}/${GEN}-ca.pem" | tr '\n' ' ')" = "644 644 "
check "the certificate script is installed beside the collector, 0755" mode_is 755 "${libexec}/atr-web-certificate.sh"
check "the first run names the root clients trust" grep -qF -- "Clients trust ${certs}/${GEN}-ca.pem" "${scratch}/first-run"
check "the first run checked the pair it generated" grep -q -- "checking ${certs}/${GEN}.cert" "${scratch}/first-run"
check "the service unit loads the certificate directory" \
    grep -qx 'LoadCredential=tls:/etc/atr-web/eye/ws-certs.d' "${root}/etc/systemd/system/atr-web-eye.service"
check "the first set's root carries the organisation and the unit" \
    grep -q 'O=DagNodes, OU=TEST' <(openssl x509 -in "${certs}/${GEN}-ca.pem" -noout -subject -nameopt RFC2253,sep_comma_plus_space,-dn_rev)
check "the second run kept the pair" cmp -s "${certs}/${GEN}.cert" "${scratch}/leaf.first"
install_under 022 --root "${root}" --publish "${publish}" --tls-org Other > "${scratch}/out" 2>&1
check "a --tls- option on a run with a pair is reported as not used" grep -q 'are not used' "${scratch}/out"
check "and the pair stays" cmp -s "${certs}/${GEN}.cert" "${scratch}/leaf.first"

# A drop-in of the socket unit, which install.sh never writes, outlasts an install.
mkdir -p "${root}/etc/systemd/system/atr-web-eye.socket.d"
printf '[Socket]\nListenStream=\nListenStream=127.0.0.1:28626\nListenStream=[::1]:28626\n' \
    > "${root}/etc/systemd/system/atr-web-eye.socket.d/listen.conf"
cp -- "${root}/etc/systemd/system/atr-web-eye.socket.d/listen.conf" "${scratch}/listen.conf"
check "a run with a socket drop-in exits 0" install_under 022 --root "${root}" --publish "${publish}"
check "the drop-in is as it was" cmp -s "${root}/etc/systemd/system/atr-web-eye.socket.d/listen.conf" "${scratch}/listen.conf"

# A first install without the root's organisation and unit takes the defaults.
bare="${scratch}/bare"
check "a first install without --tls-org and --tls-unit exits 0" \
    install_under 022 --root "${bare}" --publish "${publish}" --tls-node scratch
check "its root is named DagNodes WEB" grep -q 'O=DagNodes, OU=WEB, CN=DagNodes WEB (scratch)' \
    <(openssl x509 -in "${bare}/etc/atr-web/eye/ws-certs.d/${GEN}-ca.pem" -noout -subject -nameopt RFC2253,sep_comma_plus_space,-dn_rev)

# The trust step: no question without a terminal, the answer of an option, and the default of each kind of root.
mkdir -p "${bare}/etc/pki/ca-trust/source"
bare_trusted="${bare}/etc/pki/ca-trust/source/atr-web-eye-ca.pem"
check "an update exits 0" install_under 022 --root "${bare}" --publish "${publish}"
check "and does not change the trust store" absent "${bare_trusted}"
check "--system-trust exits 0" install_under 022 --root "${bare}" --publish "${publish}" --system-trust
check "and trusts the root, readable to all" mode_is 644 "${bare_trusted}"
# answered <name> <input> <options...>: a first install on a terminal that script(1) opens, with <input> typed.
answered() {
    local tree="${scratch}/ask-$1" input="$2" command
    shift 2
    mkdir -p "${tree}/etc/pki/ca-trust/source"
    command="$(printf '%q ' env ATR_WEB_INSTALL_ASK=1 bash "${INSTALL}" --root "${tree}" --publish "${publish}" --tls-node n "$@")"
    { sleep 1; printf '%s' "${input}"; } | script -qec "${command} > /dev/null 2>&1" /dev/null > /dev/null
}
trusted_in() { [[ -f "${scratch}/ask-$1/etc/pki/ca-trust/source/atr-web-eye-ca.pem" ]]; }
if command -v script > /dev/null; then
    check "a first install that is answered with Enter exits 0" answered enter $'\n'
    check "and trusts the root" trusted_in enter
    check "one that is answered no exits 0" answered no $'n\n'
    check "and does not trust it" fails trusted_in no
    mkdir -p "${scratch}/vault"
    check "one that keeps the root's key exits 0" answered kept \
        $'a kept root, typed twice\na kept root, typed twice\n\n' --tls-keep-root "${scratch}/vault"
    check "it keeps the key" test "$(find "${scratch}/vault" -name '*.key' | wc -l)" = 1
    check "and Enter does not trust that root" fails trusted_in kept
fi

# A configuration directory without a certificate directory: /etc/atr-web/eye is 0700 and holds the two secrets alone.
keys_only="${scratch}/keys-only"
mkdir -p "${keys_only}/etc/atr-web"
mkdir -m 0700 "${keys_only}/etc/atr-web/eye"
cp -- "${etc}/api-keys" "${etc}/session-key" "${keys_only}/etc/atr-web/eye/"
chmod 0600 "${keys_only}/etc/atr-web/eye/api-keys" "${keys_only}/etc/atr-web/eye/session-key"
check "the upgrade from a build without certificates exits 0" \
    install_under 022 --root "${keys_only}" --publish "${publish}" "${TLS[@]}"
check "the upgrade generated the set" test -f "${keys_only}/etc/atr-web/eye/ws-certs.d/${GEN}.cert"
check "the upgrade opened /etc/atr-web/eye to 0755" mode_is 755 "${keys_only}/etc/atr-web/eye"
check "the upgrade kept the key file" cmp -s "${keys_only}/etc/atr-web/eye/api-keys" "${etc}/api-keys"
check "the upgrade kept the session key" cmp -s "${keys_only}/etc/atr-web/eye/session-key" "${etc}/session-key"

# A file that is private through the directory alone stops the run before the directory opens.
exposed="${scratch}/exposed"
mkdir -p "${exposed}/etc/atr-web"
mkdir -m 0700 "${exposed}/etc/atr-web/eye"
cp -- "${etc}/api-keys" "${etc}/session-key" "${exposed}/etc/atr-web/eye/"
chmod 0600 "${exposed}/etc/atr-web/eye/api-keys" "${exposed}/etc/atr-web/eye/session-key"
printf 'notes\n' > "${exposed}/etc/atr-web/eye/notes.txt"
chmod 0644 "${exposed}/etc/atr-web/eye/notes.txt"
mkdir "${exposed}/etc/atr-web/eye/backup"
exposed_mode="$(stat -c '%a' "${exposed}/etc/atr-web/eye")"
check "a readable file in the private directory stops the run" \
    fails install_under 022 --root "${exposed}" --publish "${publish}" "${TLS[@]}"
install_under 022 --root "${exposed}" --publish "${publish}" "${TLS[@]}" > "${scratch}/out" 2>&1 || true
check "the refusal lists the unexpected directory and the readable file" grep -q 'backup notes.txt' "${scratch}/out"
check "the directory keeps its private mode" mode_is "${exposed_mode}" "${exposed}/etc/atr-web/eye"
check "the refused run installed nothing and generated nothing" \
    test ! -e "${exposed}/usr" -a ! -e "${exposed}/etc/atr-web/eye/ws-certs.d"

# /etc/atr-web, the directory above ATR Web Eye's, opens to 0755 as well. An entry beside ATR Web Eye's directory that
# is private through a 0700 /etc/atr-web alone stops the run, and so does one inside an ATR Web Eye directory that is
# 0755 already; a directory of mode 0700 beside it, as another app's would be before its own install opens it, does
# not.
for case in beside inside sibling; do
    tree="${scratch}/shared-${case}"
    mkdir -p "${tree}/etc"
    mkdir -m 0700 "${tree}/etc/atr-web"
    case "${case}" in
        beside)
            printf 'notes\n' > "${tree}/etc/atr-web/notes.txt"
            chmod 0644 "${tree}/etc/atr-web/notes.txt"
            listed=notes.txt
            ;;
        inside)
            mkdir "${tree}/etc/atr-web/eye"
            chmod 00755 "${tree}/etc/atr-web/eye"
            printf 'notes\n' > "${tree}/etc/atr-web/eye/notes.txt"
            chmod 0644 "${tree}/etc/atr-web/eye/notes.txt"
            listed=notes.txt
            ;;
        sibling)
            mkdir "${tree}/etc/atr-web/admin"
            chmod 00700 "${tree}/etc/atr-web/admin"
            printf 'secret\n' > "${tree}/etc/atr-web/admin/session-key"
            chmod 0644 "${tree}/etc/atr-web/admin/session-key"
            ;;
    esac
    # The mode as made here: the scratch directory's set-group-ID bit is in it.
    tree_mode="$(stat -c '%a' "${tree}/etc/atr-web")"
    install_under 022 --root "${tree}" --publish "${publish}" "${TLS[@]}" > "${scratch}/out" 2>&1 && status=0 || status=$?
    if [[ "${case}" == sibling ]]; then
        check "a private directory beside ATR Web Eye's does not stop the run" test "${status}" = 0
        check "and it stays 0700 in a 0755 /etc/atr-web" \
            test "$(stat -c '%a' "${tree}/etc/atr-web" "${tree}/etc/atr-web/admin" | tr '\n' ' ')" = "755 700 "
    else
        check "a readable file ${case} ATR Web Eye's directory, under a private /etc/atr-web, stops the run" \
            test "${status}" != 0
        check "the ${case} refusal lists it" grep -q -- "private through its mode alone: .*${listed}" "${scratch}/out"
        check "the ${case} tree keeps /etc/atr-web private" mode_is "${tree_mode}" "${tree}/etc/atr-web"
        check "the ${case} run installed nothing" absent "${tree}/usr"
    fi
done

# A key inside ws-certs.d that is private through /etc/atr-web/eye's 0700 alone stops the run before the directory
# opens, as does a readable copy of a key beside a correct pair, and a ws-certs.new another mode than the script's.
mkdir -p "${scratch}/donor/etc/atr-web/eye"
certificate "${scratch}/donor" generate --tls-org Operator --tls-unit OPS > /dev/null
donor="${scratch}/donor/etc/atr-web/eye/ws-certs.d"
for case in readable-key key-copy open-staging; do
    tree="${scratch}/exposed-${case}"
    mkdir -p "${tree}/etc/atr-web"
    mkdir -m 0700 "${tree}/etc/atr-web/eye"
    cp -- "${etc}/api-keys" "${etc}/session-key" "${tree}/etc/atr-web/eye/"
    chmod 0600 "${tree}/etc/atr-web/eye/api-keys" "${tree}/etc/atr-web/eye/session-key"
    mkdir -m 0755 "${tree}/etc/atr-web/eye/ws-certs.d"
    for suffix in .cert .key -ca.pem; do
        cp -- "${donor}/${GEN}${suffix}" "${tree}/etc/atr-web/eye/ws-certs.d/50-op${suffix}"
    done
    chmod 0644 "${tree}/etc/atr-web/eye/ws-certs.d/50-op.cert" "${tree}/etc/atr-web/eye/ws-certs.d/50-op-ca.pem"
    chmod 0600 "${tree}/etc/atr-web/eye/ws-certs.d/50-op.key"
    case "${case}" in
        readable-key) chmod 0644 "${tree}/etc/atr-web/eye/ws-certs.d/50-op.key" ; listed=ws-certs.d/50-op.key ;;
        key-copy)
            cp -- "${donor}/${GEN}.key" "${tree}/etc/atr-web/eye/ws-certs.d/50-op.key.bak"
            chmod 0644 "${tree}/etc/atr-web/eye/ws-certs.d/50-op.key.bak"
            listed=ws-certs.d/50-op.key.bak
            ;;
        open-staging) mkdir -m 0755 "${tree}/etc/atr-web/eye/ws-certs.new" ; listed=ws-certs.new ;;
    esac
    tree_mode="$(stat -c '%a' "${tree}/etc/atr-web/eye")"
    install_under 022 --root "${tree}" --publish "${publish}" > "${scratch}/out" 2>&1 && status=0 || status=$?
    check "the ${case} tree stops the run" test "${status}" != 0
    check "the ${case} refusal lists ${listed}" grep -q -- "private through its mode alone: .*${listed}" "${scratch}/out"
    check "the ${case} tree keeps /etc/atr-web/eye private" mode_is "${tree_mode}" "${tree}/etc/atr-web/eye"
    check "the ${case} run installed nothing" absent "${tree}/usr"
done

# A path of this install that the host already has as a file or a symbolic link stops the run before the first
# change. A file or a link named eye is the case the mode checks would pass unread: they visit ATR Web Eye's path as
# a directory, so the run would open a private /etc/atr-web and stop only then. The tree and what a link names are
# listed before and after the run.
mkdir "${scratch}/elsewhere"
printf 'kept\n' > "${scratch}/elsewhere/kept.txt"
for case in file link dangling-link shared-link builds-link build-file scripts-link logs-link log-file; do
    tree="${scratch}/taken-${case}"
    mkdir -p "${tree}/etc" "${tree}/usr/local/lib" "${tree}/usr/local/libexec"
    mkdir -m 0700 "${tree}/etc/atr-web"
    taken="${tree}/etc/atr-web/eye"
    case "${case}" in
        file)
            printf 'notes\n' > "${taken}"
            chmod 0644 "${taken}"
            ;;
        link) ln -s "${scratch}/elsewhere" "${taken}" ;;
        dangling-link) ln -s "${scratch}/nowhere" "${taken}" ;;
        shared-link)
            taken="${tree}/etc/atr-web"
            rmdir "${taken}"
            ln -s "${scratch}/elsewhere" "${taken}"
            ;;
        builds-link)
            taken="${tree}/usr/local/lib/atr-web"
            ln -s "${scratch}/elsewhere" "${taken}"
            ;;
        build-file)
            taken="${tree}/usr/local/lib/atr-web/eye"
            mkdir "${tree}/usr/local/lib/atr-web"
            printf 'notes\n' > "${taken}"
            ;;
        scripts-link)
            taken="${tree}/usr/local/libexec/atr-web"
            ln -s "${scratch}/elsewhere" "${taken}"
            ;;
        logs-link)
            taken="${tree}/var/log/atr-web"
            mkdir -p "${tree}/var/log"
            ln -s "${scratch}/elsewhere" "${taken}"
            ;;
        log-file)
            taken="${tree}/var/log/atr-web/eye"
            mkdir -p "${tree}/var/log/atr-web"
            printf 'notes\n' > "${taken}"
            ;;
    esac
    find "${tree}" "${scratch}/elsewhere" -printf '%p %y %m %l\n' | LC_ALL=C sort > "${scratch}/taken.before"
    install_under 022 --root "${tree}" --publish "${publish}" "${TLS[@]}" > "${scratch}/out" 2>&1 && status=0 || status=$?
    find "${tree}" "${scratch}/elsewhere" -printf '%p %y %m %l\n' | LC_ALL=C sort > "${scratch}/taken.after"
    check "a ${case} at a path of this install stops the run" test "${status}" != 0
    check "the ${case} refusal names the path" \
        grep -qF -- "install.sh: ${taken} is not a directory, or is a symbolic link" "${scratch}/out"
    check "the ${case} run changed no entry and no mode, /etc/atr-web's included" \
        cmp -s "${scratch}/taken.before" "${scratch}/taken.after"
done

# A file of ws-certs.d is public by its content, not by its suffix: under a private /etc/atr-web, with both
# directories below it 0755 already, text named -ca.pem, a certificate with a line after it and a file without
# a certificate stop the run before the directory opens. The certificate script's own check comes after that change, so it is not what refuses them.
# A file of certificate blocks alone is not listed.
for case in text trailing-text empty blocks; do
    tree="${scratch}/content-${case}"
    mkdir -p "${tree}/etc"
    mkdir -m 0700 "${tree}/etc/atr-web"
    mkdir "${tree}/etc/atr-web/eye" "${tree}/etc/atr-web/eye/ws-certs.d"
    chmod 00755 "${tree}/etc/atr-web/eye" "${tree}/etc/atr-web/eye/ws-certs.d"
    for suffix in .cert .key -ca.pem; do
        cp -- "${donor}/${GEN}${suffix}" "${tree}/etc/atr-web/eye/ws-certs.d/50-op${suffix}"
    done
    chmod 0644 "${tree}/etc/atr-web/eye/ws-certs.d/50-op.cert" "${tree}/etc/atr-web/eye/ws-certs.d/50-op-ca.pem"
    chmod 0600 "${tree}/etc/atr-web/eye/ws-certs.d/50-op.key"
    added="${tree}/etc/atr-web/eye/ws-certs.d/60-site-ca.pem"
    case "${case}" in
        text) printf 'a note, not a certificate\n' > "${added}" ;;
        empty) : > "${added}" ;;
        trailing-text) { cat -- "${donor}/${GEN}-ca.pem" && printf 'a note after the certificate\n'; } > "${added}" ;;
        blocks) { cat -- "${donor}/${GEN}-ca.pem" && printf '\n' && cat -- "${donor}/${GEN}-ca.pem"; } > "${added}" ;;
    esac
    chmod 0644 "${added}"
    tree_mode="$(stat -c '%a' "${tree}/etc/atr-web")"
    install_under 022 --root "${tree}" --publish "${publish}" > "${scratch}/out" 2>&1 && status=0 || status=$?
    if [[ "${case}" == blocks ]]; then
        check "a -ca.pem of certificate blocks alone is public on purpose: the run exits 0" test "${status}" = 0
        check "and /etc/atr-web is open" mode_is 755 "${tree}/etc/atr-web"
    else
        check "a -ca.pem of ${case} stops the run" test "${status}" != 0
        check "the ${case} refusal lists it" \
            grep -q -- 'private through its mode alone: .*ws-certs.d/60-site-ca.pem' "${scratch}/out"
        check "the ${case} tree keeps /etc/atr-web private" mode_is "${tree_mode}" "${tree}/etc/atr-web"
        check "the ${case} run installed no file" absent "${tree}/usr"
    fi
done

# sysusers.d leaves a group that exists as it is, members included, so a host run reads who holds atr-web-snapshots
# before its first change. The two functions are taken from the script and called with the group and account
# lookups stubbed: an argument is the lookup's output, or `status N` for a lookup that fails with that status.
# getent reports a group the host does not have with status 2.
# held <function> <group lookup> <account lookup>
held() {
    # The functions the eval defines read the variables and call the stub, which ShellCheck does not see.
    # shellcheck disable=SC2034,SC2317
    (
        eval "$(sed -n -e '/^snapshot_group_holders() {$/,/^}$/p' -e '/^snapshot_group_refusal() {$/,/^}$/p' "${INSTALL}")"
        eval "$(grep '^readonly SNAPSHOT_GROUP=' "${INSTALL}")"
        group_lookup="$2" account_lookup="$3"
        getent() {
            local answer
            case "$1" in
                group)
                    [[ "$2" == atr-web-snapshots ]] || return 2
                    answer="${group_lookup}"
                    ;;
                passwd) answer="${account_lookup}" ;;
                *) return 1 ;;
            esac
            if [[ "${answer}" == "status "* ]]; then
                return "${answer#status }"
            fi
            printf '%s\n' "${answer}"
        }
        "$1"
    )
}
readonly ACCOUNTS=$'root:x:0:0:root:/root:/bin/bash\natr-web-eye:x:989:989:ATR Web Eye:/:/usr/sbin/nologin'
readonly WITH_CAROL="${ACCOUNTS}"$'\ncarol:x:1001:990::/home/carol:/bin/bash'
# refusal <group lookup> <account lookup>: the refusal's text in ${scratch}/out, and its status as the result.
refusal() { held snapshot_group_refusal "$@" > "${scratch}/out" 2>&1; }
check "a host without the group has no holder" test -z "$(held snapshot_group_holders 'status 2' "${ACCOUNTS}")"
check "and is not refused" refusal 'status 2' "${ACCOUNTS}"
check "nor told a word" test ! -s "${scratch}/out"
check "the group as sysusers.d makes it has no holder, on a second install too" \
    test -z "$(held snapshot_group_holders 'atr-web-snapshots:x:990:' "${ACCOUNTS}")"
check "and is not refused" refusal 'atr-web-snapshots:x:990:' "${ACCOUNTS}"
check "a member of the group is a holder" \
    test "$(held snapshot_group_holders 'atr-web-snapshots:x:990:alice,bob' "${ACCOUNTS}")" = "alice bob"
check "a member the host has no account for is a holder too" \
    test "$(held snapshot_group_holders 'atr-web-snapshots:x:990:departed' "${ACCOUNTS}")" = departed
check "an account whose primary group it is is a holder" \
    test "$(held snapshot_group_holders 'atr-web-snapshots:x:990:' "${WITH_CAROL}")" = carol
check "members and primary holders are listed together" \
    test "$(held snapshot_group_holders 'atr-web-snapshots:x:990:alice' "${WITH_CAROL}")" = "alice carol"
check "a held group is refused" fails refusal 'atr-web-snapshots:x:990:alice' "${WITH_CAROL}"
refusal 'atr-web-snapshots:x:990:alice' "${WITH_CAROL}" || true
check "the refusal names the holders and that the host is unchanged" \
    grep -q 'their primary group: alice carol\. .*Nothing was changed$' <(tr '\n' ' ' < "${scratch}/out" | sed 's/ $//')
check "a group lookup that fails otherwise is no missing group: the holders are not known" \
    fails held snapshot_group_holders 'status 1' "${ACCOUNTS}"
check "and the run is refused" fails refusal 'status 1' "${ACCOUNTS}"
refusal 'status 1' "${ACCOUNTS}" || true
check "with the reason" grep -q 'could not be read with getent' "${scratch}/out"
check "an account lookup that fails is refused the same way" fails refusal 'atr-web-snapshots:x:990:' 'status 3'
# line_of <pattern>: the number of the one line of install.sh the pattern matches, or nothing.
line_of() { grep -n -E -- "$1" "${INSTALL}" | cut -d: -f1; }
check "a host run stops on the refusal before its first change" test "$(line_of \
    '^    refusal="\$\(snapshot_group_refusal\)" \|\| die "\$\{refusal\}"$')" -lt \
    "$(line_of '^own_dir "\$\{ETC_SHARED\}" 0755$')" -a "$(line_of '^    refusal="\$\(snapshot_group_refusal\)"')" -lt \
    "$(line_of '^        semodule -i ')"

# The SELinux labels go down into the paths this run installs. A directory the apps share takes its own label alone,
# so what another app keeps there is not relabelled; so does the log directory, which the service owns and whose content
# root does not follow. Each command is compared whole with the script's text, variable names included.
# shellcheck disable=SC2016
check "the directories the apps share, and the log directory, take their own label alone" \
    grep -qx 'restorecon -F -- "${APP_SHARED}" "${ETC_SHARED}" /var/lib/atr-web "${LOG_SHARED}" "${LOG_SHARED}/eye"' "${INSTALL}"
# shellcheck disable=SC2016
check "the label goes down into the paths this run installs, and no other" test "$(sed -n \
    '/^restorecon -RF /,/[^\\]$/p' "${INSTALL}" | tr -s ' \\\n' ' ')" = 'restorecon -RF -- "${APP}" "${LIBEXEC}" "${ETC}" /etc/sysusers.d/atr-web.conf /etc/tmpfiles.d/atr-web.conf /var/lib/atr-web/snapshots '

# After the move, check stops an install over a readable copy of a key or a subdirectory, whose files systemd would pass.
for case in readable-copy subdirectory; do
    tree="${scratch}/after-${case}"
    check "the ${case} tree installs" install_under 022 --root "${tree}" --publish "${publish}" "${TLS[@]}"
    printf 'previous build' > "${tree}/usr/local/lib/atr-web/eye/Previous.dll"
    if [[ "${case}" == readable-copy ]]; then
        cp -- "${tree}/etc/atr-web/eye/ws-certs.d/${GEN}.key" "${tree}/etc/atr-web/eye/ws-certs.d/key.bak"
        chmod 0644 "${tree}/etc/atr-web/eye/ws-certs.d/key.bak"
        reason='holds a private key that other accounts can read'
    else
        mkdir "${tree}/etc/atr-web/eye/ws-certs.d/old"
        reason='is a directory: systemd passes the files under it'
    fi
    install_under 022 --root "${tree}" --publish "${publish}" > "${scratch}/out" 2>&1 && status=0 || status=$?
    check "an install over a ${case} in ws-certs.d is refused" test "${status}" != 0
    check "the ${case} refusal says why" grep -q -- "${reason}" "${scratch}/out"
    check "the ${case} run left the previous build" stopped_before_the_build "${tree}"
done

# A first generation that was stopped and no longer holds together stops a first install before its first change.
tree="${scratch}/withdrawn"
mkdir -p "${tree}/etc/atr-web"
mkdir -m 0700 "${tree}/etc/atr-web/eye"
ATR_WEB_CERT_STOP_AFTER=staged certificate "${tree}" generate --tls-org A --tls-unit B > /dev/null 2>&1 || true
cp -- "${donor}/${GEN}.cert" "${tree}/etc/atr-web/eye/ws-certs.new/${GEN}.cert"
check "the stopped first generation is pending a withdrawal" \
    test "$(certificate "${tree}" state | tr '\n' ' ')" = "absent pending withdraw "
tree_mode="$(stat -c '%a' "${tree}/etc/atr-web/eye")"
install_under 022 --root "${tree}" --publish "${publish}" "${TLS[@]}" > "${scratch}/out" 2>&1 && status=0 || status=$?
check "a first install over it is refused" test "${status}" != 0
check "the refusal names the command that withdraws it" grep -q 'generate withdraws it and changes nothing else' "${scratch}/out"
check "the refused install changed nothing" test ! -e "${tree}/usr" -a "$(stat -c '%a' "${tree}/etc/atr-web/eye")" = "${tree_mode}"

# An operator's pair in place before the first install is checked and kept; nothing is generated beside it.
operator="${scratch}/operator"
mkdir -p "${operator}/etc/atr-web/eye/ws-certs.d"
for suffix in .cert .key -ca.pem; do
    cp -- "${scratch}/donor/etc/atr-web/eye/ws-certs.d/${GEN}${suffix}" "${operator}/etc/atr-web/eye/ws-certs.d/50-operator${suffix}"
done
chmod 0600 "${operator}/etc/atr-web/eye/ws-certs.d/50-operator.key"
check "a first install with an operator's pair needs no --tls- option" \
    into_out install_under 022 --root "${operator}" --publish "${publish}"
check "it checked the operator's pair" grep -q -- 'checking .*/50-operator.cert' "${scratch}/out"
check "it generated no set beside it" absent "${operator}/etc/atr-web/eye/ws-certs.d/${GEN}.cert"
check "the operator's files are as they were" \
    cmp -s "${operator}/etc/atr-web/eye/ws-certs.d/50-operator.cert" "${scratch}/donor/etc/atr-web/eye/ws-certs.d/${GEN}.cert"

# An operator's directory that others cannot read installs, and check names the modes that let clients read the root
# in place; the operator's modes stay.
private="${scratch}/operator-private"
mkdir -p "${private}/etc/atr-web/eye"
mkdir "${private}/etc/atr-web/eye/ws-certs.d"
# Five digits: the scratch directory is set-group-ID, which a four-digit chmod of a directory leaves set.
chmod 00700 "${private}/etc/atr-web/eye/ws-certs.d"
for suffix in .cert .key -ca.pem; do
    cp -- "${scratch}/donor/etc/atr-web/eye/ws-certs.d/${GEN}${suffix}" "${private}/etc/atr-web/eye/ws-certs.d/50-operator${suffix}"
done
chmod 0600 "${private}/etc/atr-web/eye/ws-certs.d/50-operator.key" "${private}/etc/atr-web/eye/ws-certs.d/50-operator-ca.pem"
check "a first install over a private operator directory exits 0" \
    into_out install_under 022 --root "${private}" --publish "${publish}"
check "it names the directory's mode to set" grep -q -- 'ws-certs.d is 700, so other accounts cannot read the root in place; chmod 0755' "${scratch}/out"
check "it names the root's mode to set" grep -q -- '50-operator-ca.pem is 600, so other accounts cannot read it in place; chmod 0644' "${scratch}/out"
check "the operator's modes stay" \
    test "$(stat -c '%a' "${private}/etc/atr-web/eye/ws-certs.d" "${private}/etc/atr-web/eye/ws-certs.d/50-operator-ca.pem" | tr '\n' ' ')" = "700 600 "

# A run that would leave the service without a pair, or with one that fails its check, stops before the build is
# exchanged: the file the previous build shipped is still there.
for case in emptied leftover broken repeated; do
    tree="${scratch}/${case}"
    check "the ${case} tree installs" install_under 022 --root "${tree}" --publish "${publish}" "${TLS[@]}"
    printf 'previous build' > "${tree}/usr/local/lib/atr-web/eye/Previous.dll"
    case "${case}" in
        emptied) rm -f -- "${tree}/etc/atr-web/eye/ws-certs.d"/* ;;
        leftover) rm -f -- "${tree}/etc/atr-web/eye/ws-certs.d/${GEN}.cert" "${tree}/etc/atr-web/eye/ws-certs.d/${GEN}-ca.pem" ;;
        broken) cp -- "${scratch}/donor/etc/atr-web/eye/ws-certs.d/${GEN}.key" "${tree}/etc/atr-web/eye/ws-certs.d/${GEN}.key" ;;
        # The leaf twice: each copy passes as the other's issuer, and the service stops at the repeat.
        repeated)
            openssl x509 -in "${tree}/etc/atr-web/eye/ws-certs.d/${GEN}.cert" > "${scratch}/leaf.repeated"
            cat -- "${scratch}/leaf.repeated" >> "${tree}/etc/atr-web/eye/ws-certs.d/${GEN}.cert"
            ;;
    esac
    install_under 022 --root "${tree}" --publish "${publish}" > "${scratch}/out" 2>&1 && status=0 || status=$?
    check "an install over the ${case} certificate directory is refused" test "${status}" != 0
    check "the ${case} directory's run left the previous build" stopped_before_the_build "${tree}"
done
check "the emptied directory's refusal names the two ways on" \
    grep -q 'generate \[--tls-org ORG --tls-unit UNIT\]' <(install_under 022 --root "${scratch}/emptied" --publish "${publish}" 2>&1)
check "the leftover files' refusal says they make no pair" \
    grep -q 'without its certificate, which is no pair' <(install_under 022 --root "${scratch}/leftover" --publish "${publish}" 2>&1)
check "the broken pair's refusal names the check" \
    grep -q 'fails atr-web-certificate.sh check' <(install_under 022 --root "${scratch}/broken" --publish "${publish}" 2>&1)
check "the repeated certificate's refusal names the repeat" \
    grep -q 'certificate 1 of 0-self-signed.cert repeats certificate 0' <(install_under 022 --root "${scratch}/repeated" --publish "${publish}" 2>&1)

# A publication the certificate script was stopped in is finished or undone by the next install, which then checks
# the pair in place.
for step in staged replaced-cert new-root published; do
    tree="${scratch}/stopped-${step}"
    check "the ${step} tree installs" install_under 022 --root "${tree}" --publish "${publish}" "${TLS[@]}"
    ATR_WEB_CERT_STOP_AFTER="${step}" certificate "${tree}" generate --replace > /dev/null 2>&1 && status=0 || status=$?
    check "a generation stopped after ${step} exits 97" test "${status}" = 97
    check "the next install after ${step} exits 0" install_under 022 --root "${tree}" --publish "${publish}"
    check "after ${step} the publication is resolved" test "$(certificate "${tree}" state)" = "pair ${GEN}.cert"
    check "after ${step} nothing is staged" absent "${tree}/etc/atr-web/eye/ws-certs.new"
    check "after ${step} the pair holds together" \
        openssl verify -trusted "${tree}/etc/atr-web/eye/ws-certs.d/${GEN}-ca.pem" "${tree}/etc/atr-web/eye/ws-certs.d/${GEN}.cert"
done

# The certificate script beside a running install.sh: the lock is the one install.sh holds on its root.
# shellcheck disable=SC2094
locked_certificate() {
    (
        flock -n 8 || exit 3
        certificate "${root}" generate --replace
    ) 8< "${root}" > "${scratch}/out" 2>&1
}
check "the certificate script beside a running install.sh is refused" fails locked_certificate
check "its refusal names the lock" grep -q 'another install.sh or atr-web-certificate.sh is running' "${scratch}/out"
check "and the pair stays" cmp -s "${certs}/${GEN}.cert" "${scratch}/leaf.first"

# The two steps that depend on the host's policy, the module and the port label, against stubs: each has to stop
# install.sh before it installs a file or runs another host step. A user namespace gives the script the root it asks
# for and no way to write the real host, and a mount namespace of its own gives it a /run/lock to take its lock in: the
# host's is root:root 0755, which the namespace's root cannot write, so without it the run stops at the lock, before
# the steps under test. As real root the checks are skipped, since a stub that failed to take effect would install for
# real.
if ((EUID != 0)) && unshare -r --mount sh -c 'mount -t tmpfs tmpfs /run/lock' 2> /dev/null; then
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
        PATH="${stubs}:${PATH}" unshare -r --mount sh -c 'mount -t tmpfs tmpfs /run/lock && exec bash "$@"' sh \
            "${INSTALL}" --publish "${publish}" "${TLS[@]}" > "${scratch}/out" 2>&1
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
    printf 'skip  the module and port-label refusals: need a user and a mount namespace and a non-root caller\n'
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

# A replacement that is interrupted. ATR_WEB_INSTALL_STOP_AFTER makes a scratch install exit where a host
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
    ATR_WEB_INSTALL_STOP_AFTER="${step}" bash "${INSTALL}" "$@"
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
    fails stopped_run api-keys --root "${first}" --publish "${publish}" "${TLS[@]}"
check "that install has a key file and no published key" \
    test -s "${first}/etc/atr-web/eye/api-keys" -a ! -e "${first}/root/.config/atr-web/eye/api-key"
check "the next run exits 0" install_under 022 --root "${first}" --publish "${publish}"
check "the next run published the key the file accepts" \
    pair_holds "${first}/etc/atr-web/eye" "${first}/root/.config/atr-web/eye/api-key"
check "the key file still holds one line" test "$(wc -l < "${first}/etc/atr-web/eye/api-keys")" = 1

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

check "--no-port-label is accepted" \
    bash "${INSTALL}" --root "${scratch}/unlabelled" --publish "${publish}" --no-port-label "${TLS[@]}"

rm "${publish}/wwwroot/index.html"
fresh="${scratch}/fresh"
check "a publish directory without the client is refused" \
    fails bash "${INSTALL}" --root "${fresh}" --publish "${publish}"
check "the refused run wrote nothing" absent "${fresh}"
check "an unknown argument is refused" fails bash "${INSTALL}" --root "${fresh}" --force
if ((EUID != 0)); then
    check "a run without root and without --root is refused" fails bash "${INSTALL}" --publish "${publish}"
fi

# What a host install prints last. No case here runs a host install to its end, so remaining_steps is taken from the
# script and called with the host's answers stubbed: which pair the certificate script selects, whether a name
# resolves, whether the service is active. The certificate directory is a scratch one with the generated set.
# closing <certificate directory> <selected .cert> <resolves: yes|no> <active: yes|no> <label_port>
closing() {
    # The variables and the three stubs are read by the function the eval defines, which ShellCheck does not see.
    # shellcheck disable=SC2034,SC2317
    (
        eval "$(sed -n -e '/^get_unusable_parent() {$/,/^}$/p' -e '/^get_collection_state() {$/,/^}$/p' \
            -e '/^remaining_steps() {$/,/^}$/p' "${INSTALL}")"
        # Transition: remaining_steps calls the step that names the units of an install under the atr-webui names.
        eval "$(sed -n -e '/^earlier_units() {$/,/^}$/p' -e '/^earlier_units_step() {$/,/^}$/p' \
            -e '/^replaced_name_step() {$/,/^}$/p' "${INSTALL}")"
        eval "$(grep -E '^readonly (EARLIER_UNITS|TRANSITION_DOC|REPLACED_NAME)=' "${INSTALL}")"
        PORT=28626 ETC=/etc/atr-web/eye CERT_DIR="$1" label_port="$5" UNIT_DIR="${closing_units}" \
            INSTALLED_CERT_SCRIPT=/usr/local/libexec/atr-web/atr-web-certificate.sh \
            COLLECTOR_LOCK="${closing_lock}"
        # remaining_steps has a local of its own named selected, so the stubs' answers carry another name.
        host_selects="$2" host_resolves="$3" host_active="$4"
        cert() { printf 'pair %s\n' "${host_selects}"; }
        getent() { [[ "${host_resolves}" == yes ]]; }
        systemctl() { [[ "${host_active}" == yes ]]; }
        # The snapshot tree the host has, where a case gives one: its unusable parent, and each report's state.
        if [[ -n "${host_parent+set}" ]]; then
            get_unusable_parent() { printf '%s' "${host_parent}"; }
            get_collection_state() { printf '%s\n' "${host_states[$2]:-collected}"; }
        fi
        remaining_steps
    ) > "${scratch}/closing" 2>&1
}
# Transition: the unit directory the closing lines read for units under the atr-webui names, which holds none here.
closing_units="${scratch}/no-units"
# The collector's lock the closing lines take.
closing_lock="${scratch}/collector.lock"
check "the closing lines print" closing "${certs}" "${GEN}.cert" yes yes yes
check "curl is given the selected pair's root" test "$(grep -c -- \
    "^  curl -s --cacert ${certs}/${GEN}-ca.pem " "${scratch}/closing")" = 2
check "a name that resolves draws no hint" fails grep -q 'does not resolve' "${scratch}/closing"
check "an active service is restarted, with sudo" \
    grep -q '^  sudo systemctl restart atr-web-eye.service ' "${scratch}/closing"
check "a labelled port draws no note" fails grep -q 'was not labelled' "${scratch}/closing"
check "every command line begins with sudo, or runs as the operator" \
    fails grep -Ev '^  (sudo |curl -s |systemd-analyze security )' <(grep '^  [^ ]' "${scratch}/closing")
check "the closing lines print for a host that answers otherwise" closing "${certs}" "${GEN}.cert" no no no
check "a name that does not resolve is named with its pair" \
    grep -qx "install.sh: atr-eye.localhost, a name of ${GEN}.cert, does not resolve on this host" "${scratch}/closing"
check "a service that is not active is not restarted" fails grep -q 'systemctl restart' "${scratch}/closing"
check "an unlabelled port is noted, its command with sudo" \
    grep -q '^  (tcp/28626 was not labelled: sudo semanage port -l | grep -w 28626 ' "${scratch}/closing"
# An operator's pair without a -ca.pem: curl then verifies under the system store, so no --cacert is printed.
mkdir "${scratch}/rootless"
cp -- "${certs}/${GEN}.cert" "${scratch}/rootless/50-site.cert"
check "the closing lines print for a pair without a root" closing "${scratch}/rootless" 50-site.cert yes no yes
check "curl is given no root the pair lacks" fails grep -q -- '--cacert' "${scratch}/closing"
check "and still both curl lines" test "$(grep -c '^  curl -s ' "${scratch}/closing")" = 2

# The line that offers the first collection prints while a report has no capture, and a report the collector refuses
# is named apart. remaining_steps reads the host's snapshot tree, so get_collection_state is taken from the script and
# called on scratch trees: each form of tests/packaging/report-forms.sh, which tests/packaging/collector.sh runs the
# collector over, has the state the collector gives it.
eval "$(sed -n -e '/^get_unusable_parent() {$/,/^}$/p' -e '/^get_collection_state() {$/,/^}$/p' "${INSTALL}")"
# shellcheck source=tests/packaging/report-forms.sh disable=SC1091
source "${here}/report-forms.sh"
state_is() { test "$(get_collection_state "$1" "$2")" = "$3"; }
for form in "${!REPORT_FORMS[@]}"; do
    tree="${scratch}/form-${form}"
    mkdir "${tree}"
    make_report_form "${tree}" layout "${form}"
    check "${form}: ${REPORT_FORMS[${form}]}" state_is "${tree}" layout "${REPORT_FORMS[${form}]}"
done
captures_tree="${scratch}/first-collection"
mkdir -p "${captures_tree}"
check "a tree without reports/ is uncollected" state_is "${captures_tree}" layout uncollected
check "and has no unusable parent" test -z "$(get_unusable_parent "${captures_tree}")"
# A reports/ or a snapshot root that is a link or a file: every report is under it, so it is named alone.
linked_parent="${scratch}/linked-parent"
make_report_form "${scratch}/elsewhere-tree" layout current
mkdir "${linked_parent}"
ln -s "${scratch}/elsewhere-tree/reports" "${linked_parent}/reports"
check "a reports/ that is a link puts every report under a parent the collector refuses" \
    state_is "${linked_parent}" layout parent
check "and is the path named" test "$(get_unusable_parent "${linked_parent}")" = "${linked_parent}/reports"
filed_parent="${scratch}/filed-parent"
mkdir "${filed_parent}"
: > "${filed_parent}/reports"
check "a reports/ that is a file is named" test "$(get_unusable_parent "${filed_parent}")" = "${filed_parent}/reports"
ln -s "${scratch}/elsewhere-tree" "${scratch}/linked-root"
check "a snapshot root that is a link is named" \
    test "$(get_unusable_parent "${scratch}/linked-root")" = "${scratch}/linked-root"
# A scan that fails is not an empty one: find fails at the link's text, then at the listing of a report without
# a current, which a failed listing would otherwise leave uncollected.
# state_with_failing_find <root> <report> <argument>: get_collection_state, with a find that fails where its
# arguments hold the given one.
state_with_failing_find() {
    (
        failing="$3"
        # get_collection_state calls it.
        # shellcheck disable=SC2317
        find() {
            if [[ " $* " == *" ${failing} "* ]]; then return 1; fi
            command find "$@"
        }
        get_collection_state "$1" "$2"
    )
}
unread="${scratch}/unread"
make_report_form "${unread}" layout current
make_report_form "${unread}" audit captures-without-current
check "a link whose text cannot be read is unreadable" test "$(state_with_failing_find "${unread}" layout %l.)" = unreadable
check "a listing that fails is unreadable, not uncollected" \
    test "$(state_with_failing_find "${unread}" audit -regextype)" = unreadable
earlier_tree="${scratch}/earlier-layout"
mkdir -p "${earlier_tree}/runs/20261105T120000Z"
ln -s runs/20261105T120000Z "${earlier_tree}/current"
check "a current of the layout before one capture per report leaves the report uncollected" \
    state_is "${earlier_tree}" layout uncollected

# What the closing lines say of the host's snapshot tree: a report without a capture draws the first collection,
# a report the collector refuses its move, an unreadable one its name; a reports/ that is a link draws its name alone.
declare -A host_states=([layout]=uncollected [status]=damaged [audit]=unreadable)
host_parent=""
check "the closing lines print for a tree with reports the collector refuses" \
    closing "${certs}" "${GEN}.cert" yes no yes
check "the first collection is offered for the report without a capture" \
    grep -q '^  sudo systemctl start atr-web-collector.service ' "${scratch}/closing"
check "a refused report is named" grep -qx 'install.sh: the collector does not publish over /var/lib/atr-web/snapshots/reports/status, a form it did not write;' \
    "${scratch}/closing"
# The operator's shell runs the date.
# shellcheck disable=SC2016
check "with the move under the collector's lock, to a dated name" grep -qxF \
    "            sudo flock ${closing_lock} mv -T /var/lib/atr-web/snapshots/reports/status \"/var/lib/atr-web/set-aside-status-\$(date +%Y%m%dT%H%M%S)\"" \
    "${scratch}/closing"
check "an unreadable report is named" grep -qx \
    'install.sh: /var/lib/atr-web/snapshots/reports/audit could not be read, and the collector refuses it' "${scratch}/closing"
check "a collected report is not" fails grep -q 'reports/layout\|reports/assets' "${scratch}/closing"
host_parent=/var/lib/atr-web/snapshots/reports
check "the closing lines print for a reports/ that is a link" closing "${certs}" "${GEN}.cert" yes no yes
check "the parent is named" grep -qx \
    'install.sh: /var/lib/atr-web/snapshots/reports is a link or not a directory, and the collector writes no report under it' \
    "${scratch}/closing"
check "and no report is offered a move through it" fails grep -q 'set-aside' "${scratch}/closing"
# While a collection holds the lock, no report is judged: a first capture between its two renames would read as
# refused. The closing lines say so, and offer neither a move nor the first collection.
host_parent=""
exec {collection}>> "${closing_lock}"
flock -n "${collection}"
check "the closing lines print while a collection runs" closing "${certs}" "${GEN}.cert" yes no yes
check "they say a collection is running" grep -q '^install.sh: a collection is running, and the reports are not judged' \
    "${scratch}/closing"
check "and judge no report" fails grep -q 'set-aside\|first capture' "${scratch}/closing"
exec {collection}>&-
closing_lock="${scratch}/no-such-directory/collector.lock"
check "the closing lines print without the collector's lock" closing "${certs}" "${GEN}.cert" yes no yes
check "they say it could not be taken" grep -q "^install.sh: the collector's lock ${closing_lock} could not be taken" \
    "${scratch}/closing"
closing_lock="${scratch}/collector.lock"
unset host_parent host_states

# Some lines depend on the host's own paths (the first collection) and do not print above, so
# every printed command is also read from the script: a command begins two spaces in, and a comment or the second
# line of a note further in. The first check lists what may begin a line, so a command added later is classed here
# before the suite passes; the second covers a command inside a note.
sed -n '/Installed\. Remaining steps/,$p' "${INSTALL}" | sed -n "s/^ *printf [\"']  \([^ ].*\)/\1/p" \
    > "${scratch}/printed"
needs_root='semanage|systemctl|journalctl|ausearch'
check "install.sh prints the operator's next commands" \
    grep -q '^sudo systemctl enable --now atr-web-eye.socket atr-web-collector.timer' "${scratch}/printed"
check "a printed command begins with sudo, or runs as the operator" \
    fails grep -Ev '^(sudo |curl -s |systemd-analyze security |\(tcp/)' "${scratch}/printed"
check "no printed command that needs root lacks sudo" \
    fails grep -Eq "(${needs_root}) " <(sed -E "s/sudo (${needs_root}|%s) //g" "${scratch}/printed")
check "the journal and the audit log are read with sudo" \
    test "$(grep -Ec '^sudo (journalctl|ausearch) ' "${scratch}/printed")" = 2

# --- Transition from the atr-webui names ------------------------------------------------------------------------------
# Temporary: these checks go with the transition block of install.sh, before the first tagged release.
#
# An install under the atr-webui names is neither read nor changed: a first install beside it leaves its units, its
# directories and every file in them as they were, and its 0700 configuration directory private.
earlier="${scratch}/earlier"
readonly EARLIER_PATHS=(etc/atr-webui etc/systemd/system/atr-webui.socket etc/systemd/system/atr-webui.service
    etc/systemd/system/atr-webui-snapshot.service etc/systemd/system/atr-webui-snapshot.timer
    etc/sysusers.d/atr-webui.conf etc/tmpfiles.d/atr-webui.conf usr/local/lib/atr-webui usr/local/libexec/atr-webui
    var/lib/atr-webui)
mkdir -p "${earlier}/etc/atr-webui/ws-certs.d" "${earlier}/etc/systemd/system" "${earlier}/etc/sysusers.d" \
    "${earlier}/etc/tmpfiles.d" "${earlier}/usr/local/lib/atr-webui" "${earlier}/usr/local/libexec/atr-webui" \
    "${earlier}/var/lib/atr-webui/snapshots/runs/20261105T120000Z"
for path in etc/atr-webui/api-keys etc/atr-webui/session-key etc/atr-webui/ws-certs.d/0-self-signed.cert \
    etc/systemd/system/atr-webui.socket etc/systemd/system/atr-webui.service \
    etc/systemd/system/atr-webui-snapshot.service etc/systemd/system/atr-webui-snapshot.timer \
    etc/sysusers.d/atr-webui.conf etc/tmpfiles.d/atr-webui.conf usr/local/lib/atr-webui/ATR.Web.Eye.dll \
    usr/local/libexec/atr-webui/atr-webui-snapshot.sh var/lib/atr-webui/snapshots/runs/20261105T120000Z/meta; do
    printf 'earlier %s\n' "${path}" > "${earlier}/${path}"
done
ln -s runs/20261105T120000Z "${earlier}/var/lib/atr-webui/snapshots/current"
chmod 00700 "${earlier}/etc/atr-webui"
# earlier_state: every entry of that install with its type, mode and link target, and every file's digest. A path
# that is gone fails find, and its error line is then the difference the comparison reports.
earlier_state() {
    (
        cd "${earlier}"
        { find "${EARLIER_PATHS[@]}" -printf '%p %y %m %l\n' 2>&1 || true; } | LC_ALL=C sort
        { find "${EARLIER_PATHS[@]}" -type f -exec sha256sum {} + 2>&1 || true; } | LC_ALL=C sort
    )
}
# A publish directory of the block's own: the checks before it end with one that lacks its client.
earlier_publish="${scratch}/earlier-publish"
mkdir -p "${earlier_publish}/wwwroot"
printf 'dll' > "${earlier_publish}/ATR.Web.Eye.dll"
printf '<html></html>' > "${earlier_publish}/wwwroot/index.html"
printf '{ "Snapshots": { "Root": "/var/lib/atr-web/snapshots" } }\n' > "${earlier_publish}/appsettings.json"
# A publish directory that was built before the present names reads its snapshots from the earlier path, which the
# move emptied: it is refused before the first change, and the one built since, above, is what the block installs.
stale_publish="${scratch}/stale-publish"
cp -R -- "${earlier_publish}" "${stale_publish}"
printf '{ "Snapshots": { "Root": "/var/lib/atr-webui/snapshots" } }\n' > "${stale_publish}/appsettings.json"
install_under 022 --root "${scratch}/stale" --publish "${stale_publish}" "${TLS[@]}" > "${scratch}/out" 2>&1 \
    && status=0 || status=$?
check "a publish directory built before the present names is refused" test "${status}" != 0
check "the refusal says to build again" grep -q 'holds a build from before the present names' "${scratch}/out"
check "the refused run wrote no file" absent "${scratch}/stale"
earlier_state > "${scratch}/earlier.before"
check "a run without a --tls- option beside an install under the atr-webui names is refused" \
    fails install_under 022 --root "${earlier}" --publish "${earlier_publish}"
install_under 022 --root "${earlier}" --publish "${earlier_publish}" > "${scratch}/out" 2>&1 || true
check "and the refused run names that install and the guide to the move" \
    grep -q 'units of an install under the atr-webui names.*docs/transition-from-atr-webui.md has the move' \
    <(tr '\n' ' ' < "${scratch}/out")
check "and it wrote no certificate" absent "${earlier}/etc/atr-web/eye/ws-certs.d"
check "a first install beside an install under the atr-webui names exits 0" \
    install_under 022 --root "${earlier}" --publish "${earlier_publish}" "${TLS[@]}"
check "it installed under the present names" test -f "${earlier}/usr/local/lib/atr-web/eye/ATR.Web.Eye.dll" \
    -a -f "${earlier}/etc/systemd/system/atr-web-eye.socket" -a -f "${earlier}/etc/atr-web/eye/session-key"
earlier_state > "${scratch}/earlier.after"
check "the control: the listing holds that install's entries" test "$(grep -c '' "${scratch}/earlier.before")" -ge 30
check "no entry of that install is changed or removed" cmp -s "${scratch}/earlier.before" "${scratch}/earlier.after"
check "a host without such units draws no notice" fails grep -q 'atr-webui' "${scratch}/first-run"

# The closing lines on such a host: the units the host has are disabled ahead of the line that enables the present
# ones, since atr-webui.socket holds the port, and the note names the guide.
closing_units="${scratch}/earlier-units"
mkdir "${closing_units}"
: > "${closing_units}/atr-webui.socket"
: > "${closing_units}/atr-webui-snapshot.timer"
check "the closing lines print for a host with units under the atr-webui names" \
    closing "${certs}" "${GEN}.cert" yes no yes
check "they disable the units of that install the host has, and no other" \
    grep -qx '  sudo systemctl disable --now atr-webui.socket atr-webui-snapshot.timer' "${scratch}/closing"
check "ahead of the line that enables the present units" test "$(grep -E '^  sudo systemctl (disable|enable) ' \
    "${scratch}/closing" | cut -d' ' -f5 | tr '\n' ' ')" = "disable enable "
check "and name the guide to the move" \
    grep -q '^  (the units of an install under the atr-webui names, .*: docs/transition-from-atr-webui.md)$' \
    "${scratch}/closing"
check "the guide the lines name is in the checkout" test -f "${here}/../../docs/transition-from-atr-webui.md"
closing_units="${scratch}/no-units"
check "the closing lines print for a host without such units" closing "${certs}" "${GEN}.cert" yes yes yes
check "and name no unit to disable" fails grep -q -- 'disable\|atr-webui' "${scratch}/closing"

# The captures of a tree moved to /var/lib/atr-web keep the group atr-webui under a tmpfiles.d d line, so install.sh
# gives the entries of the snapshot directory the group the units read them through. regroup_captures is taken from
# the script and called on a scratch tree, where product/ stands for /var/lib/atr-web: its snapshots/ is the tree,
# and other-app/ beside it is another app's state, which keeps its group. The group stands in for
# atr-web-snapshots: one the caller holds, since an account gives a file only to a group it holds (root: daemon or
# bin), and not the one the scratch tree starts with, which under a set-group-ID parent is the parent's.
regroup() {
    # The function the eval defines is the one called, which ShellCheck does not see.
    # shellcheck disable=SC2317
    (
        eval "$(sed -n '/^regroup_captures() {$/,/^}$/p' "${INSTALL}")"
        regroup_captures "$@"
    )
}
# of_group <group> <path...>: every entry under the paths, the links themselves included, has the group.
of_group() {
    local group="$1" found
    shift
    found="$(find "$@" ! -group "${group}" -print -quit)" || return 1
    [[ -z "${found}" ]]
}
product="${scratch}/product"
captures="${product}/snapshots"
capture_run="${captures}/runs/20261105T120000Z"
mkdir -p "${capture_run}" "${product}/other-app"
printf 'rows\n' > "${capture_run}/layout.stdout"
printf 'state\n' > "${product}/other-app/state"
ln -s runs/20261105T120000Z "${captures}/current"
# A link that names a file outside the tree: the file keeps its group.
printf 'outside\n' > "${scratch}/outside-the-captures"
ln -s "${scratch}/outside-the-captures" "${capture_run}/outside"
chmod 02750 "${captures}" "${captures}/runs" "${capture_run}"
chmod 00750 "${product}" "${product}/other-app"
chmod 0640 "${capture_run}/layout.stdout" "${product}/other-app/state"
start_group="$(stat -c '%G' "${captures}")"
other_group=""
if ((EUID == 0)); then
    candidates="daemon bin"
else
    candidates="$(id -Gn 2> /dev/null)" || candidates=""
fi
for candidate in ${candidates}; do
    if [[ "${candidate}" != "${start_group}" ]]; then
        other_group="${candidate}"
        break
    fi
done
captures_state() { find "${captures}" -printf '%p %y %m %l\n' | LC_ALL=C sort; }
# beside_state: the directory above the tree, the other app's state and the file a link names, each with its group.
beside_state() {
    stat -c '%n %F %a %G' "${product}" "${scratch}/outside-the-captures"
    find "${product}/other-app" -printf '%p %y %m %g\n' | LC_ALL=C sort
    cat -- "${product}/other-app/state"
}
check "regroup_captures is found in install.sh" grep -qx 'regroup_captures() {' "${INSTALL}"
check "install.sh calls it on the snapshot directory with the group of the units, after tmpfiles has made it" test "$(grep -n -E \
    '^(systemd-tmpfiles --create|regroup_captures) ' "${INSTALL}" | cut -d: -f2 | cut -d' ' -f1-3 | tr '\n' ';')" = \
    "systemd-tmpfiles --create /etc/tmpfiles.d/atr-web.conf;regroup_captures /var/lib/atr-web/snapshots atr-web-snapshots;"
check "a tree that does not exist draws no change" regroup "${scratch}/no-captures" "${start_group}"
ln -s "${captures}" "${scratch}/captures-link"
check "a link in the tree's place fails the re-group" fails regroup "${scratch}/captures-link" "${start_group}"
if [[ -z "${other_group}" ]]; then
    printf 'skip  the re-group of a moved capture tree (the caller holds no group besides %s, the tree'"'"'s)\n' \
        "${start_group}"
else
    captures_state > "${scratch}/captures.before"
    beside_state > "${scratch}/beside.before"
    check "the control: the tree and the other app's state start under another group" \
        of_group "${start_group}" "${product}"
    check "the re-group of a moved capture tree exits 0" into_out regroup "${captures}" "${other_group}"
    check "it names the tree and the group" \
        grep -q -- "install.sh: ${captures} holds entries of another group .* giving the tree the group ${other_group}" \
        "${scratch}/out"
    check "every entry of the tree has the group, the links themselves included" \
        of_group "${other_group}" "${captures}"
    captures_state > "${scratch}/captures.after"
    check "no entry is removed and no mode changes: the directories stay 2750, the capture 0640" \
        cmp -s "${scratch}/captures.before" "${scratch}/captures.after"
    beside_state > "${scratch}/beside.after"
    check "the directory above the tree, another app's state beside it and a file a link names keep their group" \
        cmp -s "${scratch}/beside.before" "${scratch}/beside.after"
    check "a second re-group exits 0" into_out regroup "${captures}" "${other_group}"
    check "and prints no line, the tree being of the group" test ! -s "${scratch}/out"
    check "the second run left the other app's state as it was too" \
        cmp -s "${scratch}/beside.before" <(beside_state)
    check "a group the host does not have fails the re-group" fails regroup "${captures}" atr-web-no-such-group
fi
# A pair under the replaced name atr.localhost: the closing lines give the command that puts the present name in its
# place, ahead of the line that starts the service, and keep the pair's other names.
check "a pair with the present name draws no line about the name" \
    fails grep -q 'atr-web-certificate.sh generate' <(closing "${certs}" "${GEN}.cert" yes yes yes; cat "${scratch}/closing")
# named_pair <directory> <.cert> <subjectAltName>: a certificate with those names alone.
named_pair() {
    mkdir -p "$1"
    openssl req -x509 -newkey ec -pkeyopt ec_paramgen_curve:P-256 -nodes -keyout "$1/unused" -subj /CN=pair -days 3 \
        -addext "subjectAltName=$3" -out "$1/$2" 2> /dev/null
}
renamed="${scratch}/renamed"
named_pair "${renamed}" "${GEN}.cert" DNS:atr.localhost,DNS:atr.example.org,IP:127.0.0.1
check "the closing lines print for a pair under the replaced name" closing "${renamed}" "${GEN}.cert" yes yes yes
readonly GENERATE_LINE='  sudo /usr/local/libexec/atr-web/atr-web-certificate.sh generate --replace'
check "the present name takes the place of the replaced one, beside the pair's other name" \
    grep -qxF -- "${GENERATE_LINE} --tls-host atr-eye.localhost --tls-host atr.example.org" "${scratch}/closing"
check "the line stands before the ones that start the service" test \
    "$(grep -n -- 'generate --replace' "${scratch}/closing" | cut -d: -f1)" -lt \
    "$(grep -n 'systemctl enable --now atr-web-eye.socket' "${scratch}/closing" | cut -d: -f1)"
named_pair "${renamed}" 50-site.cert DNS:atr.localhost
check "the closing lines print for an operator's pair under that name" closing "${renamed}" 50-site.cert yes yes yes
check "the pair is named, and no command replaces it" test "$(grep -c '^  (50-site.cert names atr.localhost' \
    "${scratch}/closing")$(grep -c 'generate --replace' "${scratch}/closing" || true)" = 10
named_pair "${renamed}" 60-both.cert DNS:atr.localhost,DNS:atr-eye.localhost
named_pair "${renamed}" 70-own.cert DNS:atr.example.org
for pair in 60-both.cert 70-own.cert; do
    check "the closing lines print for ${pair}" closing "${renamed}" "${pair}" yes yes yes
    check "${pair} draws no line about the name" fails grep -q "${pair} names" "${scratch}/closing"
done
# --- End of the transition checks -------------------------------------------------------------------------------------

if ((failures > 0)); then
    printf '%d check(s) failed\n' "${failures}" >&2
    exit 1
fi
printf 'all checks passed\n'
