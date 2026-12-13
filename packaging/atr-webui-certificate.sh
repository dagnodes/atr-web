#!/usr/bin/env bash
# SPDX-License-Identifier: MIT
# atr-webui-certificate.sh: ATR Web's certificate directory, /etc/atr-webui/ws-certs.d, which holds the certificates
# the service may present, in Cockpit's form (README.md, "HTTPS and certificates"). install.sh installs this script
# and calls it; as root on the installed tree:
#
#     sudo /usr/local/libexec/atr-webui/atr-webui-certificate.sh check
#
# Commands:
#
#   generate  writes the generated set: 0-self-signed.cert (the leaf), 0-self-signed.key (its key) and
#             0-self-signed-ca.pem (the root that issued it), both certificates valid for the same 397 days. The
#             root's key exists in one subshell, which turns off tracing and automatic export, sets the core file
#             size limit to 0, and hands the key to openssl through pipes. The key reaches no file, command line,
#             environment of a command, or output of the script. Whether the host keeps a crashed process's memory
#             is its own policy: a core dump piped to a program, as systemd-coredump takes one, is not bound by that
#             limit (core(5)). Once the subshell ends nothing signs under that root, so a new leaf always comes with
#             a new root. Refused while 0-self-signed.cert exists unless --replace is given. No other name is
#             touched: every other name in the directory is the operator's.
#   restore   puts the previous generated set back, and keeps the one it replaces as the previous. Refused when the
#             previous set does not check out or is not valid now, before the current set is touched.
#   check     checks the files of every stored pair (a key's mode and owner, certificates alone in the public files),
#             and the selected pair in full: the key against the leaf, the dates of the leaf, its intermediates and
#             its root, the algorithm and the usages, each certificate of the .cert issued by the next, and the chain
#             under the pair's -ca.pem as the one trust anchor where there is one. It prints what a client sees and an
#             openssl s_client line that verifies a connection. The checks that depend on the service's
#             configuration (AllowedHosts, Session:Host) are the backend's at start.
#   state     prints what the directory holds once a stopped publication is finished or undone: absent, pair <file>,
#             none, or partial (files of the generated set without its .cert); and on a second line, when one is
#             stopped, what the next run does with it: pending complete, pending undo or pending discard. Changes
#             nothing, and fails where the next run would.
#
# The service selects the .cert whose complete file name is last in byte order, with the .key of the same base name,
# as cockpit-tls does. A file counts when it is a regular file, not a link, named <base>.cert, <base>.key or
# <base>-ca.pem, the base matching [A-Za-z0-9][A-Za-z0-9._-]{0,63}; check reports every other entry.
# atr-webui.service loads the directory with LoadCredential=, which copies the files when the service starts: a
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
#   --root DIR          act on DIR/etc/atr-webui instead of /etc/atr-webui (tests/packaging)
#   --credentials DIR   act on a development credentials directory (docs/development.md): the set is written as
#                       tls_0-self-signed.cert, tls_0-self-signed.key and tls_0-self-signed-ca.pem, the names
#                       systemd gives the files of LoadCredential=tls:<directory>, and is owned by the caller
#   --lock-fd N         the caller (install.sh) holds the lock on descriptor N; without it the script takes the lock
#                       itself: /run/lock/atr-webui-install.lock, or the directory of --root or --credentials
#   generate only:
#   --replace           replace an existing generated set
#   --tls-org ORG       the organisation in both subjects: letters, digits, space . _ -, starting with a letter or
#                       a digit and not ending in a space. A first generation needs it; a regeneration keeps the root's
#   --tls-unit UNIT     the organisational unit, in the same form and with the same rule
#   --tls-node LABEL    what the root vouches for, in its common name: [a-z0-9][a-z0-9.-]*; default the host's short
#                       name in lower case, or the root's on a regeneration
#   --tls-host NAME     a DNS name of the leaf; given once or more, it states the whole set. Default atr.localhost,
#                       or the leaf's names on a regeneration
#   --tls-ip ADDRESS    an IP address of the leaf, without brackets; given once or more, it states the whole set.
#                       Default none, or the leaf's addresses on a regeneration
#   --tls-no-ip         no IP address
#   --tls-algorithm A   ecdsa-p384 (default, with SHA-384), ml-dsa-65 or ml-dsa-87, for the root and the leaf alike;
#                       a regeneration keeps the leaf's
#   --dry-run           check the inputs and print what would be generated; change nothing, take no lock
#
# Test hooks, read only with --root or --credentials: ATR_WEBUI_CERT_STOP_AFTER=<step> exits with status 97 where a
# run could be stopped (staging, staged, replaced-cert, replaced, new-key, new-root, published, previous-removed,
# previous-kept, restore-staged, rollback-returned, rollback-displaced), and ATR_WEBUI_NOW (Unix seconds) is the time
# check, restore and recovery compare the dates with.
set -euo pipefail
umask 077
export LC_ALL=C

