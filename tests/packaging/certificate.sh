#!/usr/bin/env bash
# SPDX-License-Identifier: MIT
# Runs packaging/atr-web-certificate.sh against scratch trees: the generated set's files, modes, subjects, names,
# extensions and dates for ECDSA P-384 and for each ML-DSA set this host's openssl signs with; the names contract;
# the refusals; a regeneration that keeps what the set had; restore; an operator's pair and the selection among
# pairs; a publication stopped after each of its steps, with the next run finishing or undoing it; the lock, alone
# and passed by a caller; the development credentials directory; and check's findings on broken pairs. The scratch
# directory is hostile on purpose (set-group-ID, a default ACL that opens new files to everyone, a umask of 000 and
# then 077), so a mode check holds only if the script sets its modes. Changes nothing outside its scratch directory.
#
#   tests/packaging/certificate.sh
set -euo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
readonly SCRIPT="${here}/../../packaging/atr-web-certificate.sh"
scratch="$(mktemp -d)"
readonly scratch
trap 'rm -rf -- "${scratch}"' EXIT
export LC_ALL=C

failures=0 skipped=0
skip() {
    printf 'skip  %s\n' "$1"
    skipped=$((skipped + 1))
}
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
fails() { ! "$@" > /dev/null 2>&1; }
# into_out <command...>: the command, its output in ${scratch}/out for the checks that read it.
into_out() { "$@" > "${scratch}/out" 2>&1; }
absent() { [[ ! -e "$1" ]]; }
mode_is() { [[ -e "$2" && "$(stat -c '%a' "$2")" == "$1" ]]; }
same() { cmp -s "$1" "$2"; }

chmod g+s "${scratch}"
if command -v setfacl > /dev/null; then
    setfacl -d -m u::rwx,g::rwx,o::rwx "${scratch}"
fi

# A session whose sandbox keeps files named *.key and *.pem from it cannot read what the script writes; the
# assertions need those files, so the run says so and stops.
printf 'probe\n' > "${scratch}/probe.key"
if ! head -c1 "${scratch}/probe.key" > /dev/null 2>&1; then
    # Status 77 tells a gate that nothing ran: a suite that skipped every check has not passed.
    printf 'skip  every check: this account cannot read the files named *.key it writes\n'
    exit 77
fi
rm -f "${scratch}/probe.key"

# cert <root> ...: the script on a scratch root; its output goes to ${scratch}/out. The temporary directory is one
# of the test's own, so that the root key's absence from it can be shown.
export TMPDIR="${scratch}/tmp"
mkdir -p "${TMPDIR}"
cert() {
    local root="$1"
    shift
    (umask "${MASK:-022}" && bash "${SCRIPT}" "$1" --root "${root}" "${@:2}") > "${scratch}/out" 2>&1
}
said() { grep -q -- "$1" "${scratch}/out"; }

# Readers of a set on a scratch root.
certs() { printf '%s/etc/atr-web/eye/ws-certs.d\n' "$1"; }
name_of() { openssl x509 -in "$1" -noout "-$2" -nameopt RFC2253,sep_comma_plus_space,-dn_rev | sed 's/^[a-z]*=//'; }
ext_of() { openssl x509 -in "$1" -noout -ext "$2" 2> /dev/null | tail -n +2 | sed 's/^ *//' | tr '\n' ';'; }
dates_of() { openssl x509 -in "$1" -noout -startdate -enddate | tr '\n' ' '; }
fingerprint() { openssl x509 -in "$1" -noout -fingerprint -sha256; }
# set_holds <dir> <prefix>: the generated set in <dir> is one set: the key is the leaf's and the leaf verifies under
# the root. A directory without the .cert holds no set and passes: a start there finds no generated pair.
set_holds() {
    local c="$1/$2${GEN}.cert" k="$1/$2${GEN}.key" r="$1/$2${GEN}-ca.pem" from_key from_cert
    [[ -e "${c}" ]] || return 0
    [[ -e "${k}" && -e "${r}" ]] || return 1
    from_key="$(openssl pkey -in "${k}" -pubout)" && from_cert="$(openssl x509 -in "${c}" -noout -pubkey)" || return 1
    [[ -n "${from_key}" && "${from_key}" == "${from_cert}" ]] || return 1
    openssl verify -no_check_time -trusted "${r}" "${c}" > /dev/null 2>&1
}
readonly GEN=0-self-signed
state_is() {
    local output
    output="$(bash "${SCRIPT}" state --root "$1")" || return 1
    [[ "${output%%$'\n'*}" == "$2" ]]
}
pending_is() { grep -qx -- "pending $2" <(bash "${SCRIPT}" state --root "$1"); }
said_exactly() { grep -qF -- "$1" "${scratch}/out"; }

# --- A first generation, under umask 000 ------------------------------------------------------------------------
root="${scratch}/root"
mkdir -p "${root}/etc/atr-web/eye"
check "a first generation without --tls-org and --tls-unit takes the defaults" \
    cert "${root}" generate --dry-run --tls-node node-a
check "which are DagNodes and WEB" said 'O=DagNodes, OU=WEB, CN=DagNodes WEB (node-a) ATR Web Root CA <time>'
check "--tls-unit alone overrides its default" cert "${root}" generate --dry-run --tls-unit PROD --tls-node node-a
check "and keeps the other one" said 'O=DagNodes, OU=PROD, CN=DagNodes PROD (node-a) ATR Web Root CA <time>'
check "--dry-run checks the inputs and writes nothing" \
    cert "${root}" generate --dry-run --tls-org DagNodes --tls-unit PROD --tls-node node-a
check "--dry-run prints the root it would write" said 'O=DagNodes, OU=PROD, CN=DagNodes PROD (node-a) ATR Web Root CA <time>'
check "the dry run wrote nothing" absent "$(certs "${root}")"
check "state reports a directory that does not exist" state_is "${root}" absent

before="$(date -u +%s)"
MASK=000
check "a first generation under umask 000 exits 0" \
    cert "${root}" generate --tls-org DagNodes --tls-unit PROD --tls-node node-a
MASK=022
dir="$(certs "${root}")"
leaf="${dir}/${GEN}.cert" key="${dir}/${GEN}.key" ca="${dir}/${GEN}-ca.pem"
check "the certificate directory is 0755" mode_is 755 "${dir}"
check "the leaf is 0644" mode_is 644 "${leaf}"
check "the root is 0644" mode_is 644 "${ca}"
check "the key is 0600" mode_is 600 "${key}"
check "no staging directory is left" absent "${root}/etc/atr-web/eye/ws-certs.new"
check "no previous set exists after a first generation" absent "${root}/etc/atr-web/eye/ws-certs.previous"
check "the set holds together" set_holds "${dir}" ""
check "the output names the root to trust" said "Clients trust ${ca}"
check "the output gives the name to copy the root under" said 'atr-web-eye-root_node-a_[0-9]\{8\}T[0-9]\{6\}Z\.pem'
check "the output gives both fingerprints" test "$(grep -E -c '^  (root|leaf) SHA-256  ([0-9A-F]{2}:){31}[0-9A-F]{2}$' "${scratch}/out")" = 2

# The root's key is never written: the only private key under the scratch directory is the leaf's, and no output
# or temporary file holds one.
check "the only private key in the tree is the leaf's" \
    test "$(grep -rl -- 'PRIVATE KEY' "${scratch}" | grep -v "^${scratch}/out$" | sort | tr '\n' ' ')" = "${key} "
check "the output holds no key" fails grep -q 'PRIVATE KEY' "${scratch}/out"
check "the temporary directory is left empty" test -z "$(ls -A "${TMPDIR}")"

check "the root's subject names the organisation, the unit, the node and the time" \
    grep -Eqx 'O=DagNodes, OU=PROD, CN=DagNodes PROD \(node-a\) ATR Web Root CA [0-9]{8}T[0-9]{6}Z' \
    <(name_of "${ca}" subject)
check "the root signed itself" test "$(name_of "${ca}" issuer)" = "$(name_of "${ca}" subject)"
check "the leaf's subject is the organisation, the unit and its first DNS name" \
    test "$(name_of "${leaf}" subject)" = "O=DagNodes, OU=PROD, CN=atr-eye.localhost"
check "the leaf's issuer is the root" test "$(name_of "${leaf}" issuer)" = "$(name_of "${ca}" subject)"
stamp="$(name_of "${ca}" subject | grep -Eo '[0-9]{8}T[0-9]{6}Z$')"
check "the time in the root's name is the generation's" \
    test "$(date -u -d "${stamp:0:4}-${stamp:4:2}-${stamp:6:2}T${stamp:9:2}:${stamp:11:2}:${stamp:13:2}Z" +%s)" -ge "${before}"
check "the root is a CA for one level below it, critical" test "$(ext_of "${ca}" basicConstraints)" = "CA:TRUE, pathlen:0;"
check "the root signs certificates alone, critical" test "$(ext_of "${ca}" keyUsage)" = "Certificate Sign;"
check "the root has a subject key identifier" test -n "$(ext_of "${ca}" subjectKeyIdentifier)"
check "the root permits the leaf's DNS name alone" test "$(ext_of "${ca}" nameConstraints)" = "Permitted:;DNS:atr-eye.localhost;"
check "the root's name constraints are critical" \
    grep -q 'Name Constraints: critical' <(openssl x509 -in "${ca}" -noout -ext nameConstraints)
check "the leaf names atr-eye.localhost and no address" test "$(ext_of "${leaf}" subjectAltName)" = "DNS:atr-eye.localhost;"
check "the leaf is not a CA, critical" \
    grep -q 'Basic Constraints: critical' <(openssl x509 -in "${leaf}" -noout -ext basicConstraints)
check "the leaf's basic constraints say CA:FALSE" test "$(ext_of "${leaf}" basicConstraints)" = "CA:FALSE;"
check "the leaf signs alone, critical" test "$(ext_of "${leaf}" keyUsage)" = "Digital Signature;"
check "the leaf serves TLS" test "$(ext_of "${leaf}" extendedKeyUsage)" = "TLS Web Server Authentication;"
check "the leaf names its issuer's key" \
    test "$(ext_of "${leaf}" authorityKeyIdentifier)" = "$(ext_of "${ca}" subjectKeyIdentifier)"
check "the root and the leaf share their dates" test "$(dates_of "${ca}")" = "$(dates_of "${leaf}")"
start="$(date -u -d "$(openssl x509 -in "${leaf}" -noout -startdate | cut -d= -f2)" +%s)"
end="$(date -u -d "$(openssl x509 -in "${leaf}" -noout -enddate | cut -d= -f2)" +%s)"
check "the set lasts 397 days" test $((end - start)) = $((397 * 86400))
check "the leaf is ECDSA P-384, signed with SHA-384" \
    test "$(openssl x509 -in "${leaf}" -noout -text | grep -E -c 'NIST CURVE: P-384|Signature Algorithm: ecdsa-with-SHA384')" = 3
check "check passes on the generated set" cert "${root}" check
check "check prints the s_client line for atr-eye.localhost on 28626" \
    said "openssl s_client -connect 127.0.0.1:28626 -servername atr-eye.localhost -verify_hostname atr-eye.localhost -verify_return_error -CAfile ${ca} -tls1_3 -brief"
check "state reports the generated pair" state_is "${root}" "pair ${GEN}.cert"

# --- The refusals and the names contract -------------------------------------------------------------------------
cp -- "${leaf}" "${scratch}/leaf.first"
cp -- "${ca}" "${scratch}/ca.first"
cp -- "${key}" "${scratch}/key.first"
check "generate is refused while the generated set exists" fails cert "${root}" generate --tls-org A --tls-unit B
check "that refusal names --replace" said -- '--replace'
check "the refused run changed no file" same "${leaf}" "${scratch}/leaf.first"
names="${scratch}/names"
mkdir -p "${names}/etc/atr-web/eye"
for bad in ATR-EYE.localhost '*.localhost' atr-eye.localhost. 127.0.0.1 -atr-eye.localhost 'atr_web.localhost'; do
    check "--tls-host ${bad} is refused" fails cert "${names}" generate --dry-run --tls-org A --tls-unit B --tls-host "${bad}"
