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
#             root's key is drawn into a shell variable, reaches openssl through a pipe, and is gone when the script
#             ends: it is never in a file or a command line, so nothing signs under that root afterwards and a new
#             leaf always comes with a new root. Refused while 0-self-signed.cert exists unless --replace is given.
#             No other name is touched: every other name in the directory is the operator's.
#   restore   puts the previous generated set back, and keeps the one it replaces as the previous.
#   check     checks the files of the pair the service selects: the PEM form, the key against the leaf, the dates,
#             the algorithm and the usages, each certificate of the .cert issued by the next, and the chain under
#             the pair's -ca.pem where there is one. It prints what a client sees and the openssl s_client line that
#             verifies a connection. The checks that depend on the service's configuration (AllowedHosts,
#             Session:Host) are the backend's at start.
#   state     prints what the directory holds once a stopped run is finished or undone, for install.sh: absent,
#             pair <file>, none, or partial (files of the generated set without its .cert). Changes nothing.
#
# The service selects the .cert whose complete file name is last in byte order, with the .key of the same base name,
# as cockpit-tls does. A file counts when it is a regular file named <base>.cert, <base>.key or <base>-ca.pem, the
# base matching [A-Za-z0-9][A-Za-z0-9._-]{0,63}; check reports every other entry. atr-webui.service loads the
# directory with LoadCredential=, which copies the files when the service starts: a changed file reaches the service
# at its next restart.
#
# Publication. The .cert selects a pair, so the generated set is published certificate last, and a run that stops
# leaves the old set complete, no 0-self-signed.cert at all (a start then finds no generated pair and stops), or the
# new set complete; never a leaf beside another generation's root:
#
#   1. the new set is written into ws-certs.new (0700, beside the directory, which the unit does not load) and
#      checked as a whole;
#   2. the current generated set moves into ws-certs.new/replaced, its .cert first;
#   3. the new key and the new root move into ws-certs.d, then the new .cert;
#   4. ws-certs.new/replaced becomes ws-certs.previous, which restore returns to.
#
# The next run of any command finishes a staged set that still checks out, and otherwise puts the replaced set back
# and removes the staged one: it does not draw a second generation over a stopped one. The replaced set stays in
# ws-certs.new until step 4, so an undo tells it from an older previous set.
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
#   --tls-org ORG       the organisation in both subjects; letters, digits, space . _ -, starting with a letter or
#                       a digit. A first generation needs it; a regeneration keeps the root's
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
#   --dry-run           check the inputs and print what would be generated; change nothing
#
# Test hooks, read only with --root or --credentials: ATR_WEBUI_CERT_STOP_AFTER=<step> exits where a run could be
# stopped (staging, staged, replaced-cert, replaced, new-key, new-root, published, previous-removed, restore-staged),
# and ATR_WEBUI_NOW (Unix seconds) is the time check compares the dates with.
set -euo pipefail
umask 077
export LC_ALL=C

readonly GEN=0-self-signed
readonly LIFETIME_DAYS=397 WARN_DAYS=30 PORT=28626 DEV_PORT=38610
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
if [[ "${command}" != generate ]] && [[ "${replace}${dry_run}${hosts_given}${ips_given}" != nononono \
    || -n "${org}${unit}${node}${algorithm}" ]]; then
    die "the --tls- options, --replace and --dry-run belong to generate"