readonly GENERATED_BASE=0-self-signed
readonly LIFETIME_DAYS=397 WARN_DAYS=30 PORT=28626 DEV_PORT=38610
readonly SUFFIXES=(.cert .key -ca.pem)
readonly BASE_FORM='[A-Za-z0-9][A-Za-z0-9._-]{0,63}'
readonly ORG_FORM='^[A-Za-z0-9]([A-Za-z0-9 ._-]*[A-Za-z0-9._-])?$'
readonly NODE_FORM='^[a-z0-9][a-z0-9.-]*$'
readonly DNS_FORM='^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?(\.[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?)*$'
# The root's common name around its three parts: "<org> <unit> (<label>) ATR Web Root CA <YYYYMMDDTHHMMSSZ>".
readonly ROOT_CN_TEXT=' ATR Web Root CA '

die() {
    printf 'atr-webui-certificate.sh: %s\n' "$1" >&2
    exit 1
}
say() { printf 'atr-webui-certificate.sh: %s\n' "$1"; }

usage='usage: atr-webui-certificate.sh generate|restore|check|state [--root DIR | --credentials DIR] [--lock-fd N]
       generate: [--replace] [--dry-run] [--tls-org ORG] [--tls-unit UNIT] [--tls-node LABEL] [--tls-host NAME]...
                 [--tls-ip ADDRESS]... [--tls-no-ip] [--tls-algorithm ecdsa-p384|ml-dsa-65|ml-dsa-87]'

(($# > 0)) || die "${usage}"
command="$1"
shift
case "${command}" in
    generate | restore | check | state) ;;
    *) die "unknown command ${command}; ${usage}" ;;
esac

root="" credentials="" lock_fd="" replace=no dry_run=no
org="" unit="" node="" algorithm="" hosts_given=no ips_given=no
hosts=() ips=()
while (($# > 0)); do
    case "$1" in
        --root | --credentials | --lock-fd | --tls-org | --tls-unit | --tls-node | --tls-host | --tls-ip | --tls-algorithm)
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
        || [[ -n "${org}${unit}${node}${algorithm}" ]]
}
if [[ "${command}" != generate ]] && generation_options_given; then
    die "the --tls- options, --replace and --dry-run belong to generate"