done
for bad in '[::1]' 127.1 256.0.0.1 ::1::2 localhost 1.2.3.04 2001:db8::1: 1:2:3:4:5:6:7:8: :1::2; do
    check "--tls-ip ${bad} is refused" fails cert "${names}" generate --dry-run --tls-org A --tls-unit B --tls-ip "${bad}"
done
for bad in ',DagNodes' 'Dag/Nodes' '-DagNodes' 'DagNodes ' 'Dag=Nodes'; do
    check "--tls-org '${bad}' is refused" fails cert "${names}" generate --dry-run --tls-org "${bad}" --tls-unit B
done
check "--tls-node with an upper-case letter is refused" \
    fails cert "${names}" generate --dry-run --tls-org A --tls-unit B --tls-node Node-A
check "an unknown algorithm is refused" fails cert "${names}" generate --dry-run --tls-org A --tls-unit B --tls-algorithm rsa-2048
check "a root common name over 64 characters is refused" \
    fails cert "${names}" generate --dry-run --tls-org Organisation-Of-Length --tls-unit UNIT --tls-node node
check "that refusal says which parts to shorten" said 'shorten --tls-org, --tls-unit or --tls-node'
check "the refused inputs wrote nothing" absent "$(certs "${names}")"
long_name="$(printf 'a%.0s' {1..60}).localhost"
check "names, addresses and their repetitions" cert "${names}" generate --tls-org Dag --tls-unit DEV --tls-node n1 \
    --tls-host "${long_name}" --tls-host atr-eye.localhost --tls-host "${long_name}" \
    --tls-ip 127.0.0.1 --tls-ip ::1 --tls-ip 0:0:0:0:0:0:0:1 --tls-ip 2001:DB8::1
nleaf="$(certs "${names}")/${GEN}.cert" nca="$(certs "${names}")/${GEN}-ca.pem"
check "each name once, in the order given, each address once" test "$(ext_of "${nleaf}" subjectAltName)" = \
    "DNS:${long_name}, DNS:atr-eye.localhost, IP Address:127.0.0.1, IP Address:0:0:0:0:0:0:0:1, IP Address:2001:DB8:0:0:0:0:0:1;"
check "a first DNS name over 64 characters leaves the leaf the node's label" \
    test "$(name_of "${nleaf}" subject)" = "O=Dag, OU=DEV, CN=n1"
check "the root permits each name, and each address as a single address" test "$(ext_of "${nca}" nameConstraints)" = \
    "Permitted:;DNS:${long_name};DNS:atr-eye.localhost;IP:127.0.0.1/255.255.255.255;IP:0:0:0:0:0:0:0:1/FFFF:FFFF:FFFF:FFFF:FFFF:FFFF:FFFF:FFFF;IP:2001:DB8:0:0:0:0:0:1/FFFF:FFFF:FFFF:FFFF:FFFF:FFFF:FFFF:FFFF;"
check "the set with addresses holds together" set_holds "$(certs "${names}")" ""

# --- A regeneration keeps what the set had, under umask 077 ------------------------------------------------------
cp -- "${nca}" "${scratch}/names-ca.first"
MASK=077
check "--replace with a new DNS name exits 0 under umask 077" cert "${names}" generate --replace --tls-host other.localhost
check "the regeneration states the DNS names given and keeps the addresses" test "$(ext_of "${nleaf}" subjectAltName)" = \
    "DNS:other.localhost, IP Address:127.0.0.1, IP Address:0:0:0:0:0:0:0:1, IP Address:2001:DB8:0:0:0:0:0:1;"
check "the regeneration keeps the organisation, the unit and the label" \
    grep -Eqx 'O=Dag, OU=DEV, CN=Dag DEV \(n1\) ATR Web Root CA [0-9]{8}T[0-9]{6}Z' <(name_of "${nca}" subject)
check "the replaced root is the previous one" same "${scratch}/names-ca.first" "${names}/etc/atr-web/eye/ws-certs.previous/${GEN}-ca.pem"
check "--tls-no-ip empties the addresses" cert "${names}" generate --replace --tls-no-ip
MASK=022
check "the leaf then holds its DNS name alone" test "$(ext_of "${nleaf}" subjectAltName)" = "DNS:other.localhost;"
check "the modes hold under umask 077" \
    test "$(stat -c '%a' "$(certs "${names}")" "${nleaf}" "$(certs "${names}")/${GEN}.key" "${nca}" "${names}/etc/atr-web/eye/ws-certs.previous" | tr '\n' ' ')" = "755 644 600 644 700 "

check "a regeneration of the first set exits 0" cert "${root}" generate --replace
check "it keeps the names" test "$(ext_of "${leaf}" subjectAltName)" = "DNS:atr-eye.localhost;"
check "it keeps the algorithm" grep -q 'NIST CURVE: P-384' <(openssl x509 -in "${leaf}" -noout -text)
check "it keeps the organisation, the unit and the label" \
    grep -Eqx 'O=DagNodes, OU=PROD, CN=DagNodes PROD \(node-a\) ATR Web Root CA [0-9]{8}T[0-9]{6}Z' <(name_of "${ca}" subject)
check "it draws a new root" fails same "${ca}" "${scratch}/ca.first"
check "it draws a new key" fails same "${key}" "${scratch}/key.first"
prev="${root}/etc/atr-web/eye/ws-certs.previous"
check "the replaced set is the previous one, whole" \
    test "$(cat "${prev}/${GEN}.cert" "${prev}/${GEN}-ca.pem" "${prev}/${GEN}.key" | sha256sum)" = \
    "$(cat "${scratch}/leaf.first" "${scratch}/ca.first" "${scratch}/key.first" | sha256sum)"
check "the previous directory is 0700" mode_is 700 "${prev}"

# A set whose root subject the script did not write: the regeneration asks for every part.
odd="${scratch}/odd"
mkdir -p "${odd}/etc/atr-web/eye"
cert "${odd}" generate --tls-org A --tls-unit B
rm "$(certs "${odd}")/${GEN}-ca.pem"
check "a regeneration that cannot read the set back is refused" fails cert "${odd}" generate --replace --tls-org A
check "that refusal asks for every input" said '--tls-unit --tls-node --tls-host --tls-ip or --tls-no-ip --tls-algorithm'

# --- restore ------------------------------------------------------------------------------------------------------
cp -- "${leaf}" "${scratch}/leaf.second"
check "restore exits 0" cert "${root}" restore
check "restore puts the previous set back" same "${leaf}" "${scratch}/leaf.first"
check "the restored set holds together" set_holds "${dir}" ""
check "the replaced set is the previous one now" same "${prev}/${GEN}.cert" "${scratch}/leaf.second"
check "restore without a previous set is refused" fails cert "${scratch}/root-alone" restore
check "a second restore returns to the second set" cert "${root}" restore
check "the second set is in place again" same "${leaf}" "${scratch}/leaf.second"

# --- An operator's pair, and the selection ------------------------------------------------------------------------
# make_chain <dir> <base> [leaf extension...]: a root, an intermediate and a leaf for atr-eye.localhost, written as an
# operator's pair: <base>.cert (the leaf, then the intermediate), <base>.key and <base>-ca.pem.
make_chain() {
    local where="$1" base="$2" work
    shift 2
    work="$(mktemp -d)"
    openssl req -x509 -newkey ec -pkeyopt ec_paramgen_curve:P-256 -nodes -keyout "${work}/root.key" \
        -subj /CN=Operator-Root -days "${ROOT_DAYS:-30}" -addext basicConstraints=critical,CA:TRUE \
        -addext keyUsage=critical,keyCertSign -out "${work}/root.pem" 2> /dev/null
    # INT_SUBJECT gives the intermediate its issuer's name, as a CA's key rollover does; the key identifiers tell
    # the two apart.
    openssl req -new -newkey ec -pkeyopt ec_paramgen_curve:P-256 -nodes -keyout "${work}/int.key" \
        -subj "/CN=${INT_SUBJECT:-Operator-Intermediate}" 2> /dev/null \
        | openssl x509 -req -in /dev/stdin -CA "${work}/root.pem" -CAkey "${work}/root.key" -days 30 \
            -extfile <(printf '%s\n' basicConstraints=critical,CA:TRUE,pathlen:0 keyUsage=critical,keyCertSign \
                subjectKeyIdentifier=hash authorityKeyIdentifier=keyid) \
            -out "${work}/int.pem" 2> /dev/null
    openssl req -new -newkey ec -pkeyopt ec_paramgen_curve:P-256 -nodes -keyout "${where}/${base}.key" \
        -subj /CN=atr-eye.localhost 2> /dev/null \
        | openssl x509 -req -in /dev/stdin -CA "${work}/int.pem" -CAkey "${work}/int.key" -days 30 \
            -extfile <(printf '%s\n' subjectAltName=DNS:atr-eye.localhost basicConstraints=critical,CA:FALSE \
                keyUsage=critical,digitalSignature extendedKeyUsage=serverAuth authorityKeyIdentifier=keyid "$@") \
            -out "${work}/leaf.pem" 2> /dev/null
    cat "${work}/leaf.pem" "${work}/int.pem" > "${where}/${base}.cert"
    cp -- "${work}/root.pem" "${where}/${base}-ca.pem"
    cp -- "${work}/int.pem" "${where}/${base}.int"
    chmod 0600 "${where}/${base}.key"
    rm -rf -- "${work}"
}
make_chain "${dir}" 50-operator
mv "${dir}/50-operator.int" "${scratch}/operator-int.pem"
check "check selects the operator's pair, which sorts after the generated one" cert "${root}" check
check "check says the generated pair is not selected" said "${GEN}.cert is not selected: 50-operator.cert sorts after it"
check "the operator's chain verifies under its root" said 'the chain verifies under'
check "check reads the operator's intermediate" said 'the leaf, its 1 intermediate(s) and its root are valid now'
check "state reports the operator's pair" state_is "${root}" "pair 50-operator.cert"
cp -- "${dir}/50-operator.cert" "${scratch}/operator.cert"
check "a regeneration while the operator's pair is selected exits 0" cert "${root}" generate --replace
check "it says the generated set is not in use" said 'the generated set is not in use'
check "it does not tell clients to trust its root" fails said 'Clients trust'
check "it leaves the operator's files" same "${dir}/50-operator.cert" "${scratch}/operator.cert"

# Byte order: upper case sorts before lower case, and 9- after 50-; a hidden name and a link do not count.
sel="${scratch}/select"
sdir="$(certs "${sel}")"
mkdir -p "${sdir}"
for base in 0-a 50-b 9-c B-d; do
    make_chain "${sdir}" "${base}"
    rm -f "${sdir}/${base}.int"
done
check "the last complete file name in byte order is selected" state_is "${sel}" "pair B-d.cert"
make_chain "${sdir}" a-lower
rm -f "${sdir}/a-lower.int"
check "a lower-case name sorts after an upper-case one" state_is "${sel}" "pair a-lower.cert"
cp -- "${sdir}/a-lower.cert" "${sdir}/.z-hidden.cert"
ln -s a-lower.cert "${sdir}/z-link.cert"
mkdir "${sdir}/z-dir.cert"
# systemd names a file of a subdirectory after its path, old/z.cert as tls_old_z.cert, so a name with _ never counts.
cp -- "${sdir}/a-lower.cert" "${sdir}/z_old.cert"
cp -- "${sdir}/a-lower.key" "${sdir}/z_old.key"
check "a hidden name, a link, a directory and a name with _ do not count" state_is "${sel}" "pair a-lower.cert"
cert "${sel}" check || true
check "check reports the hidden file" said '.z-hidden.cert is a hidden file'
check "check reports the link" said 'z-link.cert is a symbolic link'
check "check reports the directory" said 'z-dir.cert is a directory'
check "check reports the name with _" said 'z_old.cert is a name outside'

