#!/usr/bin/env bash
# SPDX-License-Identifier: MIT
# atr-web-certificate.sh: ATR Web's certificate directory, /etc/atr-web/eye/ws-certs.d, which holds the certificates
# the service may present, in Cockpit's form (the guide "HTTPS and certificates"). install.sh installs this script
# and calls it; as root on the installed tree:
#
#     sudo /usr/local/libexec/atr-web/atr-web-certificate.sh check
#
# Commands:
#
#   generate  writes the generated set: 0-self-signed.cert (the leaf), 0-self-signed.key (its key) and
#             0-self-signed-ca.pem (the root that issued it), both certificates valid for the same 397 days. The
#             root's key exists in one subshell, which turns off tracing and automatic export, sets the core file
#             size limit to 0, and hands the key to openssl through pipes. By default the key reaches no file,
#             command line, environment of a command, or output of the script. Whether the host keeps a crashed
#             process's memory is its own policy: a core dump piped to a program, as systemd-coredump takes one, is
#             not bound by that limit (core(5)). Once the subshell ends nothing signs under that root, so a new leaf
#             always comes with a new root, which every client imports again. Refused while 0-self-signed.cert
#             exists unless --replace is given, and refused while the generated pair is selected and another .cert
#             sorts before it, which a start in the middle of the replacement would select. No other name is
#             touched: every other name in the directory is the operator's.
#
#             A kept root, where the operator asks for one: --tls-keep-root DIR writes the new root's key, encrypted
#             under a passphrase, and its certificate into DIR, and the root lasts 1826 days; --tls-root-key FILE
#             signs the new leaf under such a root, so that clients keep the root they trust. The passphrase comes
#             from the terminal alone. A root used once and dropped is the stronger form; a kept root saves the root
#             import at every renewal, and its key has to be kept safe for as long as the root lasts.
#   restore   puts the previous generated set back, and keeps the one it replaces as the previous. Refused when the
#             previous set does not check out or is not valid now, and where generate --replace is, before the
#             current set is touched.
#   check     checks the files of every stored pair (a key's mode and owner, certificates alone in the public files),
#             and the selected pair in full: the key against the leaf, the dates of the leaf, its intermediates and
#             its root, the algorithm and the usages, each certificate of the .cert issued by the next, and the chain
#             under the pair's -ca.pem as the one trust anchor where there is one, each file no larger than the
#             service reads, and no certificate twice. It prints what a client sees and an
#             openssl s_client line that verifies a connection. The checks that depend on the service's
#             configuration (AllowedHosts, Session:Host) are the backend's at start.
#   trust     lets this computer trust the generated set's root, for websites alone: writes it to
#             /etc/pki/ca-trust/source/atr-web-eye-ca.pem in OpenSSL's trusted form with the use serverAuth, and runs
#             update-ca-trust. Firefox and every program on the system's store then accept the service's certificate.
#             It replaces the root an earlier trust wrote, so it is run again after generate --replace. Refused while an
#             operator's pair is selected, whose CA is not this script's to trust. No other command changes the store.
#   untrust   removes that file and runs update-ca-trust.
#   state     predicts what the directory holds once a stopped publication is finished or undone: absent,
#             pair <file> (the .cert the service selects, which may still fail check), none, or partial (files of the
#             generated set without its .cert); and on a second line, when one is stopped, what the next run does
#             with it: pending complete, pending complete-unusable (finished, and then not valid at that time),
#             pending withdraw, pending undo or pending discard. Changes nothing, and fails where the next run would.
#
# The service selects the .cert whose complete file name is last in byte order, with the .key of the same base name,
# as cockpit-tls does. A file counts when it is a regular file, not a link, named <base>.cert, <base>.key or
# <base>-ca.pem, the base matching [A-Za-z0-9][A-Za-z0-9.-]{0,63}; check reports every other entry. A name with _ never
# counts: systemd loads the directory recursively and names a file below it after its path, / turned into _, so a pair
# in a subdirectory, which check refuses, is never selected either.
# atr-web-eye.service loads the directory with LoadCredential=, which copies the files when the service starts: a
# changed file reaches the service at its next restart.
#
# Publication. The .cert selects a pair, so a set is published certificate last, and a run that stops leaves the old
# set complete, no 0-self-signed.cert at all (a start then finds no generated pair and stops), or the new set
# complete; never a leaf beside another generation's root. The steps, each named in ws-certs.new/phase before it
# begins:
#
#   staged      the new set is in ws-certs.new (0700, beside the directory, which the unit does not load), checked as
#               a whole: modes, the key of the leaf, the leaf issued by the root, the names asked for. A set without
#               this phase was not checked, and the next run drops it;
#   retiring    the current generated set moves into ws-certs.new/replaced, its .cert first;
#   publishing  the new key and the new root move into ws-certs.d, then the new .cert;
#   committing  ws-certs.new/replaced becomes ws-certs.previous, which restore returns to, and ws-certs.new goes.
#
# The phase says which generation each file belongs to. The next run of any command finishes a pending set that is
# intact and valid at that run's time. One that is not is withdrawn while the phase is staged, and undone after: the
# replaced set comes back. Either way a set a restore took from ws-certs.previous goes back there. A state it cannot
# explain, a committing phase without an intact generated set in place among them, stays as it is, with the reason.
# A generate or a restore that finishes, withdraws or undoes a stopped publication stops there: running it again
# starts a new one. The files of a set take the generated set's modes and owner before they are published. The
# phases cover a process that stops with its files intact; the script does not sync, so they promise nothing across
# a power loss. The time in a new root's name differs from the current and the previous root's, since a generation
# in the same second as either waits for the next.
#
# Options:
#
#   --root DIR          act on DIR/etc/atr-web/eye instead of /etc/atr-web/eye (tests/packaging)
#   --credentials DIR   act on a development credentials directory (the development guide): the set is written as
#                       tls_0-self-signed.cert, tls_0-self-signed.key and tls_0-self-signed-ca.pem, the names
#                       systemd gives the files of LoadCredential=tls:<directory>, and is owned by the caller
#   --lock-fd N         the caller (install.sh) holds the lock on descriptor N; without it the script takes the lock
#                       itself: /run/lock/atr-web-install.lock, or the directory of --root or --credentials
#   generate only:
#   --replace           replace an existing generated set
#   --tls-org ORG       the organisation in both subjects: letters, digits, space . _ -, starting with a letter or
#                       a digit and not ending in a space. Default DagNodes, or the root's on a regeneration
#   --tls-unit UNIT     the organisational unit, in the same form. Default WEB, or the root's on a regeneration: the
#                       script cannot know a host's environment, so a unit such as PROD is the operator's to state
#   --tls-node LABEL    what the root vouches for, in its common name: [a-z0-9][a-z0-9.-]*; default the host's short
#                       name in lower case, or the root's on a regeneration
#   --tls-host NAME     a DNS name of the leaf; given once or more, it states the whole set. Default atr-eye.localhost,
#                       or the leaf's names on a regeneration
#   --tls-ip ADDRESS    an IP address of the leaf, without brackets; given once or more, it states the whole set.
#                       Default none, or the leaf's addresses on a regeneration
#   --tls-no-ip         no IP address
#   --tls-algorithm A   ecdsa-p384 (default, with SHA-384), ml-dsa-65 or ml-dsa-87, for the root and the leaf alike;
#                       a regeneration keeps the leaf's
#   --tls-keep-root DIR keep the new root: its key, encrypted PKCS #8 (AES-256, PBKDF2-SHA256 with 600000 iterations)
#                       under a passphrase of 12 characters or more read twice from the terminal, and its certificate,
#                       as atr-web-eye-root_<label>_<time>.key and .pem in DIR. DIR is an existing directory, given as
#                       an absolute path, outside /etc/atr-web/eye: an external encrypted drive, mounted for the run, is
#                       the place for it. A file there is never replaced. Without the option nothing is kept
#   --tls-root-days N   how long a kept root lasts: 397 to 3650 days, 1826 by default
#   --tls-root-key FILE sign the leaf under a kept root: FILE is the .key this script kept, the .pem beside it is the
#                       root, and its passphrase is read once from the terminal. The organisation, the unit, the label
#                       and the algorithm are the root's; the names stay inside its name constraints, so a new name
#                       needs a new root; the leaf ends with the root at the latest, and the root has more than 30 days
#                       left
#   --dry-run           check the inputs and print what would be generated; change nothing, take no lock
#
# Test hooks, read only with --root or --credentials: ATR_WEB_CERT_STOP_AFTER=<step> exits with status 97 where a
# run could be stopped (staging, staged, replaced-cert, replaced, new-key, new-root, published, previous-removed,
# previous-kept, restore-staged, rollback-returned, rollback-displaced), and ATR_WEB_NOW (Unix seconds) is the time
# check, restore and recovery compare the dates with.
set -euo pipefail
umask 077
export LC_ALL=C

readonly GENERATED_BASE=0-self-signed
readonly LIFETIME_DAYS=397 WARN_DAYS=30 PORT=28626 DEV_PORT=38610
# The largest TLS file the service reads (CredentialFiles.MaxTlsFileLength).
readonly MAX_FILE_BYTES=262144
# A kept root (--tls-keep-root): how long it lasts, and how its key is encrypted.
readonly KEPT_ROOT_DAYS=1826 MAX_ROOT_DAYS=3650 MIN_PASSPHRASE=12 KEPT_KEY_ITERATIONS=600000
readonly SUFFIXES=(.cert .key -ca.pem)
readonly BASE_FORM='[A-Za-z0-9][A-Za-z0-9.-]{0,63}'
readonly ORG_FORM='^[A-Za-z0-9]([A-Za-z0-9 ._-]*[A-Za-z0-9._-])?$'
readonly NODE_FORM='^[a-z0-9][a-z0-9.-]*$'
readonly DNS_FORM='^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?(\.[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?)*$'
# The root's common name around its three parts: "<org> <unit> (<label>) ATR Web Root CA <YYYYMMDDTHHMMSSZ>".
readonly ROOT_CN_TEXT=' ATR Web Root CA '
readonly DEFAULT_ORG=DagNodes DEFAULT_UNIT=WEB

die() {
    printf 'atr-web-certificate.sh: %s\n' "$1" >&2
    exit 1
}
say() { printf 'atr-web-certificate.sh: %s\n' "$1"; }

usage='usage: atr-web-certificate.sh generate|restore|check|trust|untrust|state [--root DIR | --credentials DIR] [--lock-fd N]
       generate: [--replace] [--dry-run] [--tls-org ORG] [--tls-unit UNIT] [--tls-node LABEL] [--tls-host NAME]...
                 [--tls-ip ADDRESS]... [--tls-no-ip] [--tls-algorithm ecdsa-p384|ml-dsa-65|ml-dsa-87]
                 [--tls-keep-root DIR [--tls-root-days N] | --tls-root-key FILE]'

(($# > 0)) || die "${usage}"
command="$1"
shift
case "${command}" in
    generate | restore | check | trust | untrust | state) ;;
    *) die "unknown command ${command}; ${usage}" ;;
esac

root="" credentials="" lock_fd="" replace=no dry_run=no
org="" unit="" node="" algorithm="" hosts_given=no ips_given=no keep_root="" root_key="" root_days=""
hosts=() ips=()
while (($# > 0)); do
    case "$1" in
        --root | --credentials | --lock-fd | --tls-org | --tls-unit | --tls-node | --tls-host | --tls-ip | --tls-algorithm \
            | --tls-keep-root | --tls-root-key | --tls-root-days)
            [[ $# -ge 2 && -n "$2" ]] || die "$1 needs a value"
            case "$1" in
                --root) root="$2" ;;
                --credentials) credentials="$2" ;;
                --lock-fd) lock_fd="$2" ;;
                --tls-org) org="$2" ;;
                --tls-unit) unit="$2" ;;
                --tls-node) node="$2" ;;
                --tls-host) hosts+=("$2") hosts_given=yes ;;
                --tls-ip) ips+=("$2") ips_given=yes ;;
                --tls-algorithm) algorithm="$2" ;;
                --tls-keep-root) keep_root="$2" ;;
                --tls-root-key) root_key="$2" ;;
                --tls-root-days) root_days="$2" ;;
            esac
            shift 2
            ;;
        --tls-no-ip)
            ips=() ips_given=yes
            shift
            ;;
        --replace)
            replace=yes
            shift
            ;;
        --dry-run)
            dry_run=yes
            shift
            ;;
        *) die "unknown argument $1; ${usage}" ;;
    esac
done
generation_options_given() {
    [[ "${replace}" == yes || "${dry_run}" == yes || "${hosts_given}" == yes || "${ips_given}" == yes ]] \
        || [[ -n "${org}${unit}${node}${algorithm}${keep_root}${root_key}${root_days}" ]]
}
if [[ "${command}" != generate ]] && generation_options_given; then
    die "the --tls- options, --replace and --dry-run belong to generate"
fi
[[ -z "${root}" || -z "${credentials}" ]] || die "--root and --credentials exclude each other"
[[ -z "${lock_fd}" || "${lock_fd}" =~ ^[0-9]+$ ]] || die "--lock-fd needs a descriptor number"
[[ -z "${keep_root}" || -z "${root_key}" ]] || die "--tls-keep-root and --tls-root-key exclude each other: the first
  keeps a new root, the second signs under one that was kept"