fi
[[ -z "${root}" || -z "${credentials}" ]] || die "--root and --credentials exclude each other"
[[ -z "${lock_fd}" || "${lock_fd}" =~ ^[0-9]+$ ]] || die "--lock-fd needs a descriptor number"
if [[ -n "${credentials}" ]]; then
    [[ "${credentials}" == /* && -d "${credentials}" ]] || die "--credentials needs an existing absolute directory"
fi

# The certificate directory, the two directories beside it, and the prefix its files carry. A development credentials
# directory holds what systemd would pass: the files with the prefix tls_, beside api-keys and session-key.
if [[ -n "${credentials}" ]]; then
    readonly CERTS="${credentials}" PREFIX=tls_ PARENT="${credentials}"
else
    readonly CERTS="${root}/etc/atr-webui/ws-certs.d" PREFIX="" PARENT="${root}/etc/atr-webui"
fi
readonly NEW="${PARENT}/ws-certs.new" PREV="${PARENT}/ws-certs.previous"
readonly SCRATCH="${root}${credentials}"

# The account that owns what the script writes: root on the host, the caller on a scratch or development tree.
owned_by_root=no
if ((EUID == 0)) && [[ -z "${credentials}" ]]; then
    owned_by_root=yes
fi
readonly owned_by_root

for tool in openssl flock od date stat awk mktemp uname; do
    command -v "${tool}" > /dev/null || die "${tool} not found; nothing was changed"
done

# stop_after <step>: a scratch run exits here when ATR_WEBUI_CERT_STOP_AFTER names the step, as a run stopped there
# would; tests/packaging/certificate.sh shows what the next run makes of it. A run on the host does not read it.
stop_after() {
    if [[ -n "${SCRATCH}" && "${ATR_WEBUI_CERT_STOP_AFTER:-}" == "$1" ]]; then
        printf 'atr-webui-certificate.sh: stopped after %s, as the test asked\n' "$1" >&2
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
# shown_subject <file> subject|issuer: the name as people read it, O first: O=DagNodes, OU=PROD, CN=atr.localhost.
shown_name() { openssl x509 -in "$1" -noout "-$2" -nameopt RFC2253,sep_comma_plus_space,-dn_rev | sed 's/^[a-z]*=//'; }
date_of() { date -u -d "$(openssl x509 -in "$1" -noout "-$2" | sed 's/^[^=]*=//')" +%s; }

# san <file> DNS|IP: the leaf's DNS names or IP addresses, one per line, the addresses in canonical form.
san() {
    local entry
    while IFS= read -r entry; do
        case "$2:${entry}" in
            DNS:DNS:*) printf '%s\n' "${entry#DNS:}" ;;
            IP:"IP Address:"*) canonical_ip "${entry#IP Address:}" ;;
        esac
    done < <(openssl x509 -in "$1" -noout -ext subjectAltName 2> /dev/null | tail -n +2 | tr ',' '\n' | sed 's/^ *//')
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

counts() { [[ "$1" =~ ^${BASE_FORM}(\.cert|\.key|-ca\.pem)$ ]]; }

# select_pair: SELECTED is the base name of the .cert that is last in byte order among the files that count, or empty.
select_pair() {
    local path name
    SELECTED=""
    [[ -d "${CERTS}" ]] || return 1
    for path in "${CERTS}/${PREFIX}"*.cert; do
        name="${path##*/}"
        name="${name#"${PREFIX}"}"
        if [[ -f "${path}" && ! -L "${path}" ]] && counts "${name}"; then
            SELECTED="${name%.cert}"
        fi
    done
    [[ -n "${SELECTED}" ]]
}

gen() { printf '%s/%s%s%s\n' "${CERTS}" "${PREFIX}" "${GEN}" "$1"; }

# set_checks_out <cert> <key> <root>: the three files are one set: certificates and one key in PEM, the key of the
# leaf, the leaf issued by the root for a TLS server, the root signed by its own key. Dates are check's.
set_checks_out() {
    [[ "$(pem_labels "$1" 2> /dev/null)" == CERTIFICATE ]] || return 1
    [[ "$(pem_labels "$3" 2> /dev/null)" == CERTIFICATE ]] || return 1
    [[ "$(pem_labels "$2" 2> /dev/null)" == "PRIVATE KEY" ]] || return 1
    local leaf_key
    leaf_key="$(public_key_of_cert "$1")" || return 1
    [[ -n "${leaf_key}" && "$(public_key_of_key "$2")" == "${leaf_key}" ]] || return 1
    openssl verify -x509_strict -check_ss_sig -purpose sslserver -no_check_time -CAfile "$3" "$1" > /dev/null 2>&1
}

# staged_checks_out: the staged set checks out, its key and root taken from the certificate directory where step 3
# already moved them there.
staged_checks_out() {
    local key="${NEW}/${GEN}.key" ca="${NEW}/${GEN}-ca.pem"
    [[ -e "${key}" ]] || key="$(gen .key)"
    [[ -e "${ca}" ]] || ca="$(gen -ca.pem)"
    [[ -f "${key}" && -f "${ca}" ]] && set_checks_out "${NEW}/${GEN}.cert" "${key}" "${ca}"
}

move() { mv -T -- "$1" "$2"; }

# retire: step 2. The generated set in the certificate directory moves into ws-certs.new/replaced, its .cert first.
retire() {
    local suffix
    for suffix in .cert .key -ca.pem; do
        if [[ -e "$(gen "${suffix}")" ]]; then
            [[ -d "${NEW}/replaced" ]] || make_private_dir "${NEW}/replaced"
            move "$(gen "${suffix}")" "${NEW}/replaced/${GEN}${suffix}"
            if [[ "${suffix}" == .cert ]]; then
                stop_after replaced-cert
            fi
        fi
    done
    stop_after replaced
}

# finish: steps 2 to 4 for the set in ws-certs.new, from wherever a run stopped. A first set becomes the whole
# certificate directory in one rename.
finish() {
    if [[ ! -d "${CERTS}" ]]; then
        set_mode 00755 "${NEW}"
        move "${NEW}" "${CERTS}"
        stop_after published
        return 0
    fi
    # Step 3 has not begun while the staged key and root are both in ws-certs.new; after that, the generated files
    # in the certificate directory are the new set's and stay.
    if [[ -e "${NEW}/${GEN}.key" && -e "${NEW}/${GEN}-ca.pem" ]]; then
        retire
    fi
    if [[ -e "${NEW}/${GEN}.key" ]]; then
        move "${NEW}/${GEN}.key" "$(gen .key)"
        stop_after new-key
    fi
    if [[ -e "${NEW}/${GEN}-ca.pem" ]]; then
        move "${NEW}/${GEN}-ca.pem" "$(gen -ca.pem)"
        stop_after new-root
    fi
    move "${NEW}/${GEN}.cert" "$(gen .cert)"
    stop_after published
    keep_replaced
}

# keep_replaced: step 4. The replaced set becomes the previous one, which ends the publication.
keep_replaced() {
    if [[ -d "${NEW}/replaced" ]]; then
        rm -rf -- "${PREV}"
        stop_after previous-removed
        move "${NEW}/replaced" "${PREV}"
    fi
    rmdir -- "${NEW}"
}

# undo: a staged set that does not check out leaves, and the replaced set comes back. The staged files step 3 moved
# out go back into ws-certs.new first, so a stop in between finds the same state and undoes it again.
undo() {
    local suffix
    for suffix in .key -ca.pem; do
        if [[ ! -e "${NEW}/${GEN}${suffix}" && -e "$(gen "${suffix}")" ]]; then
            move "$(gen "${suffix}")" "${NEW}/${GEN}${suffix}"
        fi
    done
    if [[ -d "${NEW}/replaced" ]]; then
        for suffix in .key -ca.pem .cert; do
            if [[ -e "${NEW}/replaced/${GEN}${suffix}" ]]; then
                move "${NEW}/replaced/${GEN}${suffix}" "$(gen "${suffix}")"
            fi
        done
    fi
    rm -rf -- "${NEW}"
}

# recover: finishes or undoes what a stopped run left in ws-certs.new.
recover() {
    [[ -d "${NEW}" ]] || return 0
    if [[ -e "${NEW}/${GEN}.cert" ]]; then
        if staged_checks_out; then
            say "an earlier run stopped before it published the set it generated; publishing it now"
            finish
        else
            say "an earlier run staged a set that does not check out; removing it and keeping the set it replaced"
            undo
        fi
    elif [[ -e "${NEW}/${GEN}.key" || -e "${NEW}/${GEN}-ca.pem" ]]; then
        say "an earlier run stopped while it wrote a set; removing that set"
        rm -rf -- "${NEW}"
    else
        keep_replaced
    fi
}

# predict: what the certificate directory holds of the generated set once recover has run, without running it:
# EXISTS, GEN_CERT and GEN_REST (a key or a root of the set) are yes or no.
predict() {
    EXISTS=no GEN_CERT=no GEN_REST=no
    if [[ -d "${CERTS}" ]]; then EXISTS=yes; fi
    if [[ -e "$(gen .cert)" ]]; then GEN_CERT=yes; fi
    if [[ -e "$(gen .key)" || -e "$(gen -ca.pem)" ]]; then GEN_REST=yes; fi
    [[ -d "${NEW}" && -e "${NEW}/${GEN}.cert" ]] || return 0
    if staged_checks_out; then
        EXISTS=yes GEN_CERT=yes GEN_REST=yes
        return 0
    fi
    # The undo: what step 3 moved in goes, what step 2 moved out comes back.
    local suffix rest=no
    for suffix in .key -ca.pem; do
        if [[ -e "${NEW}/${GEN}${suffix}" && -e "$(gen "${suffix}")" ]] || [[ -e "${NEW}/replaced/${GEN}${suffix}" ]]; then
            rest=yes
        fi
    done
    GEN_REST="${rest}"
    if [[ -e "${NEW}/replaced/${GEN}.cert" ]]; then GEN_CERT=yes; fi
    return 0
}

cmd_state() {
    predict
    if [[ "${EXISTS}" == no ]]; then
        printf 'absent\n'
        return 0
    fi
    local path name selected=""
    for path in "${CERTS}/${PREFIX}"*.cert; do
        name="${path##*/}"
        name="${name#"${PREFIX}"}"
        if [[ -f "${path}" && ! -L "${path}" && "${name}" != "${GEN}.cert" ]] && counts "${name}"; then
            selected="${name}"
        fi
    done
    if [[ "${GEN_CERT}" == yes && ( -z "${selected}" || "${GEN}.cert" > "${selected}" ) ]]; then
        selected="${GEN}.cert"
    fi
    if [[ -n "${selected}" ]]; then
        printf 'pair %s\n' "${selected}"
    elif [[ "${GEN_REST}" == yes ]]; then
        printf 'partial\n'
    else
        printf 'none\n'
    fi
}

# resolve_inputs: the generation's parts from the options, the set being replaced, and the defaults, checked.
resolve_inputs() {
    local cert ca old_subject old_cn existing=no
    cert="$(gen .cert)" ca="$(gen -ca.pem)"
    local old_org="" old_unit="" old_node="" old_algorithm=""
    local -a old_hosts=() old_ips=()
    if [[ "${replace}" == yes && -e "${cert}" ]]; then
        existing=unreadable
        if [[ -f "${cert}" && -f "${ca}" ]] && old_algorithm="$(algorithm_of "${cert}")" \
            && old_subject="$(subject_of "${ca}")" \
            && [[ "${old_subject}" =~ ^CN=([^,]+),OU=([^,]+),O=([^,]+)$ ]]; then
            old_cn="${BASH_REMATCH[1]}" old_unit="${BASH_REMATCH[2]}" old_org="${BASH_REMATCH[3]}"
            if [[ "${old_cn}" =~ ^(.*)\ \(([a-z0-9][a-z0-9.-]*)\)${ROOT_CN_TEXT}[0-9]{8}T[0-9]{6}Z$ \
                && "${BASH_REMATCH[1]}" == "${old_org} ${old_unit}" ]]; then
                old_node="${BASH_REMATCH[2]}"
                mapfile -t old_hosts < <(san "${cert}" DNS)
                mapfile -t old_ips < <(san "${cert}" IP)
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
    esac
}

serial() { printf '0x%s\n' "$(od -An -N16 -tx1 /dev/urandom | tr -d ' \n')"; }

# stage: step 1. Writes the set into ws-certs.new, the .cert last, and checks it as a whole.
stage() {
    local -a key_opts digest=()
    mapfile -t key_opts < <(key_options "${algorithm}")
    [[ "${algorithm}" != ecdsa-p384 ]] || digest=(-sha384)
    local seconds stamp not_before not_after
    seconds="$(date -u +%s)"
    stamp="$(date -u -d "@${seconds}" +%Y%m%dT%H%M%SZ)"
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

    make_private_dir "${NEW}"
    # A failure while the set is written leaves no half-written set behind.
    trap 'rm -rf -- "${NEW}"' EXIT
    openssl genpkey "${key_opts[@]}" -out "${NEW}/${GEN}.key" 2> /dev/null
    set_mode 0600 "${NEW}/${GEN}.key"
    stop_after staging
    local root_key
    root_key="$(openssl genpkey "${key_opts[@]}" 2> /dev/null)"
    openssl req -new -x509 -key <(printf '%s\n' "${root_key}") "${digest[@]}" \
        -config <(printf '%s\n' '[req]' 'distinguished_name = dn' 'x509_extensions = root' 'prompt = no' '[dn]' \
            '[root]' 'basicConstraints = critical,CA:TRUE,pathlen:0' 'keyUsage = critical,keyCertSign' \
            'subjectKeyIdentifier = hash' "nameConstraints = critical,${permitted}") \
        -subj "/O=${org}/OU=${unit}/CN=${root_cn}" -set_serial "$(serial)" \
        -not_before "${not_before}" -not_after "${not_after}" -out "${NEW}/${GEN}-ca.pem" 2> /dev/null
    openssl req -new -key "${NEW}/${GEN}.key" -subj "/O=${org}/OU=${unit}/CN=${leaf_cn}" \
        -config <(printf '%s\n' '[req]' 'distinguished_name = dn' 'prompt = no' '[dn]') 2> /dev/null \
        | openssl x509 -req -in /dev/stdin -CA "${NEW}/${GEN}-ca.pem" -CAkey <(printf '%s\n' "${root_key}") \
            "${digest[@]}" -set_serial "$(serial)" -not_before "${not_before}" -not_after "${not_after}" \
            -extfile <(printf '%s\n' "subjectAltName = ${alt_names}" 'basicConstraints = critical,CA:FALSE' \
                'keyUsage = critical,digitalSignature' 'extendedKeyUsage = serverAuth' \
                'subjectKeyIdentifier = hash' 'authorityKeyIdentifier = keyid') \
            -out "${NEW}/${GEN}.cert" 2> /dev/null
    root_key=""
    set_mode 0644 "${NEW}/${GEN}-ca.pem"
    set_mode 0644 "${NEW}/${GEN}.cert"

    set_checks_out "${NEW}/${GEN}.cert" "${NEW}/${GEN}.key" "${NEW}/${GEN}-ca.pem" \
        || die "the generated set does not check out; ${NEW} is removed and nothing else was changed"
    local -a got_hosts got_ips
    mapfile -t got_hosts < <(san "${NEW}/${GEN}.cert" DNS)
    mapfile -t got_ips < <(san "${NEW}/${GEN}.cert" IP)
    [[ "${got_hosts[*]}" == "${hosts[*]}" && "${got_ips[*]-}" == "${ips[*]-}" ]] \
        || die "the generated leaf holds other names than the ones asked for; nothing was changed"
    trap - EXIT
    stop_after staged
}

copy_name() {
    local subject cn
    subject="$(subject_of "$1")" || return 1
    [[ "${subject}" =~ ^CN=([^,]+),OU=[^,]+,O=[^,]+$ ]] || return 1
    cn="${BASH_REMATCH[1]}"
    [[ "${cn}" =~ \ \(([a-z0-9][a-z0-9.-]*)\)${ROOT_CN_TEXT}([0-9]{8}T[0-9]{6}Z)$ ]] || return 1
    printf 'atr-webui-root_%s_%s.pem\n' "${BASH_REMATCH[1]}" "${BASH_REMATCH[2]}"
}

# report_set: what a regeneration or a restore put in place, and the trust it asks of clients.
report_set() {
    local cert ca expires
    cert="$(gen .cert)" ca="$(gen -ca.pem)"
    expires="$(date_of "${cert}" enddate)"
    printf '  names       %s\n' "$(openssl x509 -in "${cert}" -noout -ext subjectAltName | tail -n +2 | sed 's/^ *//')"
    printf '  algorithm   %s\n' "$(describe_algorithm "$(algorithm_of "${cert}")")"
    printf '  expires     %s\n' "$(date -u -d "@${expires}" +%Y-%m-%dT%H:%M:%SZ)"
    printf '  root        %s\n' "$(shown_name "${ca}" subject)"
    printf '  root SHA-256  %s\n' "$(fingerprint "${ca}")"
    printf '  leaf SHA-256  %s\n' "$(fingerprint "${cert}")"
    select_pair || true
    if [[ "${SELECTED}" != "${GEN}" ]]; then
        printf '%s sorts after %s and is the pair the service presents: the generated set is not in use, and\n' \
            "${PREFIX}${SELECTED}.cert" "${PREFIX}${GEN}.cert"
        printf 'no client needs its root.\n'
    else
        printf 'Clients trust %s, after comparing its SHA-256 fingerprint with the one above;\n' "${ca}"
        printf 'a managing machine keeps it as %s.\n' "$(copy_name "${ca}" || printf 'the root of this node')"
    fi
    if [[ -z "${credentials}" ]]; then
        printf 'atr-webui.service reads the directory when it starts: systemctl restart atr-webui.service serves it.\n'
    else
        printf 'The backend reads the directory when it starts: restart dotnet run to serve it.\n'
    fi
}

cmd_generate() {
    [[ -d "${PARENT}" ]] || die "${PARENT} does not exist; install.sh creates it"
    if [[ "${dry_run}" == no ]]; then
        take_lock
        recover
    fi
    if [[ -e "$(gen .cert)" && "${replace}" == no ]]; then
        die "$(gen .cert) exists; generate --replace draws a new set in its place, and restore returns to the one it replaces"
    fi
    if [[ ! -e "$(gen .cert)" ]] && [[ -e "$(gen .key)" || -e "$(gen -ca.pem)" ]]; then
        die "${CERTS} holds $(gen .key) or $(gen -ca.pem) without $(gen .cert); they are not a set this script left
  complete, so it does not replace them: move them out of the directory, then run generate again"
    fi
    resolve_inputs
    check_tools "${algorithm}"
    if [[ "${dry_run}" == yes ]]; then
        say "would generate ${GEN} in ${CERTS}:"
        local names
        names="$(printf 'DNS:%s ' "${hosts[@]}")"
        if ((${#ips[@]} > 0)); then
            names+="$(printf 'IP:%s ' "${ips[@]}")"
        fi
        printf '  names       %s\n' "${names}"
        printf '  algorithm   %s\n' "$(describe_algorithm "${algorithm}")"
        printf '  root        O=%s, OU=%s, CN=%s %s (%s)%s<time>\n' "${org}" "${unit}" "${org}" "${unit}" "${node}" \
            "${ROOT_CN_TEXT}"
        return 0
    fi
    stage
    finish
    say "generated ${GEN} in ${CERTS}:"
    report_set
}

cmd_restore() {
    take_lock
    recover
    [[ -f "${PREV}/${GEN}.cert" && -f "${PREV}/${GEN}.key" && -f "${PREV}/${GEN}-ca.pem" ]] \
        || die "there is no previous generated set in ${PREV}"
    set_checks_out "${PREV}/${GEN}.cert" "${PREV}/${GEN}.key" "${PREV}/${GEN}-ca.pem" \
        || die "the previous set in ${PREV} does not check out; nothing was changed"
    # The previous set becomes the staged one, and is published as a generated one is.
    move "${PREV}" "${NEW}"
    stop_after restore-staged
    finish
    say "restored the previous generated set in ${CERTS}; the one it replaced is the previous one now:"
    report_set
}

# cmd_check: the file checks on the selected pair. Each finding is a line: ok, warn, FAIL, or note for an entry the
# service does not use. Exits 1 when a check fails.
cmd_check() {
    take_lock
    recover
    local failures=0
    pass() { printf '  ok    %s\n' "$1"; }
    warn() { printf '  warn  %s\n' "$1"; }
    fail() {
        printf '  FAIL  %s\n' "$1"
        failures=$((failures + 1))
    }
    [[ -d "${CERTS}" ]] || die "${CERTS} does not exist: generate creates it, or the operator's pair goes there"
    select_pair || die "${CERTS} holds no certificate: atr-webui-certificate.sh generate writes one, or the
  operator copies a pair there (README.md)"
    local cert key ca
    cert="${CERTS}/${PREFIX}${SELECTED}.cert" key="${CERTS}/${PREFIX}${SELECTED}.key" ca="${CERTS}/${PREFIX}${SELECTED}-ca.pem"
    say "checking ${cert}"

    # Every entry the service does not use, and what the directory gives the service besides the selected pair.
    local path name kind
    for path in "${CERTS}"/* "${CERTS}"/.[!.]* "${CERTS}"/..?*; do
        [[ -e "${path}" || -L "${path}" ]] || continue
        name="${path##*/}"
        if [[ -n "${PREFIX}" ]]; then
            [[ "${name}" == "${PREFIX}"* ]] || continue
            name="${name#"${PREFIX}"}"
        fi
        if [[ -L "${path}" ]]; then
            kind="a symbolic link, which systemd does not pass"
        elif [[ -d "${path}" ]]; then
            kind="a directory"
        elif [[ ! -f "${path}" ]]; then
            kind="not a regular file"
        elif [[ "${name}" == .* ]]; then
            kind="a hidden file"
        elif ! counts "${name}"; then
            kind="a name outside <base>.cert, <base>.key and <base>-ca.pem"
        elif [[ "${name}" == *.cert && "${name}" != "${SELECTED}.cert" ]]; then
            printf '  note  %s is not selected: %s.cert sorts after it\n' "${PREFIX}${name}" "${PREFIX}${SELECTED}"
            continue
        elif [[ "${name}" == "${GEN}.key" || "${name}" == "${GEN}-ca.pem" ]] && [[ ! -e "$(gen .cert)" ]]; then
            printf '  note  %s is a file of the generated set without its certificate\n' "${PREFIX}${name}"
            continue
        else
            continue
        fi
        printf '  note  %s is %s; the service does not use it\n' "${PREFIX}${name}" "${kind}"
    done

    local work
    work="$(mktemp -d)"
    # shellcheck disable=SC2064 # the directory is fixed now
    trap "rm -rf -- '${work}'" EXIT
    local labels count=0
    if ! labels="$(pem_labels "${cert}")"; then
        fail "${cert} is not PEM: it holds text outside a block, or a block that does not close"
    elif [[ -z "${labels}" ]] || grep -qvx CERTIFICATE <<< "${labels}"; then
        fail "${cert} holds $(tr '\n' ',' <<< "${labels}" | sed 's/,$//; s/,/, /g'); a .cert holds certificates alone"
    else
        count="$(split_certs "${cert}" "${work}")"
        pass "${cert} holds ${count} certificate(s) in PEM"
    fi
    local key_labels
    if [[ ! -f "${key}" || -L "${key}" ]]; then
        fail "${key} is missing: the service does not start with a certificate whose key it does not have"
    elif ! key_labels="$(pem_labels "${key}")" \
        || [[ "${key_labels}" != "PRIVATE KEY" && "${key_labels}" != "EC PRIVATE KEY" && "${key_labels}" != "RSA PRIVATE KEY" ]]; then
        fail "${key} is not one private key in PEM without encryption"
    else
        local mode owner expected_owner
        mode="$(stat -c '%a' -- "${key}")" owner="$(stat -c '%u:%g' -- "${key}")"
        expected_owner="$(if [[ "${owned_by_root}" == yes ]]; then printf '0:0'; else printf '%s:%s' "${EUID}" "${owner#*:}"; fi)"
        if [[ "${mode}" == 600 && "${owner}" == "${expected_owner}" ]]; then
            pass "${key} is 0600 and owned by $(if [[ "${owned_by_root}" == yes ]]; then printf 'root:root'; else printf 'its writer'; fi)"
        else
            fail "${key} is ${mode} and owned by ${owner}; a key is 0600 and $(if [[ "${owned_by_root}" == yes ]]; then printf 'root:root'; else printf "owned by the account that runs the service"; fi)"
        fi
    fi
    if [[ -e "${ca}" ]]; then
        if ! labels="$(pem_labels "${ca}")" || [[ "${labels}" != CERTIFICATE ]]; then
            fail "${ca} is not one certificate in PEM"
        fi
    elif [[ "${SELECTED}" == "${GEN}" ]]; then
        fail "${ca} is missing: the generated pair is checked under its root"
    fi
    if ((count == 0)); then
        printf '%d check(s) failed\n' "$((failures))" >&2
        exit 1
    fi

    local leaf="${work}/0.pem" i text
    if [[ -f "${key}" ]] && [[ "$(public_key_of_key "${key}")" == "$(public_key_of_cert "${leaf}")" ]]; then
        pass "the key is the leaf's"
    else
        fail "the key does not belong to the leaf"
    fi

    # Dates of the leaf and of every intermediate.
    local t start end days dated=yes
    t="$(now)"
    for ((i = 0; i < count; i++)); do
        start="$(date_of "${work}/${i}.pem" startdate)" end="$(date_of "${work}/${i}.pem" enddate)"
        if ((t < start)); then
            fail "certificate ${i} of ${cert} is valid from $(date -u -d "@${start}" +%Y-%m-%dT%H:%M:%SZ) only"
            dated=no
        elif ((t > end)); then
            fail "certificate ${i} of ${cert} expired at $(date -u -d "@${end}" +%Y-%m-%dT%H:%M:%SZ)"
            dated=no
        fi
    done
    if [[ "${dated}" == yes && count -eq 1 ]]; then
        pass "the leaf is valid now"
    elif [[ "${dated}" == yes ]]; then
        pass "the leaf and its $((count - 1)) intermediate(s) are valid now"
    fi
    end="$(date_of "${leaf}" enddate)"
    days=$(((end - t) / 86400))
    if ((end >= t && days < WARN_DAYS)); then
        warn "the leaf expires in ${days} day(s)"
    fi

    # The leaf's key, its signature, and its usages.
    text="$(openssl x509 -in "${leaf}" -noout -text)"
    local key_kind="" bits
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
    local key_name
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

    # Each certificate of the file is issued by the next, read as its own trust anchor; the last one by the root.
    local output
    for ((i = 0; i + 1 < count; i++)); do
        if ! output="$(openssl verify -no_check_time -partial_chain -trusted "${work}/$((i + 1)).pem" "${work}/${i}.pem" 2>&1)"; then
            fail "certificate $((i + 1)) of ${cert} is not the issuer of certificate ${i}: $(grep -m1 '^error' <<< "${output}" || true)"
        fi
    done
    if ! output="$(openssl verify -no_check_time -partial_chain -trusted "${work}/$((count - 1)).pem" "${work}/$((count - 1)).pem" 2>&1)"; then
        fail "certificate $((count - 1)) of ${cert}: $(grep -m1 '^error' <<< "${output}" || true)"
    fi
    if [[ -e "${ca}" ]]; then
        local -a untrusted=()
        if ((count > 1)); then
            cat "${work}"/[1-9]*.pem > "${work}/intermediates"
            untrusted=(-untrusted "${work}/intermediates")
        fi
        if output="$(openssl verify -no_check_time -purpose sslserver -CAfile "${ca}" "${untrusted[@]}" "${leaf}" 2>&1)"; then
            pass "the chain verifies under ${ca}"
        else
            fail "the chain does not verify under ${ca}: $(grep -m1 '^error' <<< "${output}" || true)"
        fi
    else
        warn "no ${PREFIX}${SELECTED}-ca.pem: the issuer of the last certificate was not checked; clients verify it with the root they trust"
    fi

    local -a leaf_names
    mapfile -t leaf_names < <(san "${leaf}" DNS)
    local first_name="${leaf_names[0]-}"
    printf '\n  subject     %s\n' "$(shown_name "${leaf}" subject)"
    printf '  issuer      %s\n' "$(shown_name "${leaf}" issuer)"
    printf '  names       %s\n' "$(openssl x509 -in "${leaf}" -noout -ext subjectAltName 2> /dev/null | tail -n +2 | sed 's/^ *//')"
    printf '  algorithm   %s, signed with %s\n' "${key_kind:-${key_name}}" "${signature}"
    printf '  SHA-256     %s\n' "$(fingerprint "${leaf}")"
    printf '  expires     %s, %s day(s) from now\n' "$(date -u -d "@${end}" +%Y-%m-%dT%H:%M:%SZ)" "${days}"
    if [[ -e "${ca}" ]]; then
        printf '  root        %s\n' "$(shown_name "${ca}" subject)"
        printf '  root SHA-256  %s\n' "$(fingerprint "${ca}")"
        if name="$(copy_name "${ca}")"; then
            printf '  a managing machine keeps the root as %s\n' "${name}"
        fi
    fi
    printf '\nThe backend checks the rest at start: AllowedHosts and Session:Host against these names, and its runtime'"'"'s\n'
    printf 'algorithms. A verified connection completes the check; the line assumes the %s:\n' \
        "$(if [[ -n "${credentials}" ]]; then printf 'development address of launchSettings.json'; else printf 'shipped socket, 127.0.0.1:%s' "${PORT}"; fi)"
    if [[ -n "${first_name}" ]]; then
        printf '  openssl s_client -connect 127.0.0.1:%s -servername %s -verify_hostname %s -verify_return_error%s -tls1_3 -brief </dev/null\n' \
            "$(if [[ -n "${credentials}" ]]; then printf '%s' "${DEV_PORT}"; else printf '%s' "${PORT}"; fi)" \
            "${first_name}" "${first_name}" "$(if [[ -e "${ca}" ]]; then printf ' -CAfile %s' "${ca}"; fi)"
    fi
    if ((failures > 0)); then
        printf '%d check(s) failed\n' "${failures}" >&2
        exit 1
    fi
}

case "${command}" in
    generate) cmd_generate ;;
    restore) cmd_restore ;;
    check) cmd_check ;;
    state) cmd_state ;;
esac