# A link under the generated name does not count, in the prediction as in the selection.
tree="${scratch}/gen-link"
mkdir -p "$(certs "${tree}")"
make_chain "$(certs "${tree}")" 0-a
ln -s 0-a.cert "$(certs "${tree}")/${GEN}.cert"
check "state does not count a link under the generated name" state_is "${tree}" "pair 0-a.cert"
cert "${tree}" check || true
check "check selects the same pair" said "checking .*/0-a.cert"

# --- A pair that sorts before the generated one ------------------------------------------------------------------
# Replacing the generated pair takes its .cert away for a moment, and a start then would select a pair that sorts
# before it; generate --replace and restore refuse while there is one, and change nothing.
tree="${scratch}/lower"
mkdir -p "${tree}/etc/atr-web/eye"
cert "${tree}" generate --tls-org A --tls-unit B
cert "${tree}" generate --replace
sdir="$(certs "${tree}")"
make_chain "${sdir}" 0-a
check "the generated pair is selected over 0-a" state_is "${tree}" "pair ${GEN}.cert"
cp -- "${sdir}/${GEN}.cert" "${scratch}/lower-current.cert"
cp -- "${tree}/etc/atr-web/eye/ws-certs.previous/${GEN}.cert" "${scratch}/lower-previous.cert"
check "generate --replace is refused while 0-a.cert sorts before the generated pair" fails cert "${tree}" generate --replace
check "the refusal names the pair" said "0-a.cert sorts before ${GEN}.cert"
check "generate --replace --dry-run is refused too" fails cert "${tree}" generate --replace --dry-run
check "restore is refused while 0-a.cert sorts before the generated pair" fails cert "${tree}" restore
check "the restore's refusal names the pair" said "0-a.cert sorts before ${GEN}.cert"
check "the refusals leave the current set" same "${sdir}/${GEN}.cert" "${scratch}/lower-current.cert"
check "the refusals leave the previous set" same "${tree}/etc/atr-web/eye/ws-certs.previous/${GEN}.cert" "${scratch}/lower-previous.cert"
check "the refusals stage nothing" absent "${tree}/etc/atr-web/eye/ws-certs.new"
check "the refusals leave the set whole" set_holds "${sdir}" ""
mv -- "${sdir}/0-a.cert" "${sdir}/0-a.cert.off"
check "without it, generate --replace runs" cert "${tree}" generate --replace

# --- check's findings ----------------------------------------------------------------------------------------------
# finding <label> <pattern> <setup...>: in a fresh tree with one operator pair 50-x, after the setup, check fails and
# says the pattern.
finding() {
    local label="$1" pattern="$2" tree="${scratch}/finding"
    shift 2
    rm -rf -- "${tree}"
    mkdir -p "$(certs "${tree}")"
    make_chain "$(certs "${tree}")" 50-x
    X="$(certs "${tree}")/50-x"
    "$@"
    if cert "${tree}" check; then
        printf 'FAIL  %s: check passed\n' "${label}"
        failures=$((failures + 1))
    else
        check "${label}" said "${pattern}"
    fi
}
rm -rf -- "${scratch}/finding"
mkdir -p "$(certs "${scratch}/finding")"
make_chain "$(certs "${scratch}/finding")" 50-x
check "an intact operator pair with an intermediate passes" cert "${scratch}/finding" check
key_open() { chmod 0644 "${X}.key"; }
finding "a key readable by others fails" 'is 644 and owned' key_open
subdirectory() { mkdir -p "$(dirname "${X}")/old" && cp -- "${X}.cert" "${X}.key" "$(dirname "${X}")/old/"; }
finding "a subdirectory, whose files systemd passes too, fails" 'is a directory: systemd passes the files under it' subdirectory
readable_copy() { cp -- "${X}.key" "${X}.key.bak" && chmod 0644 "${X}.key.bak"; }
finding "a readable copy of a key under another name fails" 'holds a private key that other accounts can read' readable_copy
other_key() { openssl genpkey -algorithm EC -pkeyopt ec_paramgen_curve:P-256 -out "${X}.key" 2> /dev/null; chmod 0600 "${X}.key"; }
finding "a key of another certificate fails" 'the key does not belong to the leaf' other_key
no_key() { rm "${X}.key"; }
finding "a certificate without its key fails" '50-x.key is missing' no_key
key_inside() { cat "${X}.key" >> "${X}.cert"; }
finding "a private key inside the .cert fails" 'it holds certificates alone' key_inside
reversed() { cp "${X}.int" "${scratch}/int.pem"; openssl x509 -in "${X}.cert" > "${scratch}/leaf.pem"; cat "${scratch}/int.pem" "${scratch}/leaf.pem" > "${X}.cert"; }
finding "a .cert that does not start with the leaf fails" 'the key does not belong to the leaf' reversed
foreign_root() { openssl req -x509 -newkey ec -pkeyopt ec_paramgen_curve:P-256 -nodes -keyout /dev/null -subj /CN=Other -days 3 -out "${X}-ca.pem" 2> /dev/null; }
finding "a -ca.pem the chain does not end in fails" 'the chain does not verify under' foreign_root
not_issuer() { openssl req -x509 -newkey ec -pkeyopt ec_paramgen_curve:P-256 -nodes -keyout /dev/null -subj /CN=Other -days 3 -addext basicConstraints=critical,CA:TRUE -out "${scratch}/other.pem" 2> /dev/null; openssl x509 -in "${X}.cert" > "${scratch}/leaf.pem"; cat "${scratch}/leaf.pem" "${scratch}/other.pem" > "${X}.cert"; }
finding "a certificate that is not the issuer of the one before fails" 'certificate 1 of .* is not the issuer of certificate 0' not_issuer
later() { export ATR_WEB_NOW=$(($(date -u +%s) + 40 * 86400)); }
finding "an expired leaf fails" 'expired at' later
unset ATR_WEB_NOW
earlier() { export ATR_WEB_NOW=$(($(date -u +%s) - 86400)); }
finding "a leaf that is not valid yet fails" 'is valid from' earlier
unset ATR_WEB_NOW
crit() { rm "${X}.cert" "${X}.key"; make_chain "$(dirname "${X}")" 50-x '1.3.6.1.4.1.99999.1=critical,ASN1:NULL'; }
finding "an unknown critical extension fails" 'unhandled critical extension' crit
client_only() { rm "${X}.cert" "${X}.key"; make_chain "$(dirname "${X}")" 50-x extendedKeyUsage=clientAuth; }
finding "a leaf without serverAuth fails" 'lacks serverAuth' client_only
ca_leaf() { rm "${X}.cert" "${X}.key"; make_chain "$(dirname "${X}")" 50-x basicConstraints=critical,CA:TRUE; }
finding "a leaf that is a CA fails" 'the leaf is a CA certificate' ca_leaf
weak_rsa() { openssl req -x509 -newkey rsa:2048 -nodes -keyout "${X}.key" -subj /CN=atr-eye.localhost -days 3 -addext basicConstraints=critical,CA:FALSE -out "${X}.cert" 2> /dev/null; chmod 0600 "${X}.key"; rm "${X}-ca.pem"; }
finding "an RSA key of 2048 bits fails" 'RSA of 3072 bits or more' weak_rsa
repeated() { cat "${X}.int" >> "${X}.cert"; }
finding "a repeated intermediate fails" 'certificate 2 of 50-x.cert repeats certificate 1' repeated
repeated_without_root() { cat "${X}.int" >> "${X}.cert"; rm "${X}-ca.pem"; }
finding "a repeated intermediate without a -ca.pem fails" 'certificate 2 of 50-x.cert repeats certificate 1' repeated_without_root
# The same certificate wrapped at 76 columns: compared as DER, it is still the same.
rewrapped() { { printf -- '-----BEGIN CERTIFICATE-----\n'; openssl x509 -in "${X}.int" -outform DER | base64 -w 76; printf -- '-----END CERTIFICATE-----\n'; } >> "${X}.cert"; }
finding "a repeated intermediate in other PEM lines fails" 'certificate 2 of 50-x.cert repeats certificate 1' rewrapped
empty_block() { printf -- '-----BEGIN CERTIFICATE-----\n-----END CERTIFICATE-----\n' >> "${X}.cert"; }
finding "a CERTIFICATE block that does not decode fails with its position" \
    'FAIL  certificate 2 of 50-x.cert is a CERTIFICATE block that does not decode' empty_block
bad_root() { printf -- '-----BEGIN CERTIFICATE-----\nAAAA\n-----END CERTIFICATE-----\n' > "${X}-ca.pem"; }
finding "a -ca.pem block that does not decode fails" 'FAIL  50-x-ca.pem holds a CERTIFICATE block that does not decode' bad_root
# pad <file> <bytes>: blank lines, which PEM allows, up to the size.
pad() {
    local size
    size="$(stat -c '%s' "$1")"
    head -c $(($2 - size)) /dev/zero | tr '\0' '\n' >> "$1"
}
over_limit() { pad "${X}.cert" 262145; }
finding "a .cert one byte over the service's limit fails" '50-x.cert is 262145 bytes; the service reads a TLS file of 262144 bytes at most' over_limit
gen_without_root() { rm "${X}.cert" "${X}.key" "${X}-ca.pem"; cp "${scratch}/leaf.first" "$(dirname "${X}")/${GEN}.cert"; cp "${scratch}/key.first" "$(dirname "${X}")/${GEN}.key"; chmod 0600 "$(dirname "${X}")/${GEN}.key"; }
finding "the generated pair without its root fails" 'the generated pair is checked under its root' gen_without_root
soon() { export ATR_WEB_NOW=$(($(date -u +%s) + 25 * 86400)); }
rm -rf -- "${scratch}/finding"
mkdir -p "$(certs "${scratch}/finding")"
make_chain "$(certs "${scratch}/finding")" 50-x
soon
check "a leaf that expires in under 30 days passes" cert "${scratch}/finding" check
check "and is warned about" said 'warn  the chain expires in'
unset ATR_WEB_NOW
pad "$(certs "${scratch}/finding")/50-x.cert" 262144
check "a .cert of the service's limit passes" cert "${scratch}/finding" check
# Clients read the public files in place: a directory or a root others cannot read is warned about, with its mode.
# Five digits: the scratch directory is set-group-ID, which a four-digit chmod of a directory leaves set.
chmod 00700 "$(certs "${scratch}/finding")"
chmod 0600 "$(certs "${scratch}/finding")/50-x-ca.pem"
check "a private certificate directory and root pass" cert "${scratch}/finding" check
check "the directory is warned about with the mode to set" said "warn  .*/ws-certs.d is 700, so other accounts cannot read the root in place; chmod 0755"
check "the root is warned about with the mode to set" said "warn  50-x-ca.pem is 600, so other accounts cannot read it in place; chmod 0644"
check "check leaves their modes" test "$(stat -c '%a' "$(certs "${scratch}/finding")" "$(certs "${scratch}/finding")/50-x-ca.pem" | tr '\n' ' ')" = "700 600 "