if [[ -n "${root_days}" ]]; then
    [[ -n "${keep_root}" ]] || die "--tls-root-days sets how long a root kept with --tls-keep-root lasts"
    { [[ "${root_days}" =~ ^[1-9][0-9]{0,3}$ ]] && ((root_days >= LIFETIME_DAYS && root_days <= MAX_ROOT_DAYS)); } \
        || die "--tls-root-days ${root_days}: ${LIFETIME_DAYS} to ${MAX_ROOT_DAYS} days"
fi
if [[ -n "${credentials}" ]]; then
    [[ "${credentials}" == /* && -d "${credentials}" ]] || die "--credentials needs an existing absolute directory"
fi

# The certificate directory, the directories beside it, and the prefix its files carry. A development credentials
# directory holds what systemd would pass: the files with the prefix tls_, beside api-keys and session-key.
if [[ -n "${credentials}" ]]; then
    readonly CERT_DIR="${credentials}" PREFIX=tls_ PARENT="${credentials}"
else
    readonly CERT_DIR="${root}/etc/atr-web/eye/ws-certs.d" PREFIX="" PARENT="${root}/etc/atr-web/eye"
fi
readonly STAGING_DIR="${PARENT}/ws-certs.new" PREVIOUS_DIR="${PARENT}/ws-certs.previous"
readonly DISPLACED_DIR="${STAGING_DIR}/replaced" PHASE_FILE="${STAGING_DIR}/phase"
# generate or restore: where the pending set came from, and where it goes when it is withdrawn or undone.
readonly ORIGIN_FILE="${STAGING_DIR}/origin"
# Written before a publication creates the certificate directory, so that an undo removes the directory it created.
readonly CREATED_MARK="${STAGING_DIR}/created-certificate-directory"
readonly SCRATCH="${root}${credentials}"
# The system's trust store: the directory for a certificate in the trusted form (its README), and this script's file.
readonly TRUST_DIR="${root}/etc/pki/ca-trust/source" TRUST_BUNDLE=/etc/pki/ca-trust/extracted/pem/tls-ca-bundle.pem
readonly TRUST_FILE="${TRUST_DIR}/atr-web-eye-ca.pem"
if [[ -n "${credentials}" && "${command}" == *trust ]]; then
    die "${command} acts on the system's trust store, and a development credentials directory has no place in it"
fi

# The account that owns what the script writes: root on the host, the caller on a scratch or development tree.
owned_by_root=no
if ((EUID == 0)) && [[ -z "${credentials}" ]]; then
    owned_by_root=yes
fi
readonly owned_by_root

for tool in openssl flock od date stat awk mktemp uname sleep; do
    command -v "${tool}" > /dev/null || die "${tool} not found; nothing was changed"
done

# What an exit removes: a set being written, which a failure must not leave behind, and the temporary files.
discard_on_failure="" work_dir="" issue_log=""
# The files of a kept root this run wrote, which a failure before the set is staged removes: such a root is in no set.
discard_kept=()
# The kept root's files stage_set names.
kept_key="" kept_cert=""
cleanup() {
    local path
    for path in "${discard_on_failure}" "${work_dir}" "${issue_log}"; do
        if [[ -n "${path}" ]]; then
            rm -rf -- "${path}"
        fi
    done
    for path in "${discard_kept[@]}"; do
        rm -f -- "${path}"
    done
}
trap cleanup EXIT

# stop_after <step>: a scratch run exits here when ATR_WEB_CERT_STOP_AFTER names the step, as a run stopped there
# would, leaving the publication as it is; tests/packaging/certificate.sh shows what the next run makes of it.
# A run on the host does not read the variable.
stop_after() {
    if [[ -n "${SCRATCH}" && "${ATR_WEB_CERT_STOP_AFTER:-}" == "$1" ]]; then
        printf 'atr-web-certificate.sh: stopped after %s, as the test asked\n' "$1" >&2
        discard_on_failure=""
        cleanup
        trap - EXIT
        exit 97
    fi
}

now() {
    if [[ -n "${SCRATCH}" && -n "${ATR_WEB_NOW:-}" ]]; then
        printf '%s\n' "${ATR_WEB_NOW}"
    else
        date -u +%s
    fi
}

# take_lock: one run at a time over the directory, install.sh included. flock belongs to an open file description,
# so install.sh passes the descriptor it holds (--lock-fd), on which the call succeeds at once; a script that opened
# the lock file again would wait for its own caller.
take_lock() {
    if [[ -n "${lock_fd}" ]]; then
        [[ -e "/proc/self/fd/${lock_fd}" ]] || die "--lock-fd ${lock_fd} is not an open descriptor"
        flock -n "${lock_fd}" || die "the lock on descriptor ${lock_fd} is held by another run; nothing was changed"
        return 0
    fi
    if [[ -n "${credentials}" ]]; then
        exec {lock}< "${credentials}"
    elif [[ -n "${root}" ]]; then
        mkdir -p -- "${root}"
        exec {lock}< "${root}"
    else
        exec {lock}> /run/lock/atr-web-install.lock
    fi
    flock -n "${lock}" || die "another install.sh or atr-web-certificate.sh is running on this tree; nothing was changed"
}

# set_mode <mode> <path>: the mode, and root:root on the host. A five-digit mode clears a set-group-ID bit a directory
# took from its parent; with a default ACL on the parent, chmod also sets the ACL's mask, which the mode then bounds.
set_mode() {
    chmod "$1" -- "$2"
    if [[ "${owned_by_root}" == yes ]]; then
        chown root:root -- "$2"
    fi
}

make_private_dir() {
    mkdir -m 0700 -- "$1"
    set_mode 00700 "$1"
}

move() { mv -T -- "$1" "$2"; }

# eligible <path>: a regular file that is not a link, as systemd passes one. A file that is not eligible is not
# opened.
eligible() { [[ -f "$1" && ! -L "$1" ]]; }

live_generated_path() { printf '%s/%s%s%s\n' "${CERT_DIR}" "${PREFIX}" "${GENERATED_BASE}" "$1"; }
staged_path() { printf '%s/%s%s\n' "${STAGING_DIR}" "${GENERATED_BASE}" "$1"; }
displaced_path() { printf '%s/%s%s\n' "${DISPLACED_DIR}" "${GENERATED_BASE}" "$1"; }
previous_path() { printf '%s/%s%s\n' "${PREVIOUS_DIR}" "${GENERATED_BASE}" "$1"; }

# pem_labels <file>: prints the label of each PEM block, one per line, and fails when the file holds anything else
# than blocks and blank lines, or a block that does not close. Lines inside a block are base64.
pem_labels() {
    awk '
        { sub(/\r$/, "") }
        !inside && /^-----BEGIN [A-Z0-9 ]+-----$/ { label = substr($0, 12, length($0) - 16); inside = 1; next }
        !inside && /^[ \t]*$/ { next }
        !inside { bad = 1; exit }
        $0 == "-----END " label "-----" { print label; inside = 0; next }
        /^[A-Za-z0-9+\/= \t]+$/ { next }
        { bad = 1; exit }
        END { if (bad || inside) exit 1 }
    ' "$1"
}

# labels_are <file> <label...>: the file is PEM and holds exactly these blocks, in this order. The parser's status is
# read before its output, which can be complete before a later line fails.
labels_are() {
    local file="$1" labels
    shift
    labels="$(pem_labels "${file}" 2> /dev/null)" || return 1
    [[ "${labels}" == "$(printf '%s\n' "$@")" ]]
}

# split_certs <file> <directory>: writes each CERTIFICATE block to <directory>/<n>.pem from 0 and prints the count.
split_certs() {
    awk -v dir="$2" '
        { sub(/\r$/, "") }
        /^-----BEGIN CERTIFICATE-----$/ { file = dir "/" (n + 0) ".pem"; n++ }
        file != "" { print > file }
        /^-----END CERTIFICATE-----$/ { close(file); file = "" }
        END { print n + 0 }
    ' "$1"
}

public_key_of_cert() { openssl x509 -in "$1" -noout -pubkey 2> /dev/null; }
public_key_of_key() { openssl pkey -in "$1" -pubout 2> /dev/null; }
fingerprint() { openssl x509 -in "$1" -noout -fingerprint -sha256 | sed 's/^[^=]*=//'; }
subject_of() { openssl x509 -in "$1" -noout -subject -nameopt RFC2253 | sed 's/^subject=//'; }
# shown_name <file> subject|issuer: the name as people read it, O first: O=DagNodes, OU=PROD, CN=atr-eye.localhost.
shown_name() { openssl x509 -in "$1" -noout "-$2" -nameopt RFC2253,sep_comma_plus_space,-dn_rev | sed 's/^[a-z]*=//'; }
utc() { date -u -d "@$1" +%Y-%m-%dT%H:%M:%SZ; }

# date_of <file> startdate|enddate: the date in Unix seconds; fails when openssl cannot read the file.
date_of() {
    local text
    text="$(openssl x509 -in "$1" -noout "-$2" 2> /dev/null)" || return 1
    date -u -d "${text#*=}" +%s
}

# read_subject_alt_names <file> DNS|IP: the leaf's DNS names or IP addresses, one per line, the addresses in canonical
# form. Fails when openssl cannot read the file or an address cannot be read back.
read_subject_alt_names() {
    local text entry
    text="$(openssl x509 -in "$1" -noout -ext subjectAltName 2> /dev/null)" || return 1
    while IFS= read -r entry; do
        case "$2:${entry}" in
            DNS:DNS:*) printf '%s\n' "${entry#DNS:}" ;;
            IP:"IP Address:"*) canonical_ip "${entry#IP Address:}" || return 1 ;;
        esac
    done < <(tail -n +2 <<< "${text}" | tr ',' '\n' | sed 's/^ *//')
}

# canonical_ip <address>: the address in one form, so that a repeated address is recognised: IPv4 in dotted decimal
# without leading zeros, IPv6 in lower case without leading zeros and with the longest run of two or more zero
# groups written :: (RFC 5952). Fails for text that is not an address.
canonical_ip() {
    local text="$1" octet out="" i
    if [[ "${text}" =~ ^([0-9]{1,3})\.([0-9]{1,3})\.([0-9]{1,3})\.([0-9]{1,3})$ ]]; then
        # The octet test below is a match of its own, which replaces BASH_REMATCH.
        local -a octets=("${BASH_REMATCH[@]:1}")
        for octet in "${octets[@]}"; do
            [[ "${octet}" =~ ^(0|[1-9][0-9]*)$ ]] && ((octet <= 255)) || return 1
            out+="${out:+.}${octet}"
        done
        printf '%s\n' "${out}"
        return 0
    fi
    [[ "${text}" == *:* && "${text}" =~ ^[0-9A-Fa-f:.]+$ && "${text}" != *:::* ]] || return 1
    # A colon at either end belongs to a ::; read would split a lone one off as an empty group and drop it.
    if [[ ("${text}" == :* && "${text}" != ::*) || ("${text}" == *: && "${text}" != *::) ]]; then
        return 1
    fi
    # An IPv4 tail (::ffff:192.0.2.1) becomes the two groups it stands for.
    if [[ "${text}" =~ ^(.*:)([0-9]{1,3}(\.[0-9]{1,3}){3})$ ]]; then
        local head="${BASH_REMATCH[1]}" v4
        v4="$(canonical_ip "${BASH_REMATCH[2]}")" || return 1
        local -a o
        IFS=. read -r -a o <<< "${v4}"
        text="${head}$(printf '%x:%x' $((o[0] * 256 + o[1])) $((o[2] * 256 + o[3])))"
    fi
    local left="${text}" right="" compressed=no
    if [[ "${text}" == *::* ]]; then
        [[ "${text#*::}" != *::* ]] || return 1
        left="${text%%::*}" right="${text#*::}" compressed=yes
    fi
    local -a lg=() rg=() groups=()
    [[ -z "${left}" ]] || IFS=: read -r -a lg <<< "${left}"
    [[ -z "${right}" ]] || IFS=: read -r -a rg <<< "${right}"
    local count=$((${#lg[@]} + ${#rg[@]}))
    if [[ "${compressed}" == yes ]]; then
        ((count <= 7)) || return 1
    else
        ((count == 8)) || return 1
    fi
    local group
    for group in "${lg[@]}"; do groups+=("${group}"); done
    if [[ "${compressed}" == yes ]]; then
        for ((i = count; i < 8; i++)); do groups+=(0); done
    fi
    for group in "${rg[@]}"; do groups+=("${group}"); done
    for i in "${!groups[@]}"; do
        [[ "${groups[i]}" =~ ^[0-9A-Fa-f]{1,4}$ ]] || return 1
        groups[i]=$((16#${groups[i]}))
    done
    local best=-1 best_length=0 start=-1
    for ((i = 0; i < 8; i++)); do
        if ((groups[i] == 0)); then
            ((start >= 0)) || start=${i}
            if ((i - start + 1 > best_length)); then
                best=${start} best_length=$((i - start + 1))
            fi
        else
            start=-1
        fi
    done
    ((best_length >= 2)) || best=-1
    out=""
    for ((i = 0; i < 8; i++)); do
        if ((i == best)); then
            out+="::"
            i=$((best + best_length - 1))
            continue
        fi
        [[ -z "${out}" || "${out}" == *:: ]] || out+=":"
        out+="$(printf '%x' "${groups[i]}")"
    done
    printf '%s\n' "${out}"
}

# algorithm_of <certificate>: ecdsa-p384, ml-dsa-65 or ml-dsa-87, or fails for a key of another kind.
algorithm_of() {
    local text
    text="$(openssl x509 -in "$1" -noout -text 2> /dev/null)" || return 1
    if grep -q 'Public Key Algorithm: id-ecPublicKey' <<< "${text}" && grep -q 'NIST CURVE: P-384' <<< "${text}"; then
        printf 'ecdsa-p384\n'
    elif grep -q 'Public Key Algorithm: ML-DSA-65' <<< "${text}"; then
        printf 'ml-dsa-65\n'
    elif grep -q 'Public Key Algorithm: ML-DSA-87' <<< "${text}"; then
        printf 'ml-dsa-87\n'
    else
        return 1
    fi
}

is_certificate_filename() { [[ "$1" =~ ^${BASE_FORM}(\.cert|\.key|-ca\.pem)$ ]]; }

# select_pair: selected_base is the base name of the .cert that is last in byte order among the files that count,
# or empty. The comparison is on complete file names, so a.cert sorts after a-b.cert.
select_pair() {
    local path name
    selected_base=""
    [[ -d "${CERT_DIR}" ]] || return 1
    for path in "${CERT_DIR}/${PREFIX}"*.cert; do
        name="${path##*/}"
        name="${name#"${PREFIX}"}"
        if eligible "${path}" && is_certificate_filename "${name}"; then
            selected_base="${name%.cert}"
        fi
    done
    [[ -n "${selected_base}" ]]
}

# verify_generated_set_integrity <cert> <key> <root>: the three files are one set of the form this script writes:
# one certificate in each public file, one key, the key of the leaf, the leaf issued by that root and by no other
# for a TLS server, the root signed by its own key. Dates are not looked at: whether the set serves now is apart.
verify_generated_set_integrity() {
    local public
    eligible "$1" && eligible "$2" && eligible "$3" || return 1
    labels_are "$1" CERTIFICATE && labels_are "$3" CERTIFICATE && labels_are "$2" "PRIVATE KEY" || return 1
    public="$(public_key_of_cert "$1")" && [[ -n "${public}" ]] || return 1
    [[ "$(public_key_of_key "$2")" == "${public}" ]] || return 1
    openssl verify -x509_strict -check_ss_sig -purpose sslserver -no_check_time -trusted "$3" "$1" > /dev/null 2>&1
}

# valid_at <time> <certificate...>: each certificate is valid at the time, from its notBefore up to and not
# including its notAfter: openssl verify, and the backend's chain through it, count a certificate as expired at its
# notAfter, so every date check here does too.
valid_at() {
    local t="$1" file start end
    shift
    for file in "$@"; do
        start="$(date_of "${file}" startdate)" && end="$(date_of "${file}" enddate)" || return 1
        ((start <= t && t < end)) || return 1
    done
}

read_phase() {
    if [[ -f "${PHASE_FILE}" ]]; then
        cat -- "${PHASE_FILE}"
    fi
}

# write_phase <directory> <phase>: through a rename, so a stop leaves the phase before or the phase after.
write_phase() {
    printf '%s\n' "$2" > "$1/.phase.new"
    set_mode 0600 "$1/.phase.new"
    move "$1/.phase.new" "$1/phase"
}

# pending_path <suffix>: a file of the set being published: in ws-certs.new until the publishing phase moves it into
# the certificate directory.
pending_path() {
    local staged phase
    staged="$(staged_path "$1")" phase="$(read_phase)"
    if [[ ! -e "${staged}" ]] && [[ "${phase}" == publishing || "${phase}" == committing ]]; then
        live_generated_path "$1"
    else
        printf '%s\n' "${staged}"
    fi
}

# validate_activation_candidate <time> <cert> <key> <root>: the set is intact, and its leaf and root are valid at
# the time: what a set needs before it is published, by a restore or by a recovery alike.
validate_activation_candidate() {
    verify_generated_set_integrity "$2" "$3" "$4" && valid_at "$1" "$2" "$4"
}

candidate_usable() {
    validate_activation_candidate "$1" "$(pending_path .cert)" "$(pending_path .key)" "$(pending_path -ca.pem)"
}

read_origin() {
    if [[ -f "${ORIGIN_FILE}" ]]; then
        cat -- "${ORIGIN_FILE}"
    else
        printf 'generate\n'
    fi
}

# self_signed <certificate>: the certificate's own key verifies its signature (RFC 5280, 3.2), as a root's does.
# A self-issued certificate whose names match but which another key signed, as in a CA's key rollover, is not.
self_signed() { openssl verify -no_check_time -check_ss_sig -trusted "$1" "$1" > /dev/null 2>&1; }

same_certificate() {
    [[ "$(openssl x509 -in "$1" -outform DER 2> /dev/null | sha256sum)" == "$(openssl x509 -in "$2" -outform DER 2> /dev/null | sha256sum)" ]]
}

# live_set_intact: the certificate directory holds the generated set whole, and intact.
live_set_intact() {
    verify_generated_set_integrity "$(live_generated_path .cert)" "$(live_generated_path .key)" \
        "$(live_generated_path -ca.pem)"
}

# classify_publication: what a stopped publication left, and what the next run does with it, at the run's time.
# PUBLICATION is idle (no publication); discard (a set that was never checked, nothing replaced yet); complete
# (a pending set that is intact and valid now); withdraw (a checked set that no longer is, before anything was
# replaced); undo (the same once the replacement began); commit (only ws-certs.previous is left to set, the set in
# place intact; COMMIT_USABLE says whether that set is also valid now); or ambiguous, with PUBLICATION_REASON.
# recover, state and generate --dry-run all read it, at one captured time, so they agree.
classify_publication() {
    PUBLICATION=idle PUBLICATION_REASON="" COMMIT_USABLE=yes PUBLICATION_TIME="$(now)"
    if [[ ! -e "${STAGING_DIR}" && ! -L "${STAGING_DIR}" ]]; then
        return 0
    fi
    if [[ ! -d "${STAGING_DIR}" || -L "${STAGING_DIR}" ]]; then
        PUBLICATION=ambiguous PUBLICATION_REASON="${STAGING_DIR} is not a directory"
        return 0
    fi
    local phase t="${PUBLICATION_TIME}" suffix
    phase="$(read_phase)"
    case "${phase}" in
        "")
            if [[ -e "${DISPLACED_DIR}" ]]; then
                PUBLICATION=ambiguous PUBLICATION_REASON="${DISPLACED_DIR} exists, but ${PHASE_FILE} does not"
            else
                PUBLICATION=discard
            fi
            ;;
        staged)
            if [[ -e "${DISPLACED_DIR}" ]]; then
                PUBLICATION=ambiguous PUBLICATION_REASON="${DISPLACED_DIR} exists before the retiring phase"
            elif candidate_usable "${t}"; then
                PUBLICATION=complete
            else
                PUBLICATION=withdraw
            fi
            ;;
        retiring | publishing)
            if candidate_usable "${t}"; then
                PUBLICATION=complete
            else
                PUBLICATION=undo
            fi
            ;;
        committing)
            PUBLICATION=commit
            for suffix in "${SUFFIXES[@]}"; do
                if [[ -e "$(staged_path "${suffix}")" ]]; then
                    PUBLICATION=ambiguous
                    PUBLICATION_REASON="$(staged_path "${suffix}") is still staged in the committing phase"
                fi
            done
            if [[ "${PUBLICATION}" == commit ]] && ! live_set_intact; then
                PUBLICATION=ambiguous
                PUBLICATION_REASON="the committing phase finds no intact generated set in ${CERT_DIR}"
            elif [[ "${PUBLICATION}" == commit ]] \
                && ! valid_at "${t}" "$(live_generated_path .cert)" "$(live_generated_path -ca.pem)"; then
                # Published already: the bookkeeping is finished, and the run then says the set is not valid now.
                COMMIT_USABLE=no
            fi
            ;;
        *) PUBLICATION=ambiguous PUBLICATION_REASON="${PHASE_FILE} names the phase ${phase}" ;;
    esac
}

# publish_pending_set: the phases from wherever a run stopped, for the set in ws-certs.new.
publish_pending_set() {
    local suffix phase
    phase="$(read_phase)"
    # The files still staged take the generated set's modes and owner before any of them is published: a set
    # a restore takes from ws-certs.previous keeps whatever modes that directory let its files take.
    for suffix in "${SUFFIXES[@]}"; do
        if [[ -e "$(staged_path "${suffix}")" ]]; then
            if [[ "${suffix}" == .key ]]; then
                set_mode 0600 "$(staged_path "${suffix}")"
            else
                set_mode 0644 "$(staged_path "${suffix}")"
            fi
        fi
    done
    if [[ "${phase}" == staged ]]; then
        write_phase "${STAGING_DIR}" retiring
        phase=retiring
    fi
    if [[ "${phase}" == retiring ]]; then
        # Every generated file in the certificate directory is the replaced set's in this phase.
        for suffix in "${SUFFIXES[@]}"; do
            if [[ -e "$(live_generated_path "${suffix}")" ]]; then
                [[ -d "${DISPLACED_DIR}" ]] || make_private_dir "${DISPLACED_DIR}"
                move "$(live_generated_path "${suffix}")" "$(displaced_path "${suffix}")"
                if [[ "${suffix}" == .cert ]]; then
                    stop_after replaced-cert
                fi
            fi
        done
        stop_after replaced
        write_phase "${STAGING_DIR}" publishing
        phase=publishing
    fi
    if [[ "${phase}" == publishing ]]; then
        if [[ ! -d "${CERT_DIR}" ]]; then
            : > "${CREATED_MARK}"
            mkdir -m 0755 -- "${CERT_DIR}"
            set_mode 00755 "${CERT_DIR}"
        fi
        for suffix in .key -ca.pem .cert; do
            if [[ -e "$(staged_path "${suffix}")" ]]; then
                move "$(staged_path "${suffix}")" "$(live_generated_path "${suffix}")"
                case "${suffix}" in
                    .key) stop_after new-key ;;
                    -ca.pem) stop_after new-root ;;
                    .cert) stop_after published ;;
                esac
            fi
        done
        write_phase "${STAGING_DIR}" committing
    fi
    if [[ -d "${DISPLACED_DIR}" ]]; then
        rm -rf -- "${PREVIOUS_DIR}"
        stop_after previous-removed
        move "${DISPLACED_DIR}" "${PREVIOUS_DIR}"
        stop_after previous-kept
    fi
    rm -rf -- "${STAGING_DIR}"
}