fi
[[ -z "${root}" || -z "${credentials}" ]] || die "--root and --credentials exclude each other"
[[ -z "${lock_fd}" || "${lock_fd}" =~ ^[0-9]+$ ]] || die "--lock-fd needs a descriptor number"
if [[ -n "${credentials}" ]]; then
    [[ "${credentials}" == /* && -d "${credentials}" ]] || die "--credentials needs an existing absolute directory"
fi

# The certificate directory, the directories beside it, and the prefix its files carry. A development credentials
# directory holds what systemd would pass: the files with the prefix tls_, beside api-keys and session-key.
if [[ -n "${credentials}" ]]; then
    readonly CERT_DIR="${credentials}" PREFIX=tls_ PARENT="${credentials}"
else
    readonly CERT_DIR="${root}/etc/atr-webui/ws-certs.d" PREFIX="" PARENT="${root}/etc/atr-webui"
fi
readonly STAGING_DIR="${PARENT}/ws-certs.new" PREVIOUS_DIR="${PARENT}/ws-certs.previous"
readonly DISPLACED_DIR="${STAGING_DIR}/replaced" PHASE_FILE="${STAGING_DIR}/phase"
# generate or restore: where the pending set came from, and where it goes when it is withdrawn or undone.
readonly ORIGIN_FILE="${STAGING_DIR}/origin"
# Written before a publication creates the certificate directory, so that an undo removes the directory it created.
readonly CREATED_MARK="${STAGING_DIR}/created-certificate-directory"
readonly SCRATCH="${root}${credentials}"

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
cleanup() {
    local path
    for path in "${discard_on_failure}" "${work_dir}" "${issue_log}"; do
        if [[ -n "${path}" ]]; then
            rm -rf -- "${path}"
        fi
    done
}
trap cleanup EXIT

# stop_after <step>: a scratch run exits here when ATR_WEBUI_CERT_STOP_AFTER names the step, as a run stopped there
# would, leaving the publication as it is; tests/packaging/certificate.sh shows what the next run makes of it.
# A run on the host does not read the variable.
stop_after() {
    if [[ -n "${SCRATCH}" && "${ATR_WEBUI_CERT_STOP_AFTER:-}" == "$1" ]]; then
        printf 'atr-webui-certificate.sh: stopped after %s, as the test asked\n' "$1" >&2
        discard_on_failure=""
        cleanup
        trap - EXIT
        exit 97
    fi
}

now() {
    if [[ -n "${SCRATCH}" && -n "${ATR_WEBUI_NOW:-}" ]]; then
        printf '%s\n' "${ATR_WEBUI_NOW}"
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
        exec {lock}> /run/lock/atr-webui-install.lock
    fi
    flock -n "${lock}" || die "another install.sh or atr-webui-certificate.sh is running on this tree; nothing was changed"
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
# shown_name <file> subject|issuer: the name as people read it, O first: O=DagNodes, OU=PROD, CN=atr.localhost.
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
# GEN_REST (a key or a root of the generated set) are yes or no.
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
            if [[ -e "$(live_generated_path .cert)" ]]; then GEN_CERT=yes; fi
            if [[ -e "$(live_generated_path .key)" || -e "$(live_generated_path -ca.pem)" ]]; then GEN_REST=yes; fi
            return 0
            ;;
    esac
    # The undo: in the publishing phase the generated files in the directory leave; the replaced ones come back.
    for suffix in "${SUFFIXES[@]}"; do
        if [[ -e "$(displaced_path "${suffix}")" ]] \
            || [[ "${phase}" == retiring && -e "$(live_generated_path "${suffix}")" ]]; then
            if [[ "${suffix}" == .cert ]]; then GEN_CERT=yes; else GEN_REST=yes; fi
        fi
    done
    if [[ -e "${CREATED_MARK}" && "${GEN_CERT}${GEN_REST}" == nono ]] \
        && [[ -z "$(find "${CERT_DIR}" -mindepth 1 -maxdepth 1 ! -name "${PREFIX}${GENERATED_BASE}*" -print -quit 2> /dev/null)" ]]; then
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

# resolve_inputs: the generation's parts from the options, the set being replaced, and the defaults, checked.
resolve_inputs() {
    local cert ca old_subject old_cn existing=no dns_text ip_text
    cert="$(live_generated_path .cert)" ca="$(live_generated_path -ca.pem)"
    local old_org="" old_unit="" old_node="" old_algorithm=""
    local -a old_hosts=() old_ips=()
    if [[ "${replace}" == yes && -e "${cert}" ]]; then
        existing=unreadable
        if eligible "${cert}" && eligible "${ca}" && old_algorithm="$(algorithm_of "${cert}")" \
            && old_subject="$(subject_of "${ca}")" \
            && [[ "${old_subject}" =~ ^CN=([^,]+),OU=([^,]+),O=([^,]+)$ ]]; then
            old_cn="${BASH_REMATCH[1]}" old_unit="${BASH_REMATCH[2]}" old_org="${BASH_REMATCH[3]}"
            # The names are read back whole or not at all: a regeneration neither drops an address nor falls back to
            # the default name because openssl could not read one.
            if [[ "${old_cn}" =~ ^(.*)\ \(([a-z0-9][a-z0-9.-]*)\)${ROOT_CN_TEXT}[0-9]{8}T[0-9]{6}Z$ \
                && "${BASH_REMATCH[1]}" == "${old_org} ${old_unit}" ]] \
                && old_node="${BASH_REMATCH[2]}" \
                && dns_text="$(read_subject_alt_names "${cert}" DNS)" && [[ -n "${dns_text}" ]] \
                && ip_text="$(read_subject_alt_names "${cert}" IP)"; then
                mapfile -t old_hosts <<< "${dns_text}"
                if [[ -n "${ip_text}" ]]; then
                    mapfile -t old_ips <<< "${ip_text}"
                fi
                existing=yes
            fi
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
    [[ -n "${org}" && -n "${unit}" ]] || die "a first generation needs --tls-org and --tls-unit, which name the
  organisation and the unit in both subjects (for example --tls-org DagNodes --tls-unit PROD); nothing was changed"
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
    ((${#hosts[@]} > 0)) || hosts=(atr.localhost)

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
# host's policy (core(5)). openssl's messages go to the issue log; they hold no key. errexit does not hold in
# a function called as "issue_set || ...", so each step states its status: 4 preparing the subshell, 1 the root's
# key, 2 the root, 3 the leaf.
issue_set() (
    set +x +a
    trap - DEBUG RETURN ERR
    ulimit -c 0 || exit 4
    unset -v ca_signing_key_pem || exit 4
    local +x ca_signing_key_pem || exit 4
    ca_signing_key_pem="$(openssl genpkey "${key_options_list[@]}" 2>> "${issue_log}")" || exit 1
    openssl req -new -x509 -key <(printf '%s\n' "${ca_signing_key_pem}") "${digest[@]}" \
        -config <(printf '%s\n' '[req]' 'distinguished_name = dn' 'x509_extensions = root' 'prompt = no' '[dn]' \
            '[root]' 'basicConstraints = critical,CA:TRUE,pathlen:0' 'keyUsage = critical,keyCertSign' \
            'subjectKeyIdentifier = hash' "nameConstraints = critical,${permitted}") \
        -subj "/O=${org}/OU=${unit}/CN=${root_cn}" -set_serial "$(random_certificate_serial)" \
        -not_before "${not_before}" -not_after "${not_after}" -out "$(staged_path -ca.pem)" 2>> "${issue_log}" || exit 2
    openssl req -new -key "$(staged_path .key)" -subj "/O=${org}/OU=${unit}/CN=${leaf_cn}" \
        -config <(printf '%s\n' '[req]' 'distinguished_name = dn' 'prompt = no' '[dn]') 2>> "${issue_log}" \
        | openssl x509 -req -in /dev/stdin -CA "$(staged_path -ca.pem)" -CAkey <(printf '%s\n' "${ca_signing_key_pem}") \
            "${digest[@]}" -set_serial "$(random_certificate_serial)" -not_before "${not_before}" -not_after "${not_after}" \
            -extfile <(printf '%s\n' "subjectAltName = ${alt_names}" 'basicConstraints = critical,CA:FALSE' \
                'keyUsage = critical,digitalSignature' 'extendedKeyUsage = serverAuth' \
                'subjectKeyIdentifier = hash' 'authorityKeyIdentifier = keyid') \
            -out "$(staged_path .cert)" 2>> "${issue_log}" || exit 3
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
        root_stamp_taken "${stamp}" || break
        sleep 1
    done
    local not_before not_after
    not_before="$(date -u -d "@${seconds}" +%Y%m%d%H%M%SZ)"
    not_after="$(date -u -d "@$((seconds + LIFETIME_DAYS * 86400))" +%Y%m%d%H%M%SZ)"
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
            *) failed="openssl could not issue the leaf" ;;
        esac
        die "${failed}; ${STAGING_DIR} is removed and nothing else was changed:
  $(tail -n 2 -- "${issue_log}" | tr '\n' ' ')"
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
    discard_on_failure=""
    stop_after staged
}

root_export_filename() {
    local subject cn
    subject="$(subject_of "$1")" || return 1
    [[ "${subject}" =~ ^CN=([^,]+),OU=[^,]+,O=[^,]+$ ]] || return 1
    cn="${BASH_REMATCH[1]}"
    [[ "${cn}" =~ \ \(([a-z0-9][a-z0-9.-]*)\)${ROOT_CN_TEXT}([0-9]{8}T[0-9]{6}Z)$ ]] || return 1
    printf 'atr-webui-root_%s_%s.pem\n' "${BASH_REMATCH[1]}" "${BASH_REMATCH[2]}"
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
    if [[ -z "${credentials}" ]]; then
        printf 'atr-webui.service reads the directory when it starts: systemctl restart atr-webui.service serves it.\n'
    else
        printf 'The backend reads the directory when it starts: restart dotnet run to serve it.\n'
    fi
}

# refuse_unless_replaceable: generate does not draw over a set without --replace, nor over generated files it did
# not leave complete.
refuse_unless_replaceable() {
    if [[ -e "$(live_generated_path .cert)" && "${replace}" == no ]]; then
        die "$(live_generated_path .cert) exists; generate --replace draws a new set in its place, and restore returns to the one it replaces"
    fi
    if [[ ! -e "$(live_generated_path .cert)" ]] && [[ -e "$(live_generated_path .key)" || -e "$(live_generated_path -ca.pem)" ]]; then
        die "${CERT_DIR} holds $(live_generated_path .key) or $(live_generated_path -ca.pem) without $(live_generated_path .cert);
  they are not a set this script left complete, so it does not replace them: move them out of the directory, then
  run generate again"
    fi
}

# dry_run_generate: the inputs and tools, checked against the directory as the next run will find it. No lock is
# taken and nothing is written, so it runs before install.sh's first change, /etc/atr-webui absent included.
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
    resolve_inputs
    check_tools "${algorithm}"
    local names
    names="$(printf 'DNS:%s ' "${hosts[@]}")"
    if ((${#ips[@]} > 0)); then
        names+="$(printf 'IP:%s ' "${ips[@]}")"
    fi
    say "would generate ${GENERATED_BASE} in ${CERT_DIR}:"
    printf '  names       %s\n' "${names}"
    printf '  algorithm   %s\n' "$(describe_algorithm "${algorithm}")"
    printf '  root        O=%s, OU=%s, CN=%s %s (%s)%s<time>\n' "${org}" "${unit}" "${org}" "${unit}" "${node}" "${ROOT_CN_TEXT}"
}

cmd_generate() {
    if [[ "${dry_run}" == yes ]]; then
        dry_run_generate
        return 0
    fi
    [[ -d "${PARENT}" ]] || die "${PARENT} does not exist; install.sh creates it"
    take_lock
    recover
    stop_after_recovery generate
    refuse_unless_replaceable
    resolve_inputs
    check_tools "${algorithm}"
    stage_set
    publish_pending_set
    say "generated ${GENERATED_BASE} in ${CERT_DIR}:"
    report_set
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
# of a pair that is not selected fails as well, since the directory is readable.
check_inventory() {
    local path name kind labels mode owner expected_owner key_rule
    if [[ "${owned_by_root}" == yes ]]; then
        expected_owner=0:0 key_rule="0600 and owned by root:root"
    else
        expected_owner="${EUID}" key_rule="0600 and owned by the account that runs the check"
    fi
    for path in "${CERT_DIR}"/* "${CERT_DIR}"/.[!.]* "${CERT_DIR}"/..?*; do
        [[ -e "${path}" || -L "${path}" ]] || continue
        name="${path##*/}"
        if [[ -n "${PREFIX}" ]]; then
            [[ "${name}" == "${PREFIX}"* ]] || continue
            name="${name#"${PREFIX}"}"
        fi
        kind=""
        if [[ -L "${path}" ]]; then
            kind="a symbolic link, which systemd does not pass"
        elif [[ -d "${path}" ]]; then
            kind="a directory"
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
    select_pair || die "${CERT_DIR} holds no certificate: atr-webui-certificate.sh generate writes one, or the
  operator copies a pair there (README.md)"
    local cert key ca
    cert="${CERT_DIR}/${PREFIX}${selected_base}.cert" key="${CERT_DIR}/${PREFIX}${selected_base}.key"
    ca="${CERT_DIR}/${PREFIX}${selected_base}-ca.pem"
    say "checking ${cert}"
    check_inventory
    local has_key=no has_root=no
    if eligible "${key}"; then
        has_key=yes
    else
        fail "${PREFIX}${selected_base}.key is missing or not a regular file: the service does not start with a certificate whose key it does not have"
    fi
    if eligible "${ca}"; then
        if labels_are "${ca}" CERTIFICATE; then
            has_root=yes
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
    if ((count == 0)) || [[ "${has_root}" == broken ]]; then
        ((failures > 0)) || fail "${PREFIX}${selected_base}.cert holds no certificate"
        printf '%d check(s) failed\n' "${failures}" >&2
        exit 1
    fi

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
    state) cmd_state ;;
esac