# --- A publication stopped after each step, then the next run -------------------------------------------------------
# stopped <tree> <step> <command...>: the command stops after the step, as a run killed there would.
# The stop is status 97 with the step named, not any failure.
stopped() {
    local tree="$1" step="$2" status=0
    shift 2
    ATR_WEB_CERT_STOP_AFTER="${step}" bash "${SCRIPT}" "$1" --root "${tree}" "${@:2}" > "${scratch}/out" 2>&1 || status=$?
    [[ "${status}" == 97 ]] && grep -q -- "stopped after ${step}, as the test asked" "${scratch}/out"
}
for step in staging staged replaced-cert replaced new-key new-root published previous-removed previous-kept; do
    tree="${scratch}/stop-${step}"
    mkdir -p "${tree}/etc/atr-web/eye"
    cert "${tree}" generate --tls-org DagNodes --tls-unit PROD --tls-node n
    sdir="$(certs "${tree}")"
    cp -- "${sdir}/${GEN}.cert" "${scratch}/a.cert"
    cert "${tree}" generate --replace
    cp -- "${sdir}/${GEN}.cert" "${scratch}/b.cert"
    cp -- "${tree}/etc/atr-web/eye/ws-certs.previous/${GEN}.cert" "${scratch}/a-previous.cert"
    check "a regeneration stops after ${step}" stopped "${tree}" "${step}" generate --replace
    check "after ${step}, no leaf is beside another generation's root" set_holds "${sdir}" ""
    if [[ "${step}" == replaced-cert ]]; then
        # The .cert selects the pair, so it is the first file of the replaced set to leave.
        check "after ${step}, only the .cert has left" \
            test -e "${sdir}/${GEN}.key" -a -e "${sdir}/${GEN}-ca.pem" -a ! -e "${sdir}/${GEN}.cert"
    fi
    check "after ${step}, state names what the next run makes of it" state_is "${tree}" "pair ${GEN}.cert"
    check "after ${step}, the next run exits 0" cert "${tree}" check
    check "after ${step}, the set holds together" set_holds "${sdir}" ""
    check "after ${step}, nothing is staged" absent "${tree}/etc/atr-web/eye/ws-certs.new"
    if [[ "${step}" == staging ]]; then
        check "a set stopped while written is dropped, and the current one stays" same "${sdir}/${GEN}.cert" "${scratch}/b.cert"
        check "the previous set is untouched" same "${tree}/etc/atr-web/eye/ws-certs.previous/${GEN}.cert" "${scratch}/a-previous.cert"
    else
        check "a staged set from ${step} is published" fails same "${sdir}/${GEN}.cert" "${scratch}/b.cert"
        check "the set it replaced is the previous one" same "${tree}/etc/atr-web/eye/ws-certs.previous/${GEN}.cert" "${scratch}/b.cert"
    fi
done

# A staged set that no longer checks out is undone: the replaced set comes back, and the older previous set stays.
for step in replaced new-key; do
    tree="${scratch}/undo-${step}"
    mkdir -p "${tree}/etc/atr-web/eye"
    cert "${tree}" generate --tls-org DagNodes --tls-unit PROD --tls-node n
    cert "${tree}" generate --replace
    sdir="$(certs "${tree}")"
    cp -- "${sdir}/${GEN}.cert" "${scratch}/b.cert"
    cp -- "${tree}/etc/atr-web/eye/ws-certs.previous/${GEN}.cert" "${scratch}/a.cert"
    check "a regeneration stops after ${step}" stopped "${tree}" "${step}" generate --replace
    # Another generation's leaf in place of the staged one: the staged set no longer holds together.
    cp -- "${scratch}/leaf.first" "${tree}/etc/atr-web/eye/ws-certs.new/${GEN}.cert"
    check "after ${step} with a broken staged set, state reports the replaced pair" \
        state_is "${tree}" "pair ${GEN}.cert"
    check "after ${step} with a broken staged set, the next run exits 0" cert "${tree}" check
    check "it says it removed the staged set" said 'putting back the set it replaced'
    check "the replaced set is back" same "${sdir}/${GEN}.cert" "${scratch}/b.cert"
    check "the back set holds together" set_holds "${sdir}" ""
    check "the older previous set stays" same "${tree}/etc/atr-web/eye/ws-certs.previous/${GEN}.cert" "${scratch}/a.cert"
done

# A first generation stopped: before the set is complete it is dropped and the directory stays absent; once it is
# staged, the next run publishes it.
tree="${scratch}/first-staging"
mkdir -p "${tree}/etc/atr-web/eye"
check "a first generation stops while it writes" stopped "${tree}" staging generate --tls-org A --tls-unit B
check "a first generation stopped while written leaves state absent" state_is "${tree}" absent
check "the next generation runs without them" cert "${tree}" generate --tls-node n
check "and carries nothing over from the stopped one" \
    grep -Eqx 'O=DagNodes, OU=WEB, CN=DagNodes WEB \(n\) ATR Web Root CA [0-9]{8}T[0-9]{6}Z' \
    <(name_of "$(certs "${tree}")/${GEN}-ca.pem" subject)
tree="${scratch}/first-staged"
mkdir -p "${tree}/etc/atr-web/eye"
check "a first generation stops once staged" stopped "${tree}" staged generate --tls-org A --tls-unit B
check "a first generation stopped once staged reports its pair" state_is "${tree}" "pair ${GEN}.cert"
check "the next run publishes it" cert "${tree}" check
check "the published first set holds together" set_holds "$(certs "${tree}")" ""
check "the published first directory is 0755" mode_is 755 "$(certs "${tree}")"

# A first generation undone keeps its directory while another entry is there, a name that starts like the generated
# set's included; the prediction says so before the undo, and the state after it agrees.
tree="${scratch}/first-undo-other"
mkdir -p "${tree}/etc/atr-web/eye"
check "a first generation stops after its key" stopped "${tree}" new-key generate --tls-org A --tls-unit B
make_chain "$(certs "${tree}")" "${GEN}-old"
export ATR_WEB_NOW=$(($(date -u +%s) + 400 * 86400))
check "the expired first set is to be undone" pending_is "${tree}" undo
check "state predicts the pair that stays" state_is "${tree}" "pair ${GEN}-old.cert"
cert "${tree}" check || true
check "the undo ran" said 'putting back the set it replaced'
check "after the undo, state reads the pair it predicted" state_is "${tree}" "pair ${GEN}-old.cert"
check "the undo left the other pair" test -e "$(certs "${tree}")/${GEN}-old.cert"
unset ATR_WEB_NOW

tree="${scratch}/stop-restore"
mkdir -p "${tree}/etc/atr-web/eye"
cert "${tree}" generate --tls-org A --tls-unit B
cp -- "$(certs "${tree}")/${GEN}.cert" "${scratch}/a.cert"
cert "${tree}" generate --replace
check "a restore stops once staged" stopped "${tree}" restore-staged restore
check "no leaf is beside another generation's root" set_holds "$(certs "${tree}")" ""
check "the next run finishes the restore" cert "${tree}" check
check "the restored set is in place" same "$(certs "${tree}")/${GEN}.cert" "${scratch}/a.cert"

# --- The empty and partial directories -----------------------------------------------------------------------------
tree="${scratch}/partial"
mkdir -p "$(certs "${tree}")"
check "state reports an empty directory" state_is "${tree}" none
cp -- "${scratch}/key.first" "$(certs "${tree}")/${GEN}.key"
check "state reports a generated key without its certificate" state_is "${tree}" partial
check "generate does not replace files it did not leave complete" fails cert "${tree}" generate --tls-org A --tls-unit B
check "that refusal says what to move" said 'move them out of the directory'

# --- The lock --------------------------------------------------------------------------------------------------------
# File descriptor 8 is the tree's root directory, opened to hold its lock and never read.
tree="${scratch}/lock"
mkdir -p "${tree}/etc/atr-web/eye"
# The inner scripts are single-quoted on purpose: their "$0" and "$1" are the arguments that follow them.
# shellcheck disable=SC2094,SC2016
check "a run beside a holder of the lock is refused" fails bash -c \
    'flock -n 8 && bash "$0" generate --root "$1" --tls-org A --tls-unit B' "${SCRIPT}" "${tree}" 8< "${tree}"
check "the refused run wrote nothing" absent "$(certs "${tree}")"
# shellcheck disable=SC2094,SC2016
check "a run handed the holder's descriptor runs" bash -c \
    'flock -n 8 && bash "$0" generate --root "$1" --lock-fd 8 --tls-org A --tls-unit B > /dev/null' "${SCRIPT}" "${tree}" 8< "${tree}"
check "--lock-fd naming a closed descriptor is refused" fails cert "${tree}" check --lock-fd 7

# --- ML-DSA ----------------------------------------------------------------------------------------------------------
for algorithm in ml-dsa-65 ml-dsa-87; do
    upper="${algorithm^^}"
    if ! openssl list -signature-algorithms 2> /dev/null | grep -q -- "${upper}"; then
        skip "${algorithm}: this openssl does not sign with it"
        continue
    fi
    tree="${scratch}/${algorithm}"
    mkdir -p "${tree}/etc/atr-web/eye"
    check "${algorithm}: generate exits 0" cert "${tree}" generate --tls-org DagNodes --tls-unit PROD --tls-node node-a \
        --tls-algorithm "${algorithm}" --tls-ip 127.0.0.1
    mdir="$(certs "${tree}")"
    check "${algorithm}: the root and the leaf use it" \
        test "$(openssl x509 -in "${mdir}/${GEN}.cert" -noout -text | grep -c -E "(Public Key|Signature) Algorithm: ${upper}")" = 3
    check "${algorithm}: the root's subject" grep -Eqx \
        'O=DagNodes, OU=PROD, CN=DagNodes PROD \(node-a\) ATR Web Root CA [0-9]{8}T[0-9]{6}Z' <(name_of "${mdir}/${GEN}-ca.pem" subject)
    check "${algorithm}: the root's constraints" test "$(ext_of "${mdir}/${GEN}-ca.pem" nameConstraints)" = \
        "Permitted:;DNS:atr-eye.localhost;IP:127.0.0.1/255.255.255.255;"
    check "${algorithm}: the set holds together" set_holds "${mdir}" ""
    check "${algorithm}: check passes" cert "${tree}" check
    check "${algorithm}: a regeneration keeps the algorithm" cert "${tree}" generate --replace
    check "${algorithm}: it is the same algorithm after the regeneration" \
        grep -q "Public Key Algorithm: ${upper}" <(openssl x509 -in "${mdir}/${GEN}.cert" -noout -text)
done

# --- A development credentials directory -------------------------------------------------------------------------
creds="${scratch}/credentials"
mkdir -m 0700 "${creds}"
printf 'dev 0a1b2c3d %064d\n' 0 > "${creds}/api-keys"
head -c 32 /dev/urandom > "${creds}/session-key"
cp -- "${creds}/api-keys" "${scratch}/api-keys.dev"
dev() { bash "${SCRIPT}" "$1" --credentials "${creds}" "${@:2}" > "${scratch}/out" 2>&1; }
check "--credentials needs an absolute directory" fails bash "${SCRIPT}" check --credentials credentials
check "generate --credentials exits 0" dev generate --tls-org Dev --tls-unit DEV --tls-host atr-eye-dev.localhost
check "the set carries systemd's prefix" \
    test -e "${creds}/tls_${GEN}.cert" -a -e "${creds}/tls_${GEN}.key" -a -e "${creds}/tls_${GEN}-ca.pem"
check "the set holds together" set_holds "${creds}" tls_
check "the development key is 0600" mode_is 600 "${creds}/tls_${GEN}.key"
check "the development leaf names atr-eye-dev.localhost" test "$(ext_of "${creds}/tls_${GEN}.cert" subjectAltName)" = "DNS:atr-eye-dev.localhost;"
check "the other credentials are untouched" same "${creds}/api-keys" "${scratch}/api-keys.dev"
check "check --credentials passes" dev check
check "a private credentials directory is not warned about" fails said 'cannot read'
check "it prints the development address" said 'openssl s_client -connect 127.0.0.1:38610 -servername atr-eye-dev.localhost'
check "a second generate --credentials is refused" fails dev generate --tls-org Dev --tls-unit DEV
check "generate --credentials --replace exits 0" dev generate --replace
check "the replaced development set is kept beside the directory" test -e "${creds}/ws-certs.previous/${GEN}.cert"
check "nothing is staged in the credentials directory" absent "${creds}/ws-certs.new"