# rollback_publication: the pending set leaves and the replaced set comes back. In the publishing phase the generated
# files in the certificate directory are the pending set's, and go back into ws-certs.new first; the phase then says
# retiring again, in which every generated file there is the replaced set's. A stop at any point finds a phase that
# tells the files apart.
rollback_publication() {
    local suffix
    if [[ "$(read_phase)" == publishing ]]; then
        for suffix in "${SUFFIXES[@]}"; do
            if [[ -e "$(live_generated_path "${suffix}")" && ! -e "$(staged_path "${suffix}")" ]]; then
                move "$(live_generated_path "${suffix}")" "$(staged_path "${suffix}")"
            fi
        done
        write_phase "${STAGING_DIR}" retiring
        stop_after rollback-returned
    fi
    if [[ -d "${DISPLACED_DIR}" ]]; then
        for suffix in .key -ca.pem .cert; do
            if [[ -e "$(displaced_path "${suffix}")" ]]; then
                move "$(displaced_path "${suffix}")" "$(live_generated_path "${suffix}")"
                stop_after rollback-displaced
            fi
        done
    fi
    if [[ -e "${CREATED_MARK}" ]]; then
        rmdir -- "${CERT_DIR}" 2> /dev/null || true
    fi
    drop_pending_set
}

# drop_pending_set: the pending set leaves ws-certs.new. A set a restore took from ws-certs.previous goes back there,
# so the operator keeps what there was to return to; a generated one is removed.
drop_pending_set() {
    if [[ "$(read_origin)" == restore && ! -e "${PREVIOUS_DIR}" ]]; then
        rmdir -- "${DISPLACED_DIR}" 2> /dev/null || true
        rm -f -- "${CREATED_MARK}"
        move "${STAGING_DIR}" "${PREVIOUS_DIR}"
        rm -f -- "${PREVIOUS_DIR}/phase" "${PREVIOUS_DIR}/origin"
    else
        rm -rf -- "${STAGING_DIR}"
    fi
}

# recover: finishes, withdraws or undoes what a stopped publication left. RECOVERY is none, discarded, completed,
# completed-unusable (finished, and the set it had published is not valid now), withdrawn or undone.
recover() {
    RECOVERY=none
    classify_publication
    case "${PUBLICATION}" in
        idle) ;;
        discard)
            say "an earlier run stopped before the set it wrote was checked; dropping that set"
            rm -rf -- "${STAGING_DIR}"
            RECOVERY=discarded
            ;;
        complete | commit)
            say "an earlier run stopped while it published a set that checks out; finishing that publication"
            publish_pending_set
            RECOVERY=completed
            if [[ "${COMMIT_USABLE}" == no ]]; then
                RECOVERY=completed-unusable
            fi
            ;;
        withdraw)
            say "an earlier run stopped before it published a set that is no longer intact or not valid now; withdrawing it, and the set in use stays"
            drop_pending_set
            RECOVERY=withdrawn
            ;;
        undo)
            say "an earlier run stopped while it published a set that is not intact or not valid now; putting back the set it replaced"
            rollback_publication
            RECOVERY=undone
            ;;
        ambiguous)
            die "${PUBLICATION_REASON}: an earlier run left a state this script does not explain, and it changed
  nothing. Compare the files in ${STAGING_DIR} with ${CERT_DIR}, keep the set that belongs in ${CERT_DIR}, and
  remove ${STAGING_DIR}"
            ;;
    esac
}