# --- A command repeated after a stop makes one change ---------------------------------------------------------------
tree="${scratch}/repeat-generate"
mkdir -p "${tree}/etc/atr-web/eye"
cert "${tree}" generate --tls-org A --tls-unit B
cp -- "$(certs "${tree}")/${GEN}.cert" "${scratch}/a.cert"
check "a regeneration stops once staged" stopped "${tree}" staged generate --replace
cp -- "${tree}/etc/atr-web/eye/ws-certs.new/${GEN}.cert" "${scratch}/b.cert"
check "generate --replace again exits 0" cert "${tree}" generate --replace
check "it says it makes no further change" said 'generate makes no further change in this run'
check "the stopped set is in use, and no third one" same "$(certs "${tree}")/${GEN}.cert" "${scratch}/b.cert"
check "the first set is the previous one" same "${tree}/etc/atr-web/eye/ws-certs.previous/${GEN}.cert" "${scratch}/a.cert"

tree="${scratch}/repeat-restore"
mkdir -p "${tree}/etc/atr-web/eye"
cert "${tree}" generate --tls-org A --tls-unit B
cp -- "$(certs "${tree}")/${GEN}.cert" "${scratch}/a.cert"
cert "${tree}" generate --replace
cp -- "$(certs "${tree}")/${GEN}.cert" "${scratch}/b.cert"
check "a restore stops once staged" stopped "${tree}" restore-staged restore
check "restore again exits 0" cert "${tree}" restore
check "it says it makes no further change" said 'restore makes no further change in this run'
check "the restored set stays in use" same "$(certs "${tree}")/${GEN}.cert" "${scratch}/a.cert"
check "the set it replaced is the previous one" same "${tree}/etc/atr-web/eye/ws-certs.previous/${GEN}.cert" "${scratch}/b.cert"

# --- One explanation of a stopped publication ----------------------------------------------------------------------
tree="${scratch}/explain"
mkdir -p "${tree}/etc/atr-web/eye"
cert "${tree}" generate --tls-org A --tls-unit B
cert "${tree}" generate --replace
check "a regeneration stops after new-key" stopped "${tree}" new-key generate --replace
cp -- "${tree}/etc/atr-web/eye/ws-certs.new/${GEN}.cert" "${scratch}/c.cert"
check "state names the pair the next run publishes" state_is "${tree}" "pair ${GEN}.cert"
check "and that the publication is pending" pending_is "${tree}" complete
check "--dry-run agrees, and does not refuse the files in between" cert "${tree}" generate --replace --dry-run
check "it says the next run finishes the publication" said 'the next run finishes it and generates no other set'
check "check finishes it" cert "${tree}" check
check "the stopped set is in use" same "$(certs "${tree}")/${GEN}.cert" "${scratch}/c.cert"

# --- A staged leaf that goes missing, and a stop during an undo ------------------------------------------------------
tree="${scratch}/missing-leaf"
mkdir -p "${tree}/etc/atr-web/eye"
cert "${tree}" generate --tls-org A --tls-unit B
cp -- "$(certs "${tree}")/${GEN}.cert" "${scratch}/a.cert"
cert "${tree}" generate --replace
cp -- "$(certs "${tree}")/${GEN}.cert" "${scratch}/b.cert"
check "a regeneration stops once the current set is retired" stopped "${tree}" replaced generate --replace
rm -- "${tree}/etc/atr-web/eye/ws-certs.new/${GEN}.cert"
check "state predicts the retired set back" state_is "${tree}" "pair ${GEN}.cert"
check "and an undo" pending_is "${tree}" undo
check "the next run exits 0" cert "${tree}" check
check "the retired set is in use again" same "$(certs "${tree}")/${GEN}.cert" "${scratch}/b.cert"
check "it holds together" set_holds "$(certs "${tree}")" ""
check "the older previous set stays" same "${tree}/etc/atr-web/eye/ws-certs.previous/${GEN}.cert" "${scratch}/a.cert"

for step in rollback-returned rollback-displaced; do
    tree="${scratch}/${step}"
    mkdir -p "${tree}/etc/atr-web/eye"
    cert "${tree}" generate --tls-org A --tls-unit B
    cert "${tree}" generate --replace
    cp -- "$(certs "${tree}")/${GEN}.cert" "${scratch}/b.cert"
    check "a regeneration stops after new-key, for ${step}" stopped "${tree}" new-key generate --replace
    cp -- "${scratch}/leaf.first" "${tree}/etc/atr-web/eye/ws-certs.new/${GEN}.cert"
    check "the undo of a broken staged set stops after ${step}" stopped "${tree}" "${step}" check
    check "after ${step}, no leaf is beside another generation's root" set_holds "$(certs "${tree}")" ""
    check "after ${step}, the next run exits 0" cert "${tree}" check
    check "after ${step}, the replaced set is back" same "$(certs "${tree}")/${GEN}.cert" "${scratch}/b.cert"
    check "after ${step}, it holds together" set_holds "$(certs "${tree}")" ""
done

tree="${scratch}/first-undo"
mkdir -p "${tree}/etc/atr-web/eye"
check "a first generation stops after new-key" stopped "${tree}" new-key generate --tls-org A --tls-unit B
cp -- "${scratch}/leaf.first" "${tree}/etc/atr-web/eye/ws-certs.new/${GEN}.cert"
check "state predicts no directory once the broken first set is undone" state_is "${tree}" absent
check "check after the undo finds no certificate directory" fails cert "${tree}" check
check "the directory the publication created is gone" absent "$(certs "${tree}")"
check "nothing is staged" absent "${tree}/etc/atr-web/eye/ws-certs.new"

check "--dry-run runs where /etc/atr-web/eye does not exist" cert "${scratch}/no-parent" generate --dry-run --tls-org A --tls-unit B
check "the dry run created nothing" absent "${scratch}/no-parent"

# --- Dates and the time in a root's name -----------------------------------------------------------------------------
tree="${scratch}/dates"
mkdir -p "${tree}/etc/atr-web/eye"
cert "${tree}" generate --tls-org A --tls-unit B
cert "${tree}" generate --replace
cp -- "$(certs "${tree}")/${GEN}.cert" "${scratch}/b.cert"
cp -- "${tree}/etc/atr-web/eye/ws-certs.previous/${GEN}.cert" "${scratch}/a.cert"
stamp_of() { name_of "$1" subject | grep -Eo '[0-9]{8}T[0-9]{6}Z$'; }
check "two generations within a second carry different times" \
    test "$(stamp_of "$(certs "${tree}")/${GEN}-ca.pem")" != "$(stamp_of "${tree}/etc/atr-web/eye/ws-certs.previous/${GEN}-ca.pem")"
check "restore of a set that is not valid now is refused" \
    fails env ATR_WEB_NOW=$(($(date -u +%s) + 400 * 86400)) bash "${SCRIPT}" restore --root "${tree}"
check "that refusal left the set in use" same "$(certs "${tree}")/${GEN}.cert" "${scratch}/b.cert"
check "and the previous one" same "${tree}/etc/atr-web/eye/ws-certs.previous/${GEN}.cert" "${scratch}/a.cert"
short_root() {
    rm "${X}.cert" "${X}.key" "${X}-ca.pem"
    ROOT_DAYS=10 make_chain "$(dirname "${X}")" 50-x
    export ATR_WEB_NOW=$(($(date -u +%s) + 15 * 86400))
}
finding "a root that has expired fails, though the leaf is in its dates" 'the root 50-x-ca.pem expired at' short_root
unset ATR_WEB_NOW
other_trust() {
    mkdir -p "${scratch}/trust"
    cp -- "${X}-ca.pem" "${scratch}/trust/operator-root.pem"
    openssl rehash "${scratch}/trust" 2> /dev/null
    export SSL_CERT_DIR="${scratch}/trust"
    openssl req -x509 -newkey ec -pkeyopt ec_paramgen_curve:P-256 -nodes -keyout /dev/null -subj /CN=Unrelated -days 3 \
        -addext basicConstraints=critical,CA:TRUE -out "${X}-ca.pem" 2> /dev/null
}
finding "a -ca.pem that is not the chain's root fails while the default store holds that root" \
    'the chain does not verify under' other_trust
unset SSL_CERT_DIR

# --- Every stored file, links, and names a shell reads -----------------------------------------------------------
unselected_open_key() {
    make_chain "$(dirname "${X}")" 10-y
    chmod 0644 "$(dirname "${X}")/10-y.key"
}
finding "a key of a pair that is not selected, readable by others, fails" '10-y.key is 644' unselected_open_key
linked_key() {
    mv -- "${X}.key" "${X}.key.real"
    ln -s 50-x.key.real "${X}.key"
}
finding "a key that is a symbolic link is not read" '50-x.key is missing or not a regular file' linked_key
odd_tmp="${scratch}/tmp dir's"
mkdir -p "${odd_tmp}"
check_in_odd_tmp() { env TMPDIR="${odd_tmp}" bash "${SCRIPT}" check --root "${root}" > "${scratch}/out" 2>&1; }
check "check runs under a temporary directory whose name holds a space and an apostrophe" check_in_odd_tmp
check "and leaves that directory empty" test -z "$(ls -A "${odd_tmp}")"
spaced="${scratch}/dev creds"
mkdir -m 0700 "${spaced}"
bash "${SCRIPT}" generate --credentials "${spaced}" --tls-org Dev --tls-unit DEV --tls-host atr-eye-dev.localhost > /dev/null
bash "${SCRIPT}" check --credentials "${spaced}" > "${scratch}/out" 2>&1 || true
check "the printed command quotes the root's path for the shell" \
    said_exactly "-CAfile $(printf '%q' "${spaced}/tls_${GEN}-ca.pem") -tls1_3 -brief"

# --- The root's key stays in its subshell ----------------------------------------------------------------------------
# openssl is replaced by an exported function. genpkey without -out prints a marker where the root's key would be;
# req and x509 record their environment, and whether the marker reached them through the descriptor of -key or
# -CAkey. The marker is not a key, so a trace shows where a key would go without tracing one.
stand_in="${scratch}/stand-in"
mkdir -p "${stand_in}"
printf 'ATR-TEST-MARKER-%s-NOT-A-KEY\n' "$$" > "${stand_in}/marker"
openssl_stand_in() {
    local previous="" argument key_file="" out_file=""
    for argument in "$@"; do
        case "${previous}" in
            -key | -CAkey) key_file="${argument}" ;;
            -out) out_file="${argument}" ;;
        esac
        previous="${argument}"
    done
    if [[ "$1" == req && " $* " == *" -help "* ]]; then
        printf ' -not_before\n'
        return 0
    fi
    if [[ "$1" == genpkey && -z "${out_file}" ]]; then
        cat -- "${STAND_IN}/marker"
        return 0
    fi
    if [[ "${key_file}" == /dev/fd/* ]]; then
        # Only outcomes are kept: whether the marker, or a variable of the key's name, is in the environment openssl
        # would receive, and whether the marker arrived through the descriptor.
        local environment
        environment="$(env)"
        if grep -qF -- "$(cat -- "${STAND_IN}/marker")" <<< "${environment}"; then
            : > "${STAND_IN}/marker-in-environment-$1"
        fi
        if grep -q '^ca_signing_key_pem=' <<< "${environment}"; then
            : > "${STAND_IN}/key-variable-exported-$1"
        fi
        if [[ "$(cat -- "${key_file}")" == "$(cat -- "${STAND_IN}/marker")" ]]; then
            : > "${STAND_IN}/received-$1"
        fi
        if [[ "${STAND_IN_FAIL:-}" == "$1" ]]; then
            printf 'stand-in: %s failed\n' "$1" >&2
            return 1
        fi
    fi
    if [[ -n "${out_file}" ]]; then
        printf 'not a certificate\n' > "${out_file}"
    elif [[ "$1" == req ]]; then
        printf 'not a request\n'
    fi
}
# with_stand_in <command...>: the command with openssl replaced; its output goes to ${stand_in}/out.
with_stand_in() (
    rm -f -- "${stand_in}"/marker-in-environment-* "${stand_in}"/key-variable-exported-* "${stand_in}"/received-*
    # The script calls it, as openssl, through the exported function.
    # shellcheck disable=SC2317
    openssl() { openssl_stand_in "$@"; }
    export -f openssl openssl_stand_in
    export STAND_IN="${stand_in}"
    "$@" > "${stand_in}/out" 2>&1
)
escaped() {
    local file
    for file in "${stand_in}"/marker-in-environment-*; do
        if [[ -e "${file}" ]]; then
            return 0
        fi
    done
    grep -qF -- "$(cat -- "${stand_in}/marker")" "${stand_in}/out"
}
# received: the marker reached openssl through the descriptor when it signed the root and when it signed the leaf,
# so a run that saw no marker escape did reach the signing.
received() { [[ -e "${stand_in}/received-req" && -e "${stand_in}/received-x509" ]]; }
tree="${scratch}/stand-in-tree"
mkdir -p "${tree}/etc/atr-web/eye"
generation=(generate --root "${tree}" --tls-org A --tls-unit B)
with_stand_in bash -x "${SCRIPT}" "${generation[@]}" || true
check "under bash -x, openssl received the marker for the root and the leaf" received
check "a trace of the script (bash -x) does not hold the root's key" fails escaped
with_stand_in bash -a "${SCRIPT}" "${generation[@]}" || true
check "under bash -a, openssl received the marker for the root and the leaf" received
check "automatic export (bash -a) does not put the root's key in openssl's environment" fails escaped
with_stand_in env ca_signing_key_pem=inherited bash "${SCRIPT}" "${generation[@]}" || true
check "with a variable of the key's name inherited, openssl received the marker for both" received
check "that variable does not carry the key to openssl" fails escaped
check "nor does it reach openssl at all" absent "${stand_in}/key-variable-exported-req"
for step in req x509; do
    check "a ${step} that fails stops the generation" fails with_stand_in env STAND_IN_FAIL="${step}" bash "${SCRIPT}" "${generation[@]}"
    check "openssl received the marker before ${step} failed" test -e "${stand_in}/received-${step}"
    check "that failure names the certificate" grep -q "could not issue the $(if [[ "${step}" == req ]]; then printf root; else printf leaf; fi)" "${stand_in}/out"
    check "that failure's output does not hold the root's key" fails escaped
    check "that failure left nothing staged" absent "${tree}/etc/atr-web/eye/ws-certs.new"
done
check "the stand-in runs left no certificate directory" absent "$(certs "${tree}")"

# --- A pending set is published only when it is usable at the run's time ---------------------------------------------
tree="${scratch}/expired-restore"
mkdir -p "${tree}/etc/atr-web/eye"
cert "${tree}" generate --tls-org A --tls-unit B
cp -- "$(certs "${tree}")/${GEN}.cert" "${scratch}/a.cert"
cert "${tree}" generate --replace
cp -- "$(certs "${tree}")/${GEN}.cert" "${scratch}/b.cert"
# At the earlier set's notAfter that set has expired, and the later one still runs: it was generated at least
# a second later.
after_a="$(date -u -d "$(openssl x509 -in "${scratch}/a.cert" -noout -enddate | cut -d= -f2)" +%s)"
check "a restore stops once staged, while the previous set is valid" stopped "${tree}" restore-staged restore
export ATR_WEB_NOW="${after_a}"
check "once the restored set has expired, state predicts the set in use" state_is "${tree}" "pair ${GEN}.cert"
check "and its withdrawal" pending_is "${tree}" withdraw
check "restore again is refused" fails cert "${tree}" restore
check "it says it withdrew the expired set" said 'withdrawing it, and the set in use stays'
check "the newer set is still in use" same "$(certs "${tree}")/${GEN}.cert" "${scratch}/b.cert"
check "the set the restore took is back in ws-certs.previous" \
    same "${tree}/etc/atr-web/eye/ws-certs.previous/${GEN}.cert" "${scratch}/a.cert"
check "nothing is staged" absent "${tree}/etc/atr-web/eye/ws-certs.new"
check "check passes on the set in use at that time" cert "${tree}" check
unset ATR_WEB_NOW
check "a second restore stops once staged" stopped "${tree}" restore-staged restore
export ATR_WEB_NOW="${after_a}"
check "check at the later time withdraws the expired set and passes" cert "${tree}" check
check "the newer set is in use" same "$(certs "${tree}")/${GEN}.cert" "${scratch}/b.cert"
check "the previous set is back again" same "${tree}/etc/atr-web/eye/ws-certs.previous/${GEN}.cert" "${scratch}/a.cert"
unset ATR_WEB_NOW

tree="${scratch}/clock-back"
mkdir -p "${tree}/etc/atr-web/eye"
cert "${tree}" generate --tls-org A --tls-unit B
cp -- "$(certs "${tree}")/${GEN}.cert" "${scratch}/a.cert"
check "a regeneration stops once staged, before a clock is set back" stopped "${tree}" staged generate --replace
before_b=$(($(date -u -d "$(openssl x509 -in "${tree}/etc/atr-web/eye/ws-certs.new/${GEN}.cert" -noout -startdate | cut -d= -f2)" +%s) - 60))
export ATR_WEB_NOW="${before_b}"
check "with the clock before the staged set's start, generate --replace is refused" fails cert "${tree}" generate --replace
check "it says it withdrew the staged set" said 'withdrawing it, and the set in use stays'
unset ATR_WEB_NOW
check "the set in use is unchanged" same "$(certs "${tree}")/${GEN}.cert" "${scratch}/a.cert"
check "no previous set was made" absent "${tree}/etc/atr-web/eye/ws-certs.previous"
check "nothing is staged" absent "${tree}/etc/atr-web/eye/ws-certs.new"

# --- A checked set that is damaged is withdrawn, and no other is generated in its run --------------------------------
tree="${scratch}/damaged-staged"
mkdir -p "${tree}/etc/atr-web/eye"
cert "${tree}" generate --tls-org A --tls-unit B
cp -- "$(certs "${tree}")/${GEN}.cert" "${scratch}/a.cert"
check "a regeneration stops once staged" stopped "${tree}" staged generate --replace
rm -- "${tree}/etc/atr-web/eye/ws-certs.new/${GEN}.cert"
check "state predicts the set in use" state_is "${tree}" "pair ${GEN}.cert"
check "and a withdrawal, not a discard" pending_is "${tree}" withdraw
check "generate --replace again is refused" fails cert "${tree}" generate --replace
check "the set in use is unchanged" same "$(certs "${tree}")/${GEN}.cert" "${scratch}/a.cert"
check "no previous set was made" absent "${tree}/etc/atr-web/eye/ws-certs.previous"
check "the next generate --replace generates" cert "${tree}" generate --replace
check "and replaces the set in use" fails same "$(certs "${tree}")/${GEN}.cert" "${scratch}/a.cert"

tree="${scratch}/damaged-restore"
mkdir -p "${tree}/etc/atr-web/eye"
cert "${tree}" generate --tls-org A --tls-unit B
cert "${tree}" generate --replace
cp -- "$(certs "${tree}")/${GEN}.cert" "${scratch}/b.cert"
cp -- "${tree}/etc/atr-web/eye/ws-certs.previous/${GEN}.key" "${scratch}/a.key"
check "a restore stops once staged" stopped "${tree}" restore-staged restore
rm -- "${tree}/etc/atr-web/eye/ws-certs.new/${GEN}.cert"
check "restore again is refused" fails cert "${tree}" restore
check "the set in use is unchanged" same "$(certs "${tree}")/${GEN}.cert" "${scratch}/b.cert"
check "what the restore took goes back to ws-certs.previous" \
    same "${tree}/etc/atr-web/eye/ws-certs.previous/${GEN}.key" "${scratch}/a.key"
check "nothing is staged" absent "${tree}/etc/atr-web/eye/ws-certs.new"

# --- The committing phase needs the set it published ------------------------------------------------------------------
for step in previous-removed previous-kept; do
    tree="${scratch}/commit-${step}"
    mkdir -p "${tree}/etc/atr-web/eye"
    cert "${tree}" generate --tls-org A --tls-unit B
    cert "${tree}" generate --replace
    check "a regeneration stops after ${step}" stopped "${tree}" "${step}" generate --replace
    rm -- "$(certs "${tree}")/${GEN}.cert"
    check "after ${step} without the published leaf, state does not predict a pair" fails bash "${SCRIPT}" state --root "${tree}"
    check "after ${step}, --dry-run agrees" fails cert "${tree}" generate --replace --dry-run
    check "after ${step}, the next run stops" fails cert "${tree}" check
    check "after ${step}, it says why" said 'the committing phase finds no intact generated set'
    check "after ${step}, it keeps ws-certs.new" test -d "${tree}/etc/atr-web/eye/ws-certs.new"
done

# --- What a restore publishes takes the generated set's modes ---------------------------------------------------------
tree="${scratch}/previous-mode"
mkdir -p "${tree}/etc/atr-web/eye"
cert "${tree}" generate --tls-org A --tls-unit B
cert "${tree}" generate --replace
chmod 0644 "${tree}/etc/atr-web/eye/ws-certs.previous/${GEN}.key"
check "restore of a set whose key became readable to others exits 0" cert "${tree}" restore
check "the restored key is 0600 in the certificate directory" mode_is 600 "$(certs "${tree}")/${GEN}.key"
root_in_cert() { cat "${X}-ca.pem" >> "${X}.cert"; }
finding "the pair's root after the intermediates of a .cert fails" 'is 50-x-ca.pem; a .cert holds the leaf' root_in_cert
root_without_ca() {
    cat "${X}-ca.pem" >> "${X}.cert"
    rm -- "${X}-ca.pem"
}
finding "a root after the intermediates fails without a -ca.pem too" 'is a root, signed by its own key' root_without_ca
rm -rf -- "${scratch}/finding"
mkdir -p "$(certs "${scratch}/finding")"
INT_SUBJECT=Operator-Root make_chain "$(certs "${scratch}/finding")" 50-x
check "an intermediate with its issuer's name, as a CA's key rollover issues, passes" cert "${scratch}/finding" check
rollover_then_root() {
    rm -- "${X}.cert" "${X}.key" "${X}-ca.pem"
    INT_SUBJECT=Operator-Root make_chain "$(dirname "${X}")" 50-x
    cat "${X}-ca.pem" >> "${X}.cert"
}
finding "the root after such an intermediate fails" 'is 50-x-ca.pem; a .cert holds the leaf' rollover_then_root

# --- A restore whose published set ends before the run that finishes it -----------------------------------------------
for step in previous-removed previous-kept; do
    tree="${scratch}/late-restore-${step}"
    mkdir -p "${tree}/etc/atr-web/eye"
    cert "${tree}" generate --tls-org A --tls-unit B
    cp -- "$(certs "${tree}")/${GEN}.cert" "${scratch}/a.cert"
    cert "${tree}" generate --replace
    cp -- "$(certs "${tree}")/${GEN}.cert" "${scratch}/b.cert"
    a_end="$(date -u -d "$(openssl x509 -in "${scratch}/a.cert" -noout -enddate | cut -d= -f2)" +%s)"
    check "a restore stops after ${step}" stopped "${tree}" "${step}" restore
    export ATR_WEB_NOW="${a_end}"
    check "after ${step} and the restored set's end, state names the pair in place" state_is "${tree}" "pair ${GEN}.cert"
    check "after ${step}, state says the finished publication is not usable" pending_is "${tree}" complete-unusable
    check "after ${step}, restore again fails" fails cert "${tree}" restore
    check "after ${step}, it says the publication finished and its set is not valid" \
        said 'the stopped publication is finished, but the set it published is not valid at'
    check "after ${step}, it names the previous set as valid" said 'restore returns to the previous set, which is valid then'
    check "after ${step}, the restored set is in place" same "$(certs "${tree}")/${GEN}.cert" "${scratch}/a.cert"
    check "after ${step}, the set it replaced is the previous one" \
        same "${tree}/etc/atr-web/eye/ws-certs.previous/${GEN}.cert" "${scratch}/b.cert"
    check "after ${step}, nothing is staged" absent "${tree}/etc/atr-web/eye/ws-certs.new"
    check "after ${step}, an explicit restore returns to the valid set" cert "${tree}" restore
    check "after ${step}, that set is in use" same "$(certs "${tree}")/${GEN}.cert" "${scratch}/b.cert"
    check "after ${step}, check passes" cert "${tree}" check
    unset ATR_WEB_NOW
done

# --- A kept root -----------------------------------------------------------------------------------------------------
# typed <input> <args...>: the script on a terminal that script(1) opens, into which <input> is typed ahead; the
# script's own output goes to ${scratch}/out, apart from the terminal, which echoes what was typed before the prompt.
typed() {
    local input="$1" command
    shift
    command="$(printf '%q ' bash "${SCRIPT}" "$1" --root "${tree}" "${@:2}")"
    printf '%s' "${input}" | script -qec "${command} > $(printf '%q' "${scratch}/out") 2>&1" /dev/null > /dev/null
}
seconds_of() { date -u -d "$(openssl x509 -in "$1" -noout "-$2" | cut -d= -f2)" +%s; }
lasts() { (($(seconds_of "$2" enddate) - $(seconds_of "$2" startdate) == $1 * 86400)); }
opens_as_root() {
    [[ "$(openssl pkey -in "$1" -passin fd:3 -pubout 3< <(printf '%s\n' "$3") 2> /dev/null)" \
        == "$(openssl x509 -in "$2" -noout -pubkey)" ]]
}
no_passphrase_in_output() { ! grep -qF -- "${PASSPHRASE}" "${scratch}/out"; }
kept_files() { find "$1" -maxdepth 1 -type f | wc -l; }
readonly PASSPHRASE='a kept root, typed twice'
if ! command -v script > /dev/null || ! command -v setsid > /dev/null; then
    skip "the kept root: script(1) or setsid(1) is missing, and the passphrase comes from a terminal"
else
    tree="${scratch}/kept"
    vault="${scratch}/vault"
    mkdir -p "${tree}/etc/atr-web/eye" "${vault}"
    dir="$(certs "${tree}")"
    check "a generation that keeps its root exits 0" typed "${PASSPHRASE}"$'\n'"${PASSPHRASE}"$'\n' \
        generate --tls-org DagNodes --tls-unit PROD --tls-node kept --tls-keep-root "${vault}"
    kept_key="$(find "${vault}" -name 'atr-web-eye-root_kept_*.key')"
    kept_root="${kept_key%.key}.pem"
    check "the vault holds the root's key and certificate, named after the root" \
        test "$(kept_files "${vault}")" = 2 -a -f "${kept_root}"
    check "the kept key is encrypted" test "$(head -n 1 "${kept_key}")" = '-----BEGIN ENCRYPTED PRIVATE KEY-----'
    check "the kept key is 0600 under the scratch directory's open default ACL" mode_is 600 "${kept_key}"
    check "the kept root is 0644" mode_is 644 "${kept_root}"
    check "the kept root is the root the set published" same "${kept_root}" "${dir}/${GEN}-ca.pem"
    check "the kept root lasts 1826 days" lasts 1826 "${kept_root}"
    check "its leaf lasts 397 days" lasts 397 "${dir}/${GEN}.cert"
    check "the passphrase opens the kept key, which is the root's" opens_as_root "${kept_key}" "${kept_root}" "${PASSPHRASE}"
    check "another passphrase does not open it" fails opens_as_root "${kept_key}" "${kept_root}" 'not the passphrase'
    check "the output names the kept key and the command that signs under it" said "generate --replace --tls-root-key ${kept_key}"
    check "the output does not hold the passphrase" no_passphrase_in_output
    mkdir -p "${tree}/etc/pki/ca-trust/source"
    check "trust of a kept root says what its key can do" cert "${tree}" trust
    check "it names the kept key" said 'key is kept'
    cp -- "${dir}/${GEN}.cert" "${scratch}/kept-first.cert"

    check "a regeneration under the kept root exits 0" typed "${PASSPHRASE}"$'\n' generate --replace --tls-root-key "${kept_key}"
    check "the root clients trust is unchanged" same "${dir}/${GEN}-ca.pem" "${kept_root}"
    check "the leaf is a new one" fails same "${dir}/${GEN}.cert" "${scratch}/kept-first.cert"
    check "the new leaf verifies under the kept root" openssl verify -trusted "${kept_root}" "${dir}/${GEN}.cert"
    check "the leaf it replaced is the previous one" same "${tree}/etc/atr-web/eye/ws-certs.previous/${GEN}.cert" "${scratch}/kept-first.cert"
    check "the set holds together" set_holds "${dir}" ""
    check "the output says the leaf is signed under the kept root" said 'The leaf is signed under the kept root'
    check "nothing more is kept" test "$(kept_files "${vault}")" = 2
    check "the regeneration's output does not hold the passphrase" no_passphrase_in_output
    cp -- "${dir}/${GEN}.cert" "${scratch}/kept-second.cert"
    unchanged() {
        same "${dir}/${GEN}.cert" "${scratch}/kept-second.cert" && same "${dir}/${GEN}-ca.pem" "${kept_root}" \
            && [[ ! -e "${tree}/etc/atr-web/eye/ws-certs.new" ]] && [[ "$(kept_files "${vault}")" == 2 ]]
    }

    check "a wrong passphrase is refused" fails typed 'not the passphrase'$'\n' generate --replace --tls-root-key "${kept_key}"
    check "the refusal says the passphrase does not open the key" said "could not open ${kept_key} with that passphrase"
    check "after a wrong passphrase nothing changed" unchanged
    check "a name outside the kept root's constraints is refused" \
        fails typed "${PASSPHRASE}"$'\n' generate --replace --tls-root-key "${kept_key}" --tls-host other.example
    check "the refusal says a new name needs a new root" said 'a leaf for a new name needs a new root'
    check "after a name outside the constraints nothing changed" unchanged
    check "a name below a permitted one stays inside them" \
        bash "${SCRIPT}" generate --dry-run --root "${tree}" --replace --tls-root-key "${kept_key}" --tls-host x.atr-eye.localhost
    check "another organisation than the kept root's is refused" \
        fails bash "${SCRIPT}" generate --dry-run --root "${tree}" --replace --tls-root-key "${kept_key}" --tls-org Other
    check "another algorithm than the kept root's is refused" \
        fails bash "${SCRIPT}" generate --dry-run --root "${tree}" --replace --tls-root-key "${kept_key}" --tls-algorithm ml-dsa-87
    check "the dry run under a kept root names it" \
        into_out bash "${SCRIPT}" generate --dry-run --root "${tree}" --replace --tls-root-key "${kept_key}"
    check "and gives its end" said 'root        the kept root O=DagNodes, OU=PROD, CN=DagNodes PROD (kept) ATR Web Root CA'
    check "a run without a terminal is refused" \
        fails setsid -w bash "${SCRIPT}" generate --root "${tree}" --replace --tls-root-key "${kept_key}"
    setsid -w bash "${SCRIPT}" generate --root "${tree}" --replace --tls-root-key "${kept_key}" > "${scratch}/out" 2>&1 || true
    check "the refusal says the passphrase comes from the terminal" said 'read the root key.s passphrase from the terminal'
    check "after a run without a terminal nothing changed" unchanged
    check "a passphrase under 12 characters is refused" fails typed 'short'$'\n''short'$'\n' generate --replace --tls-keep-root "${vault}"
    check "the refusal names the length" said 'fewer than 12 characters'
    check "after a short passphrase nothing changed and nothing is kept" unchanged
    check "two entries that differ are refused" \
        fails typed "${PASSPHRASE}"$'\n''another passphrase'$'\n' generate --replace --tls-keep-root "${vault}"
    check "the refusal says they differ" said 'the two entries of the passphrase differ'
    check "after two entries that differ nothing changed and nothing is kept" unchanged
    check "a relative directory is refused" fails bash "${SCRIPT}" generate --dry-run --root "${tree}" --replace --tls-keep-root vault
    check "a directory that does not exist is refused" \
        fails bash "${SCRIPT}" generate --dry-run --root "${tree}" --replace --tls-keep-root "${scratch}/no-such-vault"
    check "the certificate directory's parent is refused" \
        fails bash "${SCRIPT}" generate --dry-run --root "${tree}" --replace --tls-keep-root "${tree}/etc/atr-web/eye"
    check "a directory inside it is refused" \
        fails bash "${SCRIPT}" generate --dry-run --root "${tree}" --replace --tls-keep-root "${dir}"
    check "--tls-keep-root with --tls-root-key is refused" \
        fails bash "${SCRIPT}" generate --dry-run --root "${tree}" --replace --tls-keep-root "${vault}" --tls-root-key "${kept_key}"
    check "--tls-root-days without --tls-keep-root is refused" \
        fails bash "${SCRIPT}" generate --dry-run --root "${tree}" --replace --tls-root-days 500
    for days in 396 3651 1e3 0500; do
        check "--tls-root-days ${days} is refused" \
            fails bash "${SCRIPT}" generate --dry-run --root "${tree}" --replace --tls-keep-root "${vault}" --tls-root-days "${days}"
    done
    check "a kept root's options outside generate are refused" fails bash "${SCRIPT}" check --root "${tree}" --tls-root-key "${kept_key}"

    # A kept root without an address permits none: its key cannot sign a leaf for one.
    check "a kept root without --tls-ip excludes every address" \
        grep -q 'Excluded:;IP:0.0.0.0/0.0.0.0;IP:0:0:0:0:0:0:0:0/0:0:0:0:0:0:0:0;' <(ext_of "${kept_root}" nameConstraints)
    ip_leaf_verifies() {
        local work status=0
        work="$(mktemp -d)"
        openssl req -new -newkey ec -pkeyopt ec_paramgen_curve:P-256 -nodes -keyout "${work}/leaf-key.txt" -subj /CN=ip \
            2> /dev/null \
            | openssl x509 -req -in /dev/stdin -CA "${kept_root}" -days 1 \
                -CAkey <(openssl pkey -in "${kept_key}" -passin fd:3 3< <(printf '%s\n' "${PASSPHRASE}")) \
                -extfile <(printf '%s\n' 'subjectAltName = IP:10.9.8.7' 'basicConstraints = critical,CA:FALSE' \
                    'extendedKeyUsage = serverAuth') -out "${work}/leaf.pem" 2> /dev/null || status=1
        if ((status == 0)); then
            openssl verify -trusted "${kept_root}" -purpose sslserver "${work}/leaf.pem" > /dev/null 2>&1 || status=$?
        fi
        rm -rf -- "${work}"
        return "${status}"
    }
    check "a leaf for an address, signed with the kept key, does not verify under the root" fails ip_leaf_verifies

    # Typed after the prompts, as a person types: the terminal does not echo the passphrase.
    late_command="$(printf '%q ' bash "${SCRIPT}" generate --root "${tree}" --replace --tls-root-key "${kept_key}")"
    cp -- "${dir}/${GEN}.cert" "${scratch}/before-late.cert"
    { sleep 3; printf '%s\n' "${PASSPHRASE}"; } | script -qec "${late_command} > /dev/null 2>&1" /dev/null > "${scratch}/terminal"
    check "a regeneration typed after its prompt signed a new leaf" fails same "${dir}/${GEN}.cert" "${scratch}/before-late.cert"
    check "the terminal showed the prompt" grep -q 'the passphrase of' "${scratch}/terminal"
    check "the terminal did not echo the passphrase" fails grep -qF -- "${PASSPHRASE}" "${scratch}/terminal"
    keep_command="$(printf '%q ' bash "${SCRIPT}" generate --root "${tree}" --replace --tls-keep-root "${vault}")"
    { sleep 3; printf '%s\n' 'not the one we keep'; sleep 2; printf '%s\n' 'another one entirely'; } \
        | script -qec "${keep_command} > /dev/null 2>&1" /dev/null > "${scratch}/terminal" || true
    check "the terminal asked twice for a kept root's passphrase" grep -q 'the same passphrase again' "${scratch}/terminal"
    check "the terminal echoed neither entry" fails grep -qE -- 'not the one we keep|another one entirely' "${scratch}/terminal"
    cp -- "${dir}/${GEN}.cert" "${scratch}/kept-second.cert"

    # A key beside another root's certificate, a key that is not encrypted, and a key inside /etc/atr-web/eye.
    other_vault="${scratch}/other-vault"
    mkdir -p "${other_vault}"
    cp -- "${kept_key}" "${other_vault}/atr-web-eye-root_kept_20260101T000000Z.key"
    cp -- "${ca}" "${other_vault}/atr-web-eye-root_kept_20260101T000000Z.pem"
    check "a key beside another root's certificate is refused" fails typed "${PASSPHRASE}"$'\n' \
        generate --replace --tls-root-key "${other_vault}/atr-web-eye-root_kept_20260101T000000Z.key" --tls-org DagNodes \
        --tls-unit PROD --tls-node node-a
    check "the refusal says the key is not that root's" said 'is not the key of'
    openssl pkey -in "${kept_key}" -passin fd:3 3< <(printf '%s\n' "${PASSPHRASE}") \
        > "${other_vault}/atr-web-eye-root_kept_plain.key" 2> /dev/null
    cp -- "${kept_root}" "${other_vault}/atr-web-eye-root_kept_plain.pem"
    check "a kept key that is not encrypted is refused" fails bash "${SCRIPT}" generate --dry-run --root "${tree}" --replace \
        --tls-root-key "${other_vault}/atr-web-eye-root_kept_plain.key"
    cp -- "${kept_key}" "${kept_root}" "${tree}/etc/atr-web/eye/"
    check "a kept key inside /etc/atr-web/eye is refused" fails bash "${SCRIPT}" generate --dry-run --root "${tree}" --replace \
        --tls-root-key "${tree}/etc/atr-web/eye/${kept_key##*/}"
    rm -f -- "${tree}/etc/atr-web/eye/${kept_key##*/}" "${tree}/etc/atr-web/eye/${kept_root##*/}"

    # openssl, but breaking where WRAP says: pkcs8 fails, pkcs8 writes a key that does not open, verify fails after
    # the kept files exist, or a signal reaches the run while pkcs8 writes. Each run fails and keeps nothing.
    openssl_breaking() {
        case "${WRAP:-}:$1" in
            pkcs8-fails:pkcs8 | verify-fails:verify) return 1 ;;
            pkcs8-garbles:pkcs8)
                printf -- '-----BEGIN ENCRYPTED PRIVATE KEY-----\nAAAA\n-----END ENCRYPTED PRIVATE KEY-----\n'
                return 0
                ;;
            pkcs8-interrupted:pkcs8)
                kill -TERM "${BASHPID}"
                return 1
                ;;
        esac
        command openssl "$@"
    }
    # breaking <wrap> <typed argument...>: typed, with openssl replaced by openssl_breaking.
    breaking() (
        # The script calls it, as openssl, through the exported function.
        # shellcheck disable=SC2317
        openssl() { openssl_breaking "$@"; }
        export -f openssl openssl_breaking
        export WRAP="$1"
        shift
        typed "$@"
    )
    nothing_kept() {
        [[ "$(kept_files "${vault}")" == "$1" && -z "$(find "${vault}" -name '.atr-web-eye-root.*' -print -quit)" ]] \
            && same "${dir}/${GEN}.cert" "${scratch}/kept-second.cert" && [[ ! -e "${tree}/etc/atr-web/eye/ws-certs.new" ]]
    }
    before="$(kept_files "${vault}")"
    for wrap in pkcs8-fails pkcs8-garbles verify-fails pkcs8-interrupted; do
        check "a kept root whose ${wrap} stops the run" \
            fails breaking "${wrap}" "${PASSPHRASE}"$'\n'"${PASSPHRASE}"$'\n' generate --replace --tls-keep-root "${vault}"
        check "after ${wrap} nothing is kept and nothing changed" nothing_kept "${before}"
    done

    # Files at every name the next few seconds' root could take: a kept root is never written over one.
    start="$(date -u +%s)"
    for ((t = start; t < start + 20; t++)); do
        printf 'an earlier file\n' > "${vault}/atr-web-eye-root_kept_$(date -u -d "@${t}" +%Y%m%dT%H%M%SZ).key"
    done
    check "a kept root whose name is taken is refused" \
        fails typed "${PASSPHRASE}"$'\n'"${PASSPHRASE}"$'\n' generate --replace --tls-keep-root "${vault}"
    check "the refusal says a kept root is never replaced" said 'a kept root is never replaced'
    check "the files in the way are as they were" \
        test "$(cat "${vault}"/atr-web-eye-root_kept_*Z.key | grep -c 'an earlier file')" = 20
    check "after a taken name nothing changed" same "${dir}/${GEN}.cert" "${scratch}/kept-second.cert"
    find "${vault}" -name '*.key' -size -100c -delete

    tree="${scratch}/kept-short"
    mkdir -p "${tree}/etc/atr-web/eye"
    check "a kept root of 397 days is generated" typed "${PASSPHRASE}"$'\n'"${PASSPHRASE}"$'\n' \
        generate --tls-org A --tls-unit B --tls-node short --tls-keep-root "${vault}" --tls-root-days 397
    short_key="$(find "${vault}" -name 'atr-web-eye-root_short_*.key')"
    check "it lasts 397 days" lasts 397 "${short_key%.key}.pem"
    sleep 1
    check "a leaf signed under it a second later exits 0" typed "${PASSPHRASE}"$'\n' generate --replace --tls-root-key "${short_key}"
    check "that leaf ends with the root" \
        test "$(seconds_of "$(certs "${tree}")/${GEN}.cert" enddate)" = "$(seconds_of "${short_key%.key}.pem" enddate)"
    short_end="$(seconds_of "${short_key%.key}.pem" enddate)"
    check "a kept root with 30 days left is refused" fails env ATR_WEB_NOW="$((short_end - 30 * 86400))" \
        bash "${SCRIPT}" generate --dry-run --root "${tree}" --replace --tls-root-key "${short_key}"
    check "one with a day more is accepted" env ATR_WEB_NOW="$((short_end - 31 * 86400))" \
        bash "${SCRIPT}" generate --dry-run --root "${tree}" --replace --tls-root-key "${short_key}"

    tree="${scratch}/kept-trace"
    mkdir -p "${tree}/etc/atr-web/eye"
    trace_command="$(printf '%q ' bash -x "${SCRIPT}" generate --root "${tree}" --tls-org A --tls-unit B --tls-node traced \
        --tls-keep-root "${vault}")"
    printf '%s\n%s\n' "${PASSPHRASE}" "${PASSPHRASE}" \
        | script -qec "${trace_command} > $(printf '%q' "${scratch}/out") 2>&1" /dev/null > /dev/null || true
    check "under bash -x the generation that keeps its root ran" test -n "$(find "${vault}" -name 'atr-web-eye-root_traced_*.key')"
    check "a trace of it does not hold the passphrase" no_passphrase_in_output

    if openssl list -signature-algorithms 2> /dev/null | grep -qi ML-DSA-65; then
        tree="${scratch}/kept-ml-dsa"
        mkdir -p "${tree}/etc/atr-web/eye"
        check "an ML-DSA-65 root is kept" typed "${PASSPHRASE}"$'\n'"${PASSPHRASE}"$'\n' \
            generate --tls-org A --tls-unit B --tls-node mldsa --tls-algorithm ml-dsa-65 --tls-ip 127.0.0.1 \
            --tls-keep-root "${vault}"
        ml_key="$(find "${vault}" -name 'atr-web-eye-root_mldsa_*.key')"
        check "a kept root given an address permits it, with no exclusion" \
            test "$(ext_of "${ml_key%.key}.pem" nameConstraints | grep -c 'Excluded')" = 0
        check "the passphrase opens the kept ML-DSA-65 key" opens_as_root "${ml_key}" "${ml_key%.key}.pem" "${PASSPHRASE}"
        check "a leaf is signed under the kept ML-DSA-65 root" typed "${PASSPHRASE}"$'\n' \
            generate --replace --tls-root-key "${ml_key}"
        check "that leaf verifies under it" openssl verify -trusted "${ml_key%.key}.pem" "$(certs "${tree}")/${GEN}.cert"
    else
        skip "a kept ML-DSA-65 root: this openssl does not sign with ML-DSA-65"
    fi