# stop_after_recovery <command>: a generate or a restore that finished or undid a stopped publication goes no further.
stop_after_recovery() {
    case "${RECOVERY}" in
        completed)
            say "$1 makes no further change in this run; running it again starts a new one. The set in use:"
            report_set
            exit 0
            ;;
        completed-unusable)
            local leaf
            leaf="$(live_generated_path .cert)"
            die "the stopped publication is finished, but the set it published is not valid at
  $(utc "${PUBLICATION_TIME}") (its leaf runs from $(utc "$(date_of "${leaf}" startdate)") to $(utc "$(date_of "${leaf}" enddate)")),
  and clients refuse it. $(if previous_usable "${PUBLICATION_TIME}"; then printf 'restore returns to the previous set, which is valid then.'; else printf 'There is no previous set valid then; generate --replace draws a new one.'; fi)
  $1 made no other change"
            ;;
        undone | withdrawn)
            die "the set in use is the one the stopped run would have replaced; $1 made no other change, and running
  it again starts a new one"
            ;;
    esac
}

# predict: the certificate directory once the next run has dealt with a stopped publication: EXISTS, GEN_CERT and
# GEN_REST (a key or a root of the generated set) are yes or no. GEN_CERT counts the generated .cert as the selection
# counts any other, a regular file that is not a link, wherever it comes back from.
predict() {
    EXISTS=no GEN_CERT=no GEN_REST=no
    if [[ -d "${CERT_DIR}" ]]; then EXISTS=yes; fi
    local phase suffix
    phase="$(read_phase)"
    case "${PUBLICATION}" in
        complete | commit)
            EXISTS=yes GEN_CERT=yes GEN_REST=yes
            return 0
            ;;
        undo) ;;
        *)
            if eligible "$(live_generated_path .cert)"; then GEN_CERT=yes; fi
            if [[ -e "$(live_generated_path .key)" || -e "$(live_generated_path -ca.pem)" ]]; then GEN_REST=yes; fi
            return 0
            ;;
    esac
    # The undo: in the publishing phase the generated files in the directory leave; the replaced ones come back.
    for suffix in .key -ca.pem; do
        if [[ -e "$(displaced_path "${suffix}")" ]] \
            || [[ "${phase}" == retiring && -e "$(live_generated_path "${suffix}")" ]]; then
            GEN_REST=yes
        fi
    done
    if eligible "$(displaced_path .cert)" || { [[ "${phase}" == retiring ]] && eligible "$(live_generated_path .cert)"; }; then
        GEN_CERT=yes
    fi
    # The undo removes a directory it created only when it is empty: the three files of the generated set leave it,
    # and any other entry keeps it, a name that merely starts like theirs included.
    if [[ -e "${CREATED_MARK}" && "${GEN_CERT}${GEN_REST}" == nono ]] \
        && [[ -z "$(find "${CERT_DIR}" -mindepth 1 -maxdepth 1 ! -name "${PREFIX}${GENERATED_BASE}.cert" \
            ! -name "${PREFIX}${GENERATED_BASE}.key" ! -name "${PREFIX}${GENERATED_BASE}-ca.pem" -print -quit 2> /dev/null)" ]]; then
        EXISTS=no
    fi
    return 0
}

cmd_state() {
    classify_publication
    [[ "${PUBLICATION}" != ambiguous ]] || die "${PUBLICATION_REASON}: the next run changes nothing until it is resolved"
    predict
    if [[ "${EXISTS}" == no ]]; then
        printf 'absent\n'
    else
        local path name selected=""
        for path in "${CERT_DIR}/${PREFIX}"*.cert; do
            name="${path##*/}"
            name="${name#"${PREFIX}"}"
            if eligible "${path}" && [[ "${name}" != "${GENERATED_BASE}.cert" ]] && is_certificate_filename "${name}"; then
                selected="${name}"
            fi
        done
        if [[ "${GEN_CERT}" == yes && (-z "${selected}" || "${GENERATED_BASE}.cert" > "${selected}") ]]; then
            selected="${GENERATED_BASE}.cert"
        fi
        if [[ -n "${selected}" ]]; then
            printf 'pair %s\n' "${selected}"
        elif [[ "${GEN_REST}" == yes ]]; then
            printf 'partial\n'
        else
            printf 'none\n'
        fi
    fi
    case "${PUBLICATION}" in
        complete) printf 'pending complete\n' ;;
        commit)
            if [[ "${COMMIT_USABLE}" == yes ]]; then
                printf 'pending complete\n'
            else
                printf 'pending complete-unusable\n'
            fi
            ;;
        undo) printf 'pending undo\n' ;;
        withdraw) printf 'pending withdraw\n' ;;
        discard) printf 'pending discard\n' ;;
    esac
}

# root_stamp_taken <stamp>: the current or the previous generated root carries this time in its name.
root_stamp_taken() {
    local file
    for file in "$(live_generated_path -ca.pem)" "$(previous_path -ca.pem)"; do
        if eligible "${file}" && [[ "$(subject_of "${file}" 2> /dev/null)" == *" $1,"* ]]; then
            return 0
        fi
    done
    return 1
}

# read_root_parts <root>: root_org, root_unit, root_node and root_stamp from the subject this script gives a root,
# O=<org>, OU=<unit>, CN=<org> <unit> (<label>) ATR Web Root CA <time>; fails for any other subject.
read_root_parts() {
    local subject cn
    subject="$(subject_of "$1" 2> /dev/null)" || return 1
    [[ "${subject}" =~ ^CN=([^,]+),OU=([^,]+),O=([^,]+)$ ]] || return 1
    cn="${BASH_REMATCH[1]}" root_unit="${BASH_REMATCH[2]}" root_org="${BASH_REMATCH[3]}"
    [[ "${cn}" =~ ^(.*)\ \(([a-z0-9][a-z0-9.-]*)\)${ROOT_CN_TEXT}([0-9]{8}T[0-9]{6}Z)$ \
        && "${BASH_REMATCH[1]}" == "${root_org} ${root_unit}" ]] || return 1
    root_node="${BASH_REMATCH[2]}" root_stamp="${BASH_REMATCH[3]}"
}

# outside_parent <dir>: <dir>, its links resolved, is neither the directory that holds the certificate directory
# (/etc/atr-web/eye, or the development credentials directory) nor inside it. The unit passes ws-certs.d to the service,
# and /etc/atr-web/eye is readable to every local account, so a kept root's key stays out of both.
outside_parent() {
    local dir parent
    dir="$(cd -- "$1" 2> /dev/null && pwd -P)" || return 1
    parent="$(cd -- "${PARENT}" 2> /dev/null && pwd -P)" || return 0
    [[ "${dir}" != "${parent}" && "${dir}" != "${parent}/"* ]]
}

# has_terminal: the run can ask for a passphrase, which a kept root's key takes from the terminal alone.
has_terminal() { { : < /dev/tty; } 2> /dev/null; }