fi

# --- trust and untrust ----------------------------------------------------------------------------------------------
tree="${scratch}/trust"
store="${tree}/etc/pki/ca-trust/source"
trusted="${store}/atr-web-eye-ca.pem"
mkdir -p "${tree}/etc/atr-web/eye"
cert "${tree}" generate --tls-node n
check "trust is refused where the system has no such store" fails cert "${tree}" trust
mkdir -p "${store}"
check "untrust without a trusted root changes nothing and exits 0" cert "${tree}" untrust
MASK=077
check "trust exits 0 under umask 077" cert "${tree}" trust
MASK=022
check "every account can read the trusted root" mode_is 644 "${trusted}"
check "it is in the trusted form" test "$(head -n 1 "${trusted}")" = '-----BEGIN TRUSTED CERTIFICATE-----'
check "it is the generated root" \
    test "$(fingerprint "${trusted}")" = "$(fingerprint "$(certs "${tree}")/${GEN}-ca.pem")"
trusted_uses() { openssl x509 -in "${trusted}" -noout -text | grep -A 1 'Trusted Uses' | tail -n 1 | sed 's/^ *//'; }
check "its one use is websites" test "$(trusted_uses)" = 'TLS Web Server Authentication'
check "nothing else is left in the store" test "$(find "${store}" -type f | wc -l)" = 1
check "a new set leaves the store as it is" cert "${tree}" generate --replace
check "and says that the computer trusts an earlier root" said 'trusts an earlier root'
check "trust again replaces it" cert "${tree}" trust
check "with the new root" test "$(fingerprint "${trusted}")" = "$(fingerprint "$(certs "${tree}")/${GEN}-ca.pem")"
check "a root drawn for one leaf is not called kept" fails said 'key is kept'
check "untrust exits 0" cert "${tree}" untrust
check "and removes the root" absent "${trusted}"
for suffix in .cert .key -ca.pem; do
    cp -- "$(certs "${tree}")/${GEN}${suffix}" "$(certs "${tree}")/50-site${suffix}"
done
check "trust is refused while an operator's pair is selected" fails cert "${tree}" trust
check "and wrote nothing" absent "${trusted}"
check "trust is refused for a credentials directory" fails bash "${SCRIPT}" trust --credentials "${scratch}"

check "an unknown command is refused" fails bash "${SCRIPT}" sign --root "${root}"
check "a --tls- option outside generate is refused" fails bash "${SCRIPT}" check --root "${root}" --tls-org A

if ((failures > 0)); then
    printf '%d check(s) failed, %d skipped\n' "${failures}" "${skipped}" >&2
    exit 1
fi
if ((skipped > 0)); then
    printf 'all checks passed, %d skipped\n' "${skipped}"
else
    printf 'all checks passed\n'
fi