# check_kept_root_options: --tls-keep-root and --tls-root-key, checked before any change. For --tls-root-key, the
# kept root's organisation, unit, label and algorithm become the generation's: an option that names another one is
# refused. kept_root_cert is the root beside the key.
kept_root_cert=""
check_kept_root_options() {
    if [[ -n "${keep_root}" ]]; then
        [[ "${keep_root}" == /* && -d "${keep_root}" ]] || die "--tls-keep-root ${keep_root}: an existing directory,
  given as an absolute path; the script does not create it, so that a mistyped path does not put the key on this
  host's disk"
        outside_parent "${keep_root}" || die "--tls-keep-root ${keep_root} lies in ${PARENT}; a kept root's key stays
  outside it, on an external encrypted drive mounted for the run"
    fi
    [[ -n "${root_key}" ]] || return 0
    [[ "${root_key}" == /*.key ]] || die "--tls-root-key ${root_key}: the absolute path of a .key this script kept"
    kept_root_cert="${root_key%.key}.pem"
    eligible "${root_key}" || die "--tls-root-key ${root_key} is not a regular file"
    eligible "${kept_root_cert}" || die "${kept_root_cert}, the root kept beside ${root_key}, is missing"
    outside_parent "${root_key%/*}" || die "--tls-root-key ${root_key} lies in ${PARENT}; a kept root's key stays outside it"
    labels_are "${root_key}" "ENCRYPTED PRIVATE KEY" \
        || die "${root_key} is not a key this script kept: one ENCRYPTED PRIVATE KEY block"
    { labels_are "${kept_root_cert}" CERTIFICATE && self_signed "${kept_root_cert}"; } \
        || die "${kept_root_cert} is not one root certificate signed by its own key"
    read_root_parts "${kept_root_cert}" || die "${kept_root_cert} does not carry the subject this script gives a root"
    local kept_algorithm t end
    kept_algorithm="$(algorithm_of "${kept_root_cert}")" || die "${kept_root_cert} has a key this script does not generate"
    [[ -z "${org}" || "${org}" == "${root_org}" ]] || die "--tls-org ${org}: the kept root's organisation is ${root_org}"
    [[ -z "${unit}" || "${unit}" == "${root_unit}" ]] || die "--tls-unit ${unit}: the kept root's unit is ${root_unit}"
    [[ -z "${node}" || "${node}" == "${root_node}" ]] || die "--tls-node ${node}: the kept root's label is ${root_node}"
    [[ -z "${algorithm}" || "${algorithm}" == "${kept_algorithm}" ]] \
        || die "--tls-algorithm ${algorithm}: the kept root is ${kept_algorithm}, and its leaves use the same algorithm"
    org="${root_org}" unit="${root_unit}" node="${root_node}" algorithm="${kept_algorithm}"
    t="$(now)"
    { end="$(date_of "${kept_root_cert}" enddate)" && valid_at "${t}" "${kept_root_cert}"; } \
        || die "${kept_root_cert} is not valid at $(utc "${t}"); generate without --tls-root-key draws a new root"
    ((end - t > WARN_DAYS * 86400)) || die "${kept_root_cert} ends at $(utc "${end}"), within ${WARN_DAYS} days;
  generate without --tls-root-key draws a new root"
}

# names_within_kept_root: every name the leaf is asked for lies inside the kept root's permitted name constraints, a DNS
# name at or below a permitted one and an address equal to a permitted single address; a leaf with another name would
# not verify under the root.
names_within_kept_root() {
    local text line name permitted ok
    local -a dns=() addresses=() outside=()
    text="$(openssl x509 -in "${kept_root_cert}" -noout -ext nameConstraints 2> /dev/null)" \
        || die "the name constraints of ${kept_root_cert} cannot be read"
    while IFS= read -r line; do
        line="${line#"${line%%[![:space:]]*}"}"
        case "${line}" in
            Excluded:*) break ;;
            DNS:*) dns+=("${line#DNS:}") ;;
            IP:*/255.255.255.255 | IP:*/FFFF:FFFF:FFFF:FFFF:FFFF:FFFF:FFFF:FFFF)
                # A single address, which openssl prints with its full mask; an IPv6 one in eight groups.
                permitted="${line#IP:}"
                if permitted="$(canonical_ip "${permitted%/*}")"; then
                    addresses+=("${permitted}")
                fi
                ;;
        esac
    done <<< "${text}"
    for name in "${hosts[@]}"; do
        ok=no
        for permitted in "${dns[@]}"; do
            [[ "${name}" == "${permitted}" || "${name}" == *".${permitted}" ]] && ok=yes
        done
        [[ "${ok}" == yes ]] || outside+=("${name}")
    done
    for name in "${ips[@]}"; do
        ok=no
        for permitted in "${addresses[@]}"; do
            [[ "${name}" == "${permitted}" ]] && ok=yes
        done
        [[ "${ok}" == yes ]] || outside+=("${name}")
    done
    local allowed=("${dns[@]}" "${addresses[@]}")
    ((${#outside[@]} == 0)) || die "${kept_root_cert} permits the names ${allowed[*]}, and not ${outside[*]};
  a leaf for a new name needs a new root: generate --replace without --tls-root-key"
}

# resolve_inputs: the generation's parts from the options, the set being replaced, and the defaults, checked.
resolve_inputs() {
    local cert ca existing=no dns_text ip_text
    cert="$(live_generated_path .cert)" ca="$(live_generated_path -ca.pem)"
    local old_org="" old_unit="" old_node="" old_algorithm=""
    local -a old_hosts=() old_ips=()
    if [[ "${replace}" == yes && -e "${cert}" ]]; then
        existing=unreadable
        # The names are read back whole or not at all: a regeneration neither drops an address nor falls back to the
        # default name because openssl could not read one.
        if eligible "${cert}" && eligible "${ca}" && old_algorithm="$(algorithm_of "${cert}")" \
            && read_root_parts "${ca}" \
            && dns_text="$(read_subject_alt_names "${cert}" DNS)" && [[ -n "${dns_text}" ]] \
            && ip_text="$(read_subject_alt_names "${cert}" IP)"; then
            old_org="${root_org}" old_unit="${root_unit}" old_node="${root_node}"
            mapfile -t old_hosts <<< "${dns_text}"
            if [[ -n "${ip_text}" ]]; then
                mapfile -t old_ips <<< "${ip_text}"
            fi
            existing=yes
        fi
    fi
    if [[ "${existing}" == unreadable ]]; then
        # The set's parts cannot be read back, so nothing is carried over by guess.
        local missing=()
        [[ -n "${org}" ]] || missing+=(--tls-org)
        [[ -n "${unit}" ]] || missing+=(--tls-unit)
        [[ -n "${node}" ]] || missing+=(--tls-node)
        [[ "${hosts_given}" == yes ]] || missing+=(--tls-host)
        [[ "${ips_given}" == yes ]] || missing+=("--tls-ip or --tls-no-ip")
        [[ -n "${algorithm}" ]] || missing+=(--tls-algorithm)
        ((${#missing[@]} == 0)) || die "${cert} or ${ca} is missing or not in the form this script writes, so the
  regeneration cannot keep its parts; give every input: ${missing[*]}"
    fi
    if [[ "${existing}" == yes ]]; then
        [[ -n "${org}" ]] || org="${old_org}"
        [[ -n "${unit}" ]] || unit="${old_unit}"
        [[ -n "${node}" ]] || node="${old_node}"
        [[ -n "${algorithm}" ]] || algorithm="${old_algorithm}"
        [[ "${hosts_given}" == yes ]] || hosts=("${old_hosts[@]}")
        [[ "${ips_given}" == yes ]] || ips=("${old_ips[@]}")
    fi
    [[ -n "${org}" ]] || org="${DEFAULT_ORG}"
    [[ -n "${unit}" ]] || unit="${DEFAULT_UNIT}"
    [[ "${org}" =~ ${ORG_FORM} ]] || die "--tls-org ${org}: letters, digits, space . _ -, starting with a letter or a digit"
    [[ "${unit}" =~ ${ORG_FORM} ]] || die "--tls-unit ${unit}: letters, digits, space . _ -, starting with a letter or a digit"
    if [[ -z "${node}" ]]; then
        node="$(uname -n)"
        node="${node%%.*}"
        node="${node,,}"
        [[ "${node}" =~ ${NODE_FORM} ]] || die "the host name ${node} is not a label of the form [a-z0-9][a-z0-9.-]*; give --tls-node"
    fi
    [[ "${node}" =~ ${NODE_FORM} ]] || die "--tls-node ${node}: lower-case letters, digits, . and -, starting with a letter or a digit"
    [[ -n "${algorithm}" ]] || algorithm=ecdsa-p384
    case "${algorithm}" in
        ecdsa-p384 | ml-dsa-65 | ml-dsa-87) ;;
        *) die "--tls-algorithm ${algorithm}: ecdsa-p384, ml-dsa-65 or ml-dsa-87" ;;
    esac
    ((${#hosts[@]} > 0)) || hosts=(atr-eye.localhost)

    # Each name once, in the order given; every address in its canonical form.
    local name address seen=" " canonical
    local -a unique=()
    for name in "${hosts[@]}"; do
        [[ "${name}" =~ ${DNS_FORM} && ${#name} -le 253 ]] || die "--tls-host ${name}: a DNS name of lower-case letters,
  digits and hyphens in labels, without a wildcard or a trailing dot"
        [[ ! "${name}" =~ (^|\.)[0-9]+$ ]] || die "--tls-host ${name} ends in a numeric label; an address goes in --tls-ip"
        [[ "${seen}" == *" ${name} "* ]] || unique+=("${name}")
        seen+="${name} "
    done
    hosts=("${unique[@]}")
    unique=() seen=" "
    for address in "${ips[@]}"; do
        canonical="$(canonical_ip "${address}")" || die "--tls-ip ${address}: an IPv4 or IPv6 address, without brackets"
        [[ "${seen}" == *" ${canonical} "* ]] || unique+=("${canonical}")
        seen+="${canonical} "
    done
    ips=("${unique[@]}")

    # X.509 holds a common name to 64 characters (ub-common-name); the root's carries the time, 16 characters.
    local root_cn="${org} ${unit} (${node})${ROOT_CN_TEXT}YYYYMMDDTHHMMSSZ"
    ((${#root_cn} <= 64)) || die "the root's common name \"${org} ${unit} (${node})${ROOT_CN_TEXT}<time>\" has
  ${#root_cn} characters, and X.509 allows 64: shorten --tls-org, --tls-unit or --tls-node, which together have
  $((64 - ${#root_cn} + ${#org} + ${#unit} + ${#node})) characters"
}

# check_tools <algorithm>: what openssl needs for the generation: fixed dates, and the algorithm.
check_tools() {
    openssl req -help 2>&1 | grep -q -- '-not_before' \
        || die "openssl $(openssl version) has no -not_before; the generated set needs OpenSSL 3.4 or later"
    case "$1" in
        ml-dsa-65 | ml-dsa-87)
            openssl list -signature-algorithms 2> /dev/null | grep -qi -- "${1^^}" \
                || die "openssl $(openssl version) does not sign with ${1^^}; OpenSSL 3.5 or later does"
            ;;
    esac
}

key_options() {
    case "$1" in
        ecdsa-p384) printf '%s\n' -algorithm EC -pkeyopt ec_paramgen_curve:P-384 -pkeyopt ec_param_enc:named_curve ;;
        ml-dsa-65) printf '%s\n' -algorithm ML-DSA-65 ;;
        ml-dsa-87) printf '%s\n' -algorithm ML-DSA-87 ;;
    esac
}

describe_algorithm() {
    case "$1" in
        ecdsa-p384) printf 'ECDSA P-384 with SHA-384\n' ;;
        ml-dsa-65) printf 'ML-DSA-65\n' ;;
        ml-dsa-87) printf 'ML-DSA-87\n' ;;
        *) printf '%s\n' "$1" ;;
    esac
}

random_certificate_serial() { printf '0x%s\n' "$(od -An -N16 -tx1 /dev/urandom | tr -d ' \n')"; }

# issue_set: the root and the leaf, signed in a subshell that alone holds the root's key, from the values stage_set
# computed. Tracing and automatic export are off whatever the caller set (bash -x, SHELLOPTS, an exported variable of
# the same name), so the key is in no trace and in no environment of a command; openssl reads it from pipes. The core
# file size limit is 0, which keeps the key out of a core file the kernel writes; a dump piped to a program is the
# host's policy (core(5)). openssl's messages go to the issue log; they hold no key. A kept root's passphrase lives in
# the same subshell: it is read from the terminal and reaches openssl through a pipe. errexit does not hold in
# a function called as "issue_set || ...", so each step states its status: 4 preparing the subshell, 1 the root's
# key, 2 the root, 3 the leaf, 5 reading the passphrase, 6 a passphrase too short, 7 two entries that differ,
# 8 writing or reading back the kept root, 9 opening the kept key, 10 a kept key that is not its root's, 11 copying
# the kept root.
issue_set() (
    set +x +a
    trap - DEBUG RETURN ERR
    ulimit -c 0 || exit 4
    unset -v ca_signing_key_pem passphrase confirmation || exit 4
    local +x ca_signing_key_pem passphrase confirmation || exit 4
    if [[ -n "${keep_root}" ]]; then
        printf 'atr-web-certificate.sh: a passphrase for the root key to keep (%s characters or more): ' \
            "${MIN_PASSPHRASE}" > /dev/tty || exit 5
        IFS= read -rs passphrase < /dev/tty || exit 5
        printf '\natr-web-certificate.sh: the same passphrase again: ' > /dev/tty || exit 5
        IFS= read -rs confirmation < /dev/tty || exit 5
        printf '\n' > /dev/tty || exit 5
        ((${#passphrase} >= MIN_PASSPHRASE)) || exit 6
        [[ "${confirmation}" == "${passphrase}" ]] || exit 7
    elif [[ -n "${root_key}" ]]; then
        printf 'atr-web-certificate.sh: the passphrase of %s: ' "${root_key}" > /dev/tty || exit 5
        IFS= read -rs passphrase < /dev/tty || exit 5
        printf '\n' > /dev/tty || exit 5
    fi
    if [[ -n "${root_key}" ]]; then
        ca_signing_key_pem="$(openssl pkey -in "${root_key}" -passin fd:3 3< <(printf '%s\n' "${passphrase}") \
            2>> "${issue_log}")" || exit 9
        local signing_public
        signing_public="$(openssl pkey -in <(printf '%s\n' "${ca_signing_key_pem}") -pubout 2> /dev/null)"
        [[ -n "${signing_public}" && "${signing_public}" == "$(public_key_of_cert "${kept_root_cert}")" ]] || exit 10
        cp -- "${kept_root_cert}" "$(staged_path -ca.pem)" 2>> "${issue_log}" || exit 11
    else
        ca_signing_key_pem="$(openssl genpkey "${key_options_list[@]}" 2>> "${issue_log}")" || exit 1
        openssl req -new -x509 -key <(printf '%s\n' "${ca_signing_key_pem}") "${digest[@]}" \
            -config <(printf '%s\n' '[req]' 'distinguished_name = dn' 'x509_extensions = root' 'prompt = no' '[dn]' \
                '[root]' 'basicConstraints = critical,CA:TRUE,pathlen:0' 'keyUsage = critical,keyCertSign' \
                'subjectKeyIdentifier = hash' "nameConstraints = critical,${permitted}") \
            -subj "/O=${org}/OU=${unit}/CN=${root_cn}" -set_serial "$(random_certificate_serial)" \
            -not_before "${not_before}" -not_after "${root_not_after}" -out "$(staged_path -ca.pem)" \
            2>> "${issue_log}" || exit 2
    fi
    openssl req -new -key "$(staged_path .key)" -subj "/O=${org}/OU=${unit}/CN=${leaf_cn}" \
        -config <(printf '%s\n' '[req]' 'distinguished_name = dn' 'prompt = no' '[dn]') 2>> "${issue_log}" \
        | openssl x509 -req -in /dev/stdin -CA "$(staged_path -ca.pem)" -CAkey <(printf '%s\n' "${ca_signing_key_pem}") \
            "${digest[@]}" -set_serial "$(random_certificate_serial)" -not_before "${not_before}" -not_after "${not_after}" \
            -extfile <(printf '%s\n' "subjectAltName = ${alt_names}" 'basicConstraints = critical,CA:FALSE' \
                'keyUsage = critical,digitalSignature' 'extendedKeyUsage = serverAuth' \
                'subjectKeyIdentifier = hash' 'authorityKeyIdentifier = keyid') \
            -out "$(staged_path .cert)" 2>> "${issue_log}" || exit 3
    if [[ -n "${keep_root}" ]]; then
        # The key goes into a file mktemp creates 0600 from its first moment, which a default ACL on the directory does
        # not widen, and is renamed to its name without replacing a file there; the root is created with set -C.
        # A failure, or a signal while they are written, removes what this subshell created and never a file that was
        # there; stage_set refused names that exist. A file system with modes of its own keeps them, which
        # report_kept_root says.
        local -a created=()
        local key_temp kept_public root_public
        trap 'rm -f -- "${created[@]}"; exit 130' INT TERM HUP
        key_temp="$(mktemp "${keep_root%/}/.atr-web-eye-root.XXXXXX")" || exit 8
        created=("${key_temp}")
        if ! openssl pkcs8 -topk8 -in <(printf '%s\n' "${ca_signing_key_pem}") -v2 aes-256-cbc -v2prf hmacWithSHA256 \
            -iter "${KEPT_KEY_ITERATIONS}" -passout fd:3 3< <(printf '%s\n' "${passphrase}") \
            > "${key_temp}" 2>> "${issue_log}" \
            || ! mv -n -T -- "${key_temp}" "${kept_key}" 2>> "${issue_log}" || [[ -e "${key_temp}" ]]; then
            rm -f -- "${created[@]}"
            exit 8
        fi
        created=("${kept_key}")
        set -C
        if ! { : > "${kept_cert}" && created+=("${kept_cert}") && { chmod 0644 -- "${kept_cert}" 2> /dev/null || :; } \
            && cat -- "$(staged_path -ca.pem)" >> "${kept_cert}"; }; then
            rm -f -- "${created[@]}"
            exit 8
        fi
        kept_public="$(openssl pkey -in "${kept_key}" -passin fd:3 -pubout 3< <(printf '%s\n' "${passphrase}") 2> /dev/null)"
        root_public="$(public_key_of_cert "$(staged_path -ca.pem)")"
        if [[ -z "${kept_public}" || "${kept_public}" != "${root_public}" ]]; then
            rm -f -- "${created[@]}"
            exit 8
        fi
        trap - INT TERM HUP
    fi
)

# stage_set: the staged phase. Writes the set into ws-certs.new, the .cert last, checks it as a whole, and only then
# names the phase.
stage_set() {
    local -a key_options_list digest=()
    mapfile -t key_options_list < <(key_options "${algorithm}")
    [[ "${algorithm}" != ecdsa-p384 ]] || digest=(-sha384)
    local seconds stamp
    while :; do
        seconds="$(date -u +%s)"
        stamp="$(date -u -d "@${seconds}" +%Y%m%dT%H%M%SZ)"
        # A kept root keeps its name, so only a new root waits for a time no other root carries.
        if [[ -n "${root_key}" ]] || ! root_stamp_taken "${stamp}"; then
            break
        fi
        sleep 1
    done
    local not_before not_after root_not_after root_end leaf_end=$((seconds + LIFETIME_DAYS * 86400))
    not_before="$(date -u -d "@${seconds}" +%Y%m%d%H%M%SZ)"
    if [[ -n "${root_key}" ]]; then
        # A leaf under a kept root ends with the root at the latest: no client verifies it after the root's end.
        root_end="$(date_of "${kept_root_cert}" enddate)" || die "${kept_root_cert} cannot be read"
        ((leaf_end <= root_end)) || leaf_end="${root_end}"
    fi
    not_after="$(date -u -d "@${leaf_end}" +%Y%m%d%H%M%SZ)"
    root_not_after="${not_after}"
    if [[ -n "${keep_root}" ]]; then
        root_not_after="$(date -u -d "@$((seconds + ${root_days:-${KEPT_ROOT_DAYS}} * 86400))" +%Y%m%d%H%M%SZ)"
        kept_key="${keep_root%/}/atr-web-eye-root_${node}_${stamp}.key" kept_cert="${keep_root%/}/atr-web-eye-root_${node}_${stamp}.pem"
        [[ ! -e "${kept_key}" && ! -e "${kept_cert}" ]] \
            || die "${kept_key} or ${kept_cert} exists, and a kept root is never replaced; nothing was changed"
    fi
    local root_cn="${org} ${unit} (${node})${ROOT_CN_TEXT}${stamp}" leaf_cn="${hosts[0]}"
    ((${#leaf_cn} <= 64)) || leaf_cn="${node}"
    local name permitted="" alt_names=""
    for name in "${hosts[@]}"; do
        permitted+="${permitted:+,}permitted;DNS:${name}"
        alt_names+="${alt_names:+,}DNS:${name}"
    done
    for name in "${ips[@]}"; do
        if [[ "${name}" == *:* ]]; then
            permitted+=",permitted;IP:${name}/ffff:ffff:ffff:ffff:ffff:ffff:ffff:ffff"
        else
            permitted+=",permitted;IP:${name}/255.255.255.255"
        fi
        alt_names+=",IP:${name}"
    done
    if [[ -n "${keep_root}" && ${#ips[@]} -eq 0 ]]; then
        # A kind of name that no constraint mentions is not restricted (RFC 5280, 4.2.1.10): a kept root without an
        # address excludes every address, so its key cannot sign a leaf for one.
        permitted+=",excluded;IP:0.0.0.0/0.0.0.0,excluded;IP:::/::"
    fi

    issue_log="$(mktemp)"
    make_private_dir "${STAGING_DIR}"
    discard_on_failure="${STAGING_DIR}"
    openssl genpkey "${key_options_list[@]}" -out "$(staged_path .key)" 2>> "${issue_log}" \
        || die "openssl could not draw the leaf's key: $(tail -n 2 -- "${issue_log}" | tr '\n' ' ')"
    set_mode 0600 "$(staged_path .key)"
    stop_after staging
    local status=0 failed
    issue_set || status=$?
    if ((status != 0)); then
        case "${status}" in
            4) failed="the subshell that signs could not be prepared" ;;
            1) failed="openssl could not draw the root's key" ;;
            2) failed="openssl could not issue the root" ;;
            5) failed="the passphrase could not be read from the terminal" ;;
            6) failed="the passphrase has fewer than ${MIN_PASSPHRASE} characters" ;;
            7) failed="the two entries of the passphrase differ" ;;
            8) failed="the kept root could not be written into ${keep_root} and read back" ;;
            9) failed="openssl could not open ${root_key} with that passphrase" ;;
            10) failed="${root_key} is not the key of ${kept_root_cert}" ;;
            11) failed="${kept_root_cert} could not be copied into ${STAGING_DIR}" ;;
            130) failed="the run was interrupted while it wrote the kept root, whose files it removed" ;;
            *) failed="openssl could not issue the leaf" ;;
        esac
        die "${failed}; ${STAGING_DIR} is removed and nothing else was changed:
  $(tail -n 2 -- "${issue_log}" | tr '\n' ' ')"
    fi
    # The kept root's files are this run's from here on: a failure before the set is staged removes them.
    if [[ -n "${keep_root}" ]]; then
        discard_kept=("${kept_key}" "${kept_cert}")
    fi
    set_mode 0644 "$(staged_path -ca.pem)"
    set_mode 0644 "$(staged_path .cert)"

    verify_generated_set_integrity "$(staged_path .cert)" "$(staged_path .key)" "$(staged_path -ca.pem)" \
        || die "the generated set does not check out; ${STAGING_DIR} is removed and nothing else was changed"
    [[ "$(stat -c '%a' -- "$(staged_path .key)" "$(staged_path .cert)" "$(staged_path -ca.pem)" | tr '\n' ' ')" == "600 644 644 " ]] \
        || die "the generated set did not take its modes; nothing was changed"
    local got_hosts got_ips asked_ips=""
    if ((${#ips[@]} > 0)); then
        asked_ips="$(printf '%s\n' "${ips[@]}")"
    fi
    if ! got_hosts="$(read_subject_alt_names "$(staged_path .cert)" DNS)" \
        || ! got_ips="$(read_subject_alt_names "$(staged_path .cert)" IP)" \
        || [[ "${got_hosts}" != "$(printf '%s\n' "${hosts[@]}")" || "${got_ips}" != "${asked_ips}" ]]; then
        die "the generated leaf holds other names than the ones asked for; nothing was changed"
    fi
    printf 'generate\n' > "${ORIGIN_FILE}"
    write_phase "${STAGING_DIR}" staged
    # A staged set is finished or undone by the next run, and a kept root goes with it, so its files stay.
    discard_on_failure="" discard_kept=()
    stop_after staged
}

# root_export_filename <root>: the name a managing machine keeps a root under, and a kept root's files carry.
root_export_filename() {
    read_root_parts "$1" || return 1
    printf 'atr-web-eye-root_%s_%s.pem\n' "${root_node}" "${root_stamp}"
}

# previous_usable [time]: the previous generated set checks out and is valid at the time, now by default, so restore
# can return to it.
previous_usable() {
    validate_activation_candidate "${1:-$(now)}" "$(previous_path .cert)" "$(previous_path .key)" "$(previous_path -ca.pem)"
}

# report_set: the generated set in place, the set restore would return to, and the trust it asks of clients.
report_set() {
    local cert ca
    cert="$(live_generated_path .cert)" ca="$(live_generated_path -ca.pem)"
    if ! eligible "${cert}" || ! eligible "${ca}"; then
        printf '  no generated set is in %s\n' "${CERT_DIR}"
        return 0
    fi
    printf '  names       %s\n' "$(openssl x509 -in "${cert}" -noout -ext subjectAltName | tail -n +2 | sed 's/^ *//')"
    printf '  algorithm   %s\n' "$(describe_algorithm "$(algorithm_of "${cert}" || printf 'another algorithm')")"
    printf '  expires     %s\n' "$(utc "$(date_of "${cert}" enddate)")"
    printf '  root        %s\n' "$(shown_name "${ca}" subject)"
    printf '  root SHA-256  %s\n' "$(fingerprint "${ca}")"
    printf '  leaf SHA-256  %s\n' "$(fingerprint "${cert}")"
    if previous_usable; then
        printf 'restore returns to the previous set, whose leaf has the SHA-256 %s.\n' "$(fingerprint "$(previous_path .cert)")"
    else
        printf 'There is no previous set that restore could return to.\n'
    fi
    if select_pair && [[ "${selected_base}" != "${GENERATED_BASE}" ]]; then
        printf '%s sorts after %s and is the pair the service presents: the generated set is not in use, and\n' \
            "${PREFIX}${selected_base}.cert" "${PREFIX}${GENERATED_BASE}.cert"
        printf 'no client needs its root.\n'
    else
        printf 'Clients trust %s, after comparing its SHA-256 fingerprint with the one above;\n' "${ca}"
        printf 'a managing machine keeps it as %s.\n' "$(root_export_filename "${ca}" || printf 'the root of this node')"
    fi
    report_trust
    if [[ -z "${credentials}" ]]; then
        printf 'atr-web-eye.service reads the directory when it starts: systemctl restart atr-web-eye.service serves it.\n'
    else
        printf 'The backend reads the directory when it starts: restart dotnet run to serve it.\n'
    fi
}

# report_trust: whether this computer trusts the root of the generated set, where that is the pair in use.
report_trust() {
    [[ -z "${credentials}" && -d "${TRUST_DIR}" ]] || return 0
    select_pair && [[ "${selected_base}" == "${GENERATED_BASE}" ]] || return 0
    local ca
    ca="$(live_generated_path -ca.pem)"
    if ! eligible "${TRUST_FILE}"; then
        printf 'Browsers on this computer show a warning. To trust the certificate, run: atr-web-certificate.sh trust\n'
    elif [[ "$(fingerprint "${TRUST_FILE}" 2> /dev/null)" == "$(fingerprint "${ca}")" ]]; then
        printf 'This computer trusts the root, for websites only.\n'
    else
        printf 'This computer trusts an earlier root: run atr-web-certificate.sh trust again, then restart the service.\n'
    fi
}

# is_kept_root <leaf> <root>: the two do not share their dates, as a root drawn for one leaf does. A root kept for
# exactly a leaf's lifetime looks like such a root.
is_kept_root() {
    [[ "$(date_of "$1" startdate) $(date_of "$1" enddate)" != "$(date_of "$2" startdate) $(date_of "$2" enddate)" ]]
}

# update_trust_store: the programs' copies of the store, built again. A scratch tree has none.
update_trust_store() {
    [[ -z "${root}" ]] || return 0
    update-ca-trust || die "update-ca-trust failed. Run it again: until it succeeds, programs may use the earlier list"
}

cmd_trust() {
    take_lock
    recover
    [[ -d "${TRUST_DIR}" ]] || die "${TRUST_DIR} does not exist: this system keeps its trust store elsewhere; nothing was changed"
    select_pair || die "${CERT_DIR} holds no certificate; generate writes one"
    [[ "${selected_base}" == "${GENERATED_BASE}" ]] || die "the service uses your own certificate, ${selected_base}.cert. This command only trusts
  a root that this script made; nothing was changed"
    local cert ca new
    cert="$(live_generated_path .cert)" ca="$(live_generated_path -ca.pem)"
    verify_generated_set_integrity "${cert}" "$(live_generated_path .key)" "${ca}" \
        || die "the generated set does not check out; nothing was changed"
    if is_kept_root "${cert}" "${ca}"; then
        say "this root's key is kept. Anyone who gets the key can sign certificates this computer accepts for the
  root's names. Java programs would accept them for any name"
    fi
    # Every account reads the store's source, the browsers' among them, so the mode does not follow the umask.
    new="$(mktemp "${TRUST_DIR}/.atr-web-eye-ca.XXXXXX")"
    discard_on_failure="${new}"
    openssl x509 -in "${ca}" -addtrust serverAuth -out "${new}" || die "openssl could not write the root; nothing was changed"
    set_mode 0644 "${new}"
    move "${new}" "${TRUST_FILE}"
    discard_on_failure=""
    if [[ -z "${root}" ]] && command -v restorecon > /dev/null; then
        restorecon -F -- "${TRUST_FILE}"
    fi
    update_trust_store
    if [[ -z "${root}" ]]; then
        openssl verify -purpose sslserver -CAfile "${TRUST_BUNDLE}" "${cert}" > /dev/null 2>&1 \
            || die "wrote ${TRUST_FILE}, but the system still does not accept the certificate"
        ! command -v runuser > /dev/null || runuser -u nobody -- test -r "${TRUST_FILE}" \
            || die "wrote ${TRUST_FILE}, but ordinary accounts cannot read it, so browsers do not see it"
    fi
    say "this computer trusts this root, for websites only:"
    printf '  root        %s\n' "$(shown_name "${ca}" subject)"
    printf '  root SHA-256  %s\n' "$(fingerprint "${ca}")"
    printf '  file        %s\n' "${TRUST_FILE}"
    printf 'Quit your browser completely, then open it again. To undo this, run: atr-web-certificate.sh untrust\n'
}

cmd_untrust() {
    take_lock
    if [[ ! -e "${TRUST_FILE}" && ! -L "${TRUST_FILE}" ]]; then
        say "there is no ${TRUST_FILE}, so there is nothing to remove"
        return 0
    fi
    rm -f -- "${TRUST_FILE}"
    update_trust_store
    say "removed ${TRUST_FILE}. Quit your browser completely, then open it again"
}

# refuse_while_lower_pair <command>: a publication takes the generated .cert out of the directory before it puts the
# new one in, and a start in between selects whatever .cert is then last. Where the generated pair is the selected
# one, that is no pair at all, and the start stops, unless a .cert sorts before the generated one: that pair would be
# presented instead, to clients that trust the generated root alone. So the command is refused while one does, before
# anything changes. A pair that sorts after the generated one stays selected throughout, and is no reason to refuse.
refuse_while_lower_pair() {
    select_pair && [[ "${selected_base}" == "${GENERATED_BASE}" ]] || return 0
    local path name
    local -a lower=()
    for path in "${CERT_DIR}/${PREFIX}"*.cert; do
        name="${path##*/}"
        name="${name#"${PREFIX}"}"
        if eligible "${path}" && is_certificate_filename "${name}" && [[ "${name}" < "${GENERATED_BASE}.cert" ]]; then
            lower+=("${PREFIX}${name}")
        fi
    done
    ((${#lower[@]} == 0)) || die "${lower[*]} sorts before ${PREFIX}${GENERATED_BASE}.cert, so a start while $1 replaces
  the generated pair would present that pair instead. Rename it to sort after ${PREFIX}${GENERATED_BASE}.cert, which
  makes it the selected pair, or move it out of ${CERT_DIR}; then run $1 again. Nothing was changed"
}

# refuse_unless_replaceable: generate does not draw over a set without --replace, nor over generated files it did
# not leave complete.
refuse_unless_replaceable() {
    if [[ -e "$(live_generated_path .cert)" && "${replace}" == no ]]; then
        die "$(live_generated_path .cert) exists; generate --replace draws a new set in its place, and restore returns to the one it replaces"
    fi
    refuse_while_lower_pair "generate --replace"
    if [[ ! -e "$(live_generated_path .cert)" ]] && [[ -e "$(live_generated_path .key)" || -e "$(live_generated_path -ca.pem)" ]]; then
        die "${CERT_DIR} holds $(live_generated_path .key) or $(live_generated_path -ca.pem) without $(live_generated_path .cert);
  they are not a set this script left complete, so it does not replace them: move them out of the directory, then
  run generate again"
    fi
}

# dry_run_generate: the inputs and tools, checked against the directory as the next run will find it. No lock is
# taken and nothing is written, so it runs before install.sh's first change, /etc/atr-web/eye absent included.
dry_run_generate() {
    classify_publication
    case "${PUBLICATION}" in
        complete | commit)
            say "a stopped publication of a set that checks out is pending: the next run finishes it and generates no other set"
            if [[ "${COMMIT_USABLE}" == no ]]; then
                say "the set it published is not valid at $(utc "${PUBLICATION_TIME}"), and that run fails"
            fi
            return 0
            ;;
        undo | withdraw)
            say "a stopped publication of a set that is not intact or not valid now is pending: the next run withdraws it, keeps the set in use, and generates no other set"
            return 0
            ;;
        ambiguous) die "${PUBLICATION_REASON}: the next run changes nothing until it is resolved" ;;
    esac
    refuse_unless_replaceable
    check_kept_root_options
    resolve_inputs
    [[ -z "${root_key}" ]] || names_within_kept_root
    check_tools "${algorithm}"
    local names
    names="$(printf 'DNS:%s ' "${hosts[@]}")"
    if ((${#ips[@]} > 0)); then
        names+="$(printf 'IP:%s ' "${ips[@]}")"
    fi
    say "would generate ${GENERATED_BASE} in ${CERT_DIR}:"
    printf '  names       %s\n' "${names}"
    printf '  algorithm   %s\n' "$(describe_algorithm "${algorithm}")"
    if [[ -n "${root_key}" ]]; then
        printf '  root        the kept root %s, until %s\n' "$(shown_name "${kept_root_cert}" subject)" \
            "$(utc "$(date_of "${kept_root_cert}" enddate)")"
    else
        printf '  root        O=%s, OU=%s, CN=%s %s (%s)%s<time>\n' "${org}" "${unit}" "${org}" "${unit}" "${node}" "${ROOT_CN_TEXT}"
    fi
    if [[ -n "${keep_root}" ]]; then
        printf '  kept in     %s, as atr-web-eye-root_%s_<time>.key and .pem, for %s days\n' "${keep_root}" "${node}" \
            "${root_days:-${KEPT_ROOT_DAYS}}"
    fi
    if [[ -n "${keep_root}${root_key}" ]] && ! has_terminal; then
        say "the run itself reads the passphrase from a terminal, which this one does not have"
    fi
}

cmd_generate() {
    if [[ "${dry_run}" == yes ]]; then
        dry_run_generate
        return 0
    fi
    [[ -d "${PARENT}" ]] || die "${PARENT} does not exist; install.sh creates it"
    check_kept_root_options
    if [[ -n "${keep_root}${root_key}" ]] && ! has_terminal; then
        die "--tls-keep-root and --tls-root-key read the root key's passphrase from the terminal, and this run has none;
  nothing was changed"
    fi
    take_lock
    recover
    stop_after_recovery generate
    refuse_unless_replaceable
    resolve_inputs
    [[ -z "${root_key}" ]] || names_within_kept_root
    check_tools "${algorithm}"
    stage_set
    publish_pending_set
    say "generated ${GENERATED_BASE} in ${CERT_DIR}:"
    report_set
    report_kept_root
}

# report_kept_root: where the root a generation kept is, or which kept root it signed under.
report_kept_root() {
    if [[ -n "${keep_root}" ]]; then
        printf 'The root key is kept in %s, encrypted under the passphrase, beside the root %s.\n' "${kept_key}" \
            "${kept_cert##*/}"
        printf 'generate --replace --tls-root-key %s signs the next leaf under this root, which lasts until %s.\n' \
            "${kept_key}" "$(utc "$(date_of "${kept_cert}" enddate)")"
        if [[ "$(stat -c '%a' -- "${kept_key}")" != 600 ]]; then
            printf 'The file system of %s keeps modes of its own: the key file is %s, and the passphrase protects it.\n' \
                "${keep_root}" "$(stat -c '%a' -- "${kept_key}")"
        fi
        printf 'Keep the passphrase apart from that directory, and unmount the drive that holds it.\n'
    elif [[ -n "${root_key}" ]]; then
        printf 'The leaf is signed under the kept root %s, which clients that trust it keep; the root lasts until %s.\n' \
            "${kept_root_cert##*/}" "$(utc "$(date_of "${kept_root_cert}" enddate)")"
    fi
}

cmd_restore() {
    take_lock
    recover
    stop_after_recovery restore
    if ! eligible "$(previous_path .cert)" || ! eligible "$(previous_path .key)" || ! eligible "$(previous_path -ca.pem)"; then
        die "there is no previous generated set in ${PREVIOUS_DIR}"
    fi
    verify_generated_set_integrity "$(previous_path .cert)" "$(previous_path .key)" "$(previous_path -ca.pem)" \
        || die "the previous set in ${PREVIOUS_DIR} does not check out; nothing was changed"
    refuse_while_lower_pair restore
    local t
    t="$(now)"
    if ! validate_activation_candidate "${t}" "$(previous_path .cert)" "$(previous_path .key)" "$(previous_path -ca.pem)"; then
        die "the previous set in ${PREVIOUS_DIR} is not valid at $(utc "${t}") (its leaf runs from
  $(utc "$(date_of "$(previous_path .cert)" startdate)") to $(utc "$(date_of "$(previous_path .cert)" enddate)")); clients
  would refuse it, so nothing was changed"
    fi
    # The previous set becomes the pending one, its origin and phase named before the rename.
    printf 'restore\n' > "${PREVIOUS_DIR}/origin"
    write_phase "${PREVIOUS_DIR}" staged
    move "${PREVIOUS_DIR}" "${STAGING_DIR}"
    stop_after restore-staged
    publish_pending_set
    say "restored the previous generated set in ${CERT_DIR}; the one it replaced is the previous one now:"
    report_set
}

failures=0
pass() { printf '  ok    %s\n' "$1"; }
warn() { printf '  warn  %s\n' "$1"; }
fail() {
    printf '  FAIL  %s\n' "$1"
    failures=$((failures + 1))
}

# check_inventory: every entry of the directory the service does not use, and the hygiene of every stored file: a
# key is 0600 and its writer's, one private key in PEM; a .cert and a -ca.pem hold certificates alone. An unsafe file
# of a pair that is not selected fails as well, since the directory is readable. On the installed tree, clients read
# the public files in place (the guide "HTTPS and certificates"), so a directory or a public file that others cannot
# read is a warning naming the mode to set: the service reads them either way, and the script does not change an
# operator's file. A development credentials directory stays private.
check_inventory() {
    local path name kind labels mode owner expected_owner key_rule
    if [[ "${owned_by_root}" == yes ]]; then
        expected_owner=0:0 key_rule="0600 and owned by root:root"
    else
        expected_owner="${EUID}" key_rule="0600 and owned by the account that runs the check"
    fi
    if [[ -z "${credentials}" ]] && (((8#$(stat -c '%a' -- "${CERT_DIR}") & 8#005) != 8#005)); then
        warn "${CERT_DIR} is $(stat -c '%a' -- "${CERT_DIR}"), so other accounts cannot read the root in place; chmod 0755 ${CERT_DIR}"
    fi
    for path in "${CERT_DIR}"/* "${CERT_DIR}"/.[!.]* "${CERT_DIR}"/..?*; do
        [[ -e "${path}" || -L "${path}" ]] || continue
        name="${path##*/}"
        if [[ -n "${PREFIX}" ]]; then
            [[ "${name}" == "${PREFIX}"* ]] || continue
            name="${name#"${PREFIX}"}"
        fi
        kind=""
        if [[ -f "${path}" && ! -L "${path}" ]] && ! { is_certificate_filename "${name}" && [[ "${name}" == *.key ]]; } \
            && (("8#$(stat -c '%a' -- "${path}")" & 8#077)) && grep -q 'PRIVATE KEY' -- "${path}" 2> /dev/null; then
            fail "${PREFIX}${name} holds a private key that other accounts can read (mode $(stat -c '%a' -- "${path}")); move it
  out of the directory, or make it 0600"
        fi
        if [[ -L "${path}" ]]; then
            kind="a symbolic link, which systemd does not pass"
        elif [[ -d "${path}" ]]; then
            # systemd loads a credential directory recursively, so the files below it would reach the service beside
            # the selected pair, under names this check does not see.
            fail "${PREFIX}${name} is a directory: systemd passes the files under it to the service too; move it out"
            continue
        elif [[ ! -f "${path}" ]]; then
            kind="not a regular file"
        elif [[ "${name}" == .* ]]; then
            kind="a hidden file"
        elif ! is_certificate_filename "${name}"; then
            kind="a name outside <base>.cert, <base>.key and <base>-ca.pem"
        fi
        if [[ -n "${kind}" ]]; then
            printf '  note  %s is %s; the service does not use it\n' "${PREFIX}${name}" "${kind}"
            continue
        fi
        case "${name}" in
            *.key)
                mode="$(stat -c '%a' -- "${path}")"
                owner="$(stat -c '%u:%g' -- "${path}")"
                if [[ "${mode}" != 600 ]] || [[ "${owner}" != "${expected_owner}" && "${owner%%:*}" != "${expected_owner}" ]]; then
                    fail "${PREFIX}${name} is ${mode} and owned by ${owner}; a key is ${key_rule}"
                fi
                if ! labels="$(pem_labels "${path}" 2> /dev/null)" \
                    || [[ "${labels}" != "PRIVATE KEY" && "${labels}" != "EC PRIVATE KEY" && "${labels}" != "RSA PRIVATE KEY" ]]; then
                    fail "${PREFIX}${name} is not one private key in PEM without encryption"
                fi
                ;;
            *)
                if ! labels="$(pem_labels "${path}" 2> /dev/null)"; then
                    fail "${PREFIX}${name} is not PEM: it holds text outside a block, or a block that does not close"
                elif [[ -z "${labels}" ]] || grep -qvx CERTIFICATE <<< "${labels}"; then
                    fail "${PREFIX}${name} holds $(tr '\n' ',' <<< "${labels}" | sed 's/,$//; s/,/, /g'); it holds certificates alone"
                elif [[ -z "${credentials}" ]] && (((8#$(stat -c '%a' -- "${path}") & 8#004) == 0)); then
                    warn "${name} is $(stat -c '%a' -- "${path}"), so other accounts cannot read it in place; chmod 0644 ${path}"
                fi
                if [[ "${name}" == *.cert && "${name%.cert}" != "${selected_base}" ]]; then
                    printf '  note  %s is not selected: %s.cert sorts after it\n' "${PREFIX}${name}" "${PREFIX}${selected_base}"
                fi
                ;;
        esac
        if [[ "${name}" == "${GENERATED_BASE}.key" || "${name}" == "${GENERATED_BASE}-ca.pem" ]] \
            && [[ ! -e "$(live_generated_path .cert)" ]]; then
            printf '  note  %s is a file of the generated set without its certificate\n' "${PREFIX}${name}"
        fi
    done
}

# cmd_check: the file checks. Each finding is a line: ok, warn, FAIL, or note for an entry the service does not use.
# Exits 1 when a check fails.
cmd_check() {
    take_lock
    recover
    [[ -d "${CERT_DIR}" ]] || die "${CERT_DIR} does not exist: generate creates it, or the operator's pair goes there"
    select_pair || die "${CERT_DIR} holds no certificate: atr-web-certificate.sh generate writes one, or the
  operator copies a pair there (the guide \"HTTPS and certificates\", An operator's pair)"
    local cert key ca
    cert="${CERT_DIR}/${PREFIX}${selected_base}.cert" key="${CERT_DIR}/${PREFIX}${selected_base}.key"
    ca="${CERT_DIR}/${PREFIX}${selected_base}-ca.pem"
    say "checking ${cert}"
    check_inventory
    # The service reads the selected files alone, each up to MAX_FILE_BYTES, and stops at a larger one.
    local file size
    for file in "${cert}" "${key}" "${ca}"; do
        if eligible "${file}" && size="$(stat -c '%s' -- "${file}")" && ((size > MAX_FILE_BYTES)); then
            fail "${file##*/} is ${size} bytes; the service reads a TLS file of ${MAX_FILE_BYTES} bytes at most"
        fi
    done
    local has_key=no has_root=no
    if eligible "${key}"; then
        has_key=yes
    else
        fail "${PREFIX}${selected_base}.key is missing or not a regular file: the service does not start with a certificate whose key it does not have"
    fi
    if eligible "${ca}"; then
        if labels_are "${ca}" CERTIFICATE && openssl x509 -in "${ca}" -noout 2> /dev/null; then
            has_root=yes
        elif labels_are "${ca}" CERTIFICATE; then
            fail "${PREFIX}${selected_base}-ca.pem holds a CERTIFICATE block that does not decode as a certificate"
            has_root=broken
        else
            fail "${PREFIX}${selected_base}-ca.pem is not one certificate in PEM"
            has_root=broken
        fi
    elif [[ -e "${ca}" || -L "${ca}" ]]; then
        fail "${PREFIX}${selected_base}-ca.pem is not a regular file"
        has_root=broken
    elif [[ "${selected_base}" == "${GENERATED_BASE}" ]]; then
        fail "${PREFIX}${GENERATED_BASE}-ca.pem is missing: the generated pair is checked under its root"
    fi
    work_dir="$(mktemp -d)"
    local count=0 labels
    if labels="$(pem_labels "${cert}" 2> /dev/null)" && [[ -n "${labels}" ]] && ! grep -qvx CERTIFICATE <<< "${labels}"; then
        count="$(split_certs "${cert}" "${work_dir}")"
        pass "${PREFIX}${selected_base}.cert holds ${count} certificate(s) in PEM"
    fi
    # Every block decodes before a check reads one: a block that does not would stop a later read with no FAIL line.
    local decoded=yes i
    for ((i = 0; i < count; i++)); do
        if ! openssl x509 -in "${work_dir}/${i}.pem" -noout 2> /dev/null; then
            fail "certificate ${i} of ${PREFIX}${selected_base}.cert is a CERTIFICATE block that does not decode as a certificate"
            decoded=no
        fi
    done
    if ((count == 0)) || [[ "${has_root}" == broken || "${decoded}" == no ]]; then
        ((failures > 0)) || fail "${PREFIX}${selected_base}.cert holds no certificate"
        printf '%d check(s) failed\n' "${failures}" >&2
        exit 1
    fi
    # A certificate the .cert holds twice: each one passes as its own issuer below, and the service, which checks
    # every position of the chain it sends, stops at the repeat. Compared as DER, so the PEM's wrapping does not count.
    local -a digests=()
    local j
    for ((i = 0; i < count; i++)); do
        digests[i]="$(openssl x509 -in "${work_dir}/${i}.pem" -outform DER | sha256sum)"
        for ((j = 0; j < i; j++)); do
            if [[ "${digests[i]}" == "${digests[j]}" ]]; then
                fail "certificate ${i} of ${PREFIX}${selected_base}.cert repeats certificate ${j}; a .cert holds each certificate once"
                break
            fi
        done
    done

    local leaf="${work_dir}/0.pem" i text
    if [[ "${has_key}" == yes ]] && [[ "$(public_key_of_key "${key}")" == "$(public_key_of_cert "${leaf}")" ]]; then
        pass "the key is the leaf's"
    else
        fail "the key does not belong to the leaf"
    fi

    # Dates of the leaf, of every intermediate, and of the root.
    local t start end earliest="" dated=yes what
    t="$(now)"
    local -a dated_files=()
    for ((i = 0; i < count; i++)); do dated_files+=("${work_dir}/${i}.pem"); done
    if [[ "${has_root}" == yes ]]; then dated_files+=("${ca}"); fi
    for i in "${!dated_files[@]}"; do
        start="$(date_of "${dated_files[i]}" startdate)"
        end="$(date_of "${dated_files[i]}" enddate)"
        what="certificate ${i} of ${PREFIX}${selected_base}.cert"
        if ((i == count)); then what="the root ${PREFIX}${selected_base}-ca.pem"; fi
        if ((t < start)); then
            fail "${what} is valid from $(utc "${start}") only"
            dated=no
        elif ((t >= end)); then
            fail "${what} expired at $(utc "${end}")"
            dated=no
        fi
        if [[ -z "${earliest}" ]] || ((end < earliest)); then earliest="${end}"; fi
    done
    if [[ "${dated}" == yes ]]; then
        what="the leaf"
        if ((count > 1)); then what+=", its $((count - 1)) intermediate(s)"; fi
        if [[ "${has_root}" == yes ]]; then what+=" and its root"; fi
        if [[ "${what}" == "the leaf" ]]; then pass "the leaf is valid now"; else pass "${what} are valid now"; fi
    fi
    end="$(date_of "${leaf}" enddate)"
    local days=$(((end - t) / 86400)) chain_days=$(((earliest - t) / 86400))
    if ((earliest > t && chain_days < WARN_DAYS)); then
        warn "the chain expires in ${chain_days} day(s), at $(utc "${earliest}")"
    fi

    # The leaf's key, its signature, and its usages.
    text="$(openssl x509 -in "${leaf}" -noout -text)"
    local key_kind="" bits key_name
    if grep -q 'Public Key Algorithm: id-ecPublicKey' <<< "${text}"; then
        key_kind="$(grep -m1 -o 'NIST CURVE: P-[0-9]*' <<< "${text}" | sed 's/NIST CURVE: /ECDSA /')" || key_kind=""
        [[ "${key_kind}" =~ ^ECDSA\ P-(256|384|521)$ ]] || key_kind=""
    elif grep -q 'Public Key Algorithm: rsaEncryption' <<< "${text}"; then
        bits="$(grep -m1 -o 'Public-Key: ([0-9]* bit)' <<< "${text}" | tr -dc '0-9')"
        if ((bits >= 3072)); then
            key_kind="RSA ${bits}"
        fi
    elif grep -q -E 'Public Key Algorithm: ML-DSA-(65|87)$' <<< "${text}"; then
        key_kind="$(grep -m1 -o -E 'ML-DSA-(65|87)' <<< "${text}")"
    fi
    key_name="$(grep -m1 'Public Key Algorithm:' <<< "${text}" | sed 's/.*Public Key Algorithm: //')"
    if [[ -n "${key_kind}" ]]; then
        pass "the leaf's key is ${key_kind}"
    else
        fail "the leaf's key is ${key_name}$(grep -m1 -o 'Public-Key: ([0-9]* bit)' <<< "${text}" | sed 's/Public-Key: / /'); the service takes ECDSA P-256, P-384 or P-521, RSA of 3072 bits or more, ML-DSA-65 or ML-DSA-87"
    fi
    local signature hash
    signature="$(awk '/Signature Algorithm:/ { print $3; exit }' <<< "${text}")"
    case "${signature}" in
        ecdsa-with-SHA256 | ecdsa-with-SHA384 | ecdsa-with-SHA512 | sha256WithRSAEncryption | sha384WithRSAEncryption \
            | sha512WithRSAEncryption | ML-DSA-44 | ML-DSA-65 | ML-DSA-87)
            pass "the leaf is signed with ${signature}"
            ;;
        rsassaPss)
            hash="$(awk '/Hash Algorithm:/ { print $3; exit }' <<< "${text}")"
            if [[ "${hash}" =~ ^sha(256|384|512)$ ]]; then
                pass "the leaf is signed with RSASSA-PSS and ${hash}"
            else
                fail "the leaf is signed with RSASSA-PSS and ${hash:-SHA-1}; the service takes SHA-256 or stronger"
            fi
            ;;
        *) fail "the leaf is signed with ${signature}; the service takes ECDSA or RSA with SHA-256 or stronger, or ML-DSA" ;;
    esac
    local extensions usable=yes
    extensions="$(openssl x509 -in "${leaf}" -noout -ext basicConstraints,keyUsage,extendedKeyUsage 2> /dev/null)"
    if grep -q 'CA:TRUE' <<< "${extensions}"; then
        fail "the leaf is a CA certificate (CA:TRUE); a server presents a certificate that is not a CA"
        usable=no
    fi
    if grep -q 'X509v3 Key Usage' <<< "${extensions}" \
        && ! grep -A1 'X509v3 Key Usage' <<< "${extensions}" | grep -q 'Digital Signature'; then
        fail "the leaf's key usage lacks digitalSignature"
        usable=no
    fi
    if grep -q 'X509v3 Extended Key Usage' <<< "${extensions}" \
        && ! grep -A1 'X509v3 Extended Key Usage' <<< "${extensions}" | grep -q 'TLS Web Server Authentication'; then
        fail "the leaf's extended key usage lacks serverAuth"
        usable=no
    fi
    if [[ "${usable}" == yes ]]; then
        pass "the leaf is not a CA, and its usages allow a TLS server"
    fi

    # A .cert holds the leaf and its intermediates; the root goes in the -ca.pem. A certificate after the leaf is
    # a root when it is the -ca.pem itself, or when its own key signed it. Matching names alone do not make one:
    # a CA that rolls its key over issues its new key a certificate under its old one, with the same name.
    for ((i = 1; i < count; i++)); do
        if [[ "${has_root}" == yes ]] && same_certificate "${work_dir}/${i}.pem" "${ca}"; then
            fail "certificate ${i} of ${PREFIX}${selected_base}.cert is ${PREFIX}${selected_base}-ca.pem; a .cert holds the leaf and its intermediates, and the root goes in the -ca.pem alone"
        elif self_signed "${work_dir}/${i}.pem"; then
            fail "certificate ${i} of ${PREFIX}${selected_base}.cert is a root, signed by its own key; a .cert holds the leaf and its intermediates, and the root goes in ${PREFIX}${selected_base}-ca.pem"
        fi
    done
    # Each certificate of the file is issued by the next, read as its own trust anchor; the last one by the root,
    # which is then the one trust anchor: -trusted leaves out the default CA file, directory and store, and -attime
    # holds the root to the time the dates above were read at.
    local output
    for ((i = 0; i + 1 < count; i++)); do
        if ! output="$(openssl verify -no_check_time -partial_chain -trusted "${work_dir}/$((i + 1)).pem" "${work_dir}/${i}.pem" 2>&1)"; then
            fail "certificate $((i + 1)) of ${PREFIX}${selected_base}.cert is not the issuer of certificate ${i}: $(grep -m1 '^error' <<< "${output}" || true)"
        fi
    done
    if ! output="$(openssl verify -no_check_time -partial_chain -trusted "${work_dir}/$((count - 1)).pem" "${work_dir}/$((count - 1)).pem" 2>&1)"; then
        fail "certificate $((count - 1)) of ${PREFIX}${selected_base}.cert: $(grep -m1 '^error' <<< "${output}" || true)"
    fi
    if [[ "${has_root}" == yes ]]; then
        local -a untrusted=()
        if ((count > 1)); then
            cat "${work_dir}"/[1-9]*.pem > "${work_dir}/intermediates"
            untrusted=(-untrusted "${work_dir}/intermediates")
        fi
        if output="$(openssl verify -attime "${t}" -purpose sslserver -trusted "${ca}" "${untrusted[@]}" "${leaf}" 2>&1)"; then
            pass "the chain verifies under ${PREFIX}${selected_base}-ca.pem alone"
        else
            fail "the chain does not verify under ${PREFIX}${selected_base}-ca.pem: $(grep -m1 '^error' <<< "${output}" || true)"
        fi
    elif [[ "${selected_base}" != "${GENERATED_BASE}" ]]; then
        warn "no ${PREFIX}${selected_base}-ca.pem: the issuer of the last certificate was not checked; clients verify it with the root they trust"
    fi
    report_check "${leaf}" "${ca}" "${has_root}" "${key_kind:-${key_name}}" "${signature}" "${end}" "${days}" "${earliest}"
    if ((failures > 0)); then
        printf '%d check(s) failed\n' "${failures}" >&2
        exit 1
    fi
}

# report_check <leaf> <root> <has root> <key> <signature> <leaf end> <days> <earliest end>: what a client sees, and
# a command that verifies a connection, its arguments quoted for the shell.
report_check() {
    local leaf="$1" ca="$2" name first=""
    local -a leaf_names=()
    printf '\n  subject     %s\n' "$(shown_name "${leaf}" subject)"
    printf '  issuer      %s\n' "$(shown_name "${leaf}" issuer)"
    printf '  names       %s\n' "$(openssl x509 -in "${leaf}" -noout -ext subjectAltName 2> /dev/null | tail -n +2 | sed 's/^ *//')"
    printf '  algorithm   %s, signed with %s\n' "$4" "$5"
    printf '  SHA-256     %s\n' "$(fingerprint "${leaf}")"
    printf '  expires     %s, %s day(s) from now\n' "$(utc "$6")" "$7"
    printf '  chain ends  %s, the earliest end among the leaf, its intermediates and its root\n' "$(utc "$8")"
    if [[ "$3" == yes ]]; then
        printf '  root        %s\n' "$(shown_name "${ca}" subject)"
        printf '  root SHA-256  %s\n' "$(fingerprint "${ca}")"
        if name="$(root_export_filename "${ca}")"; then
            printf '  a managing machine keeps the root as %s\n' "${name}"
        fi
    fi
    printf '\nThe backend checks the rest at start: AllowedHosts and Session:Host against these names, and its runtime'"'"'s\n'
    printf 'algorithms. This command verifies a connection, assuming the %s:\n' \
        "$(if [[ -n "${credentials}" ]]; then printf 'development address of launchSettings.json'; else printf 'shipped socket, 127.0.0.1:%s' "${PORT}"; fi)"
    mapfile -t leaf_names < <(read_subject_alt_names "${leaf}" DNS || true)
    for name in "${leaf_names[@]}"; do
        if [[ "${name}" =~ ${DNS_FORM} ]]; then
            first="${name}"
            break
        fi
    done
    if [[ -z "${first}" ]]; then
        printf '  (none: the leaf holds no DNS name a client could ask for)\n'
        return 0
    fi
    printf '  openssl s_client -connect %q -servername %q -verify_hostname %q -verify_return_error' \
        "127.0.0.1:$(if [[ -n "${credentials}" ]]; then printf '%s' "${DEV_PORT}"; else printf '%s' "${PORT}"; fi)" \
        "${first}" "${first}"
    if [[ "$3" == yes ]]; then
        printf ' -CAfile %q' "${ca}"
    fi
    printf ' -tls1_3 -brief </dev/null\n'
    printf 'It verifies the chain the service presents and that its leaf holds that name; -brief prints no fingerprint.\n'
}

case "${command}" in
    generate) cmd_generate ;;
    restore) cmd_restore ;;
    check) cmd_check ;;
    trust) cmd_trust ;;
    untrust) cmd_untrust ;;
    state) cmd_state ;;
esac
