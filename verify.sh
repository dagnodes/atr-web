#!/usr/bin/env bash
# SPDX-License-Identifier: MIT
# Gate runner for the stages in docs/plan.md. Each argument is one gate, run in the order given:
#   ./verify.sh build test
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 NG_CLI_ANALYTICS=false

readonly SOLUTION=ATR.WebUI.slnx
readonly CLIENT=ATR.WebUI.Client

install_client() {
    [[ -d "${CLIENT}/node_modules" ]] || npm ci --prefix "${CLIENT}" --no-audit --no-fund
}

gate_build() {
    dotnet build "${SOLUTION}" -warnaserror -v q --nologo
    dotnet format "${SOLUTION}" --verify-no-changes -v q
    install_client
    npm run --prefix "${CLIENT}" --silent build
}

gate_test() {
    dotnet test "${SOLUTION}" -v q --nologo
}

# ContractTests and the OpenAPI tests carry the NUnit category Contract.
gate_contract() {
    dotnet test "${SOLUTION}" -v q --nologo --filter "TestCategory=Contract"
}

# The generated client must match the committed OpenAPI snapshot: regenerating it changes no file under src/api.
gate_client() {
    install_client
    npm run --prefix "${CLIENT}" --silent api >/dev/null
    local drift
    drift="$(git status --porcelain -- "${CLIENT}/openapi.json" "${CLIENT}/src/api")"
    if [[ -n "${drift}" ]]; then
        printf 'verify.sh client: src/api differs from openapi.json; run ./verify.sh api and commit the result\n%s\n' \
            "${drift}" >&2
        exit 1
    fi
    (cd "${CLIENT}" && CI=1 npx ng test --watch=false)
}

# Rewrites the OpenAPI snapshot from the running application's document, then regenerates the client from it.
gate_api() {
    UPDATE_OPENAPI=1 dotnet test "${SOLUTION}" -v q --nologo --filter "FullyQualifiedName~OpenApiSnapshotTests"
    install_client
    npm run --prefix "${CLIENT}" --silent api
}

# ShellCheck over every tracked shell script, the systemd files through systemd's own tools, a collector dry run against
# stub ATR commands, install.sh against a scratch root, and the certificate script against scratch trees. Needs the
# tools shellcheck, systemd-analyze and openssl, and script and setsid for the kept root's passphrase, without which
# those checks print skip. Root is not required; without it units.sh skips its ownership checks. The installer's and
# the certificate script's suites exit 77 when they could run none of their checks, which the gate reports as not run,
# not passed.
gate_packaging() {
    local -a scripts
    mapfile -t scripts < <(git ls-files '*.sh')
    shellcheck "${scripts[@]}"
    # The tests execute stubs from their mktemp directories, and /tmp can be mounted noexec: TMPDIR moves those
    # directories into the checkout.
    mkdir -p .scratch
    (
        TMPDIR="$(mktemp -d "${PWD}/.scratch/packaging.XXXXXX")"
        export TMPDIR
        trap 'rm -rf -- "${TMPDIR}"' EXIT
        tests/packaging/units.sh
        tests/packaging/collector.sh
        for suite in tests/packaging/install.sh tests/packaging/certificate.sh; do
            status=0
            "${suite}" || status=$?
            if ((status == 77)); then
                printf 'verify.sh packaging: %s ran none of its checks (status 77); the gate did not run\n' "${suite}" >&2
                exit 77
            fi
            ((status == 0)) || exit "${status}"
        done
    )
}

gate_all() {
    gate_build
    gate_contract
    gate_test
    gate_client
    gate_packaging
}

[[ $# -gt 0 ]] || { printf 'usage: verify.sh build|test|contract|client|api|packaging|all ...\n' >&2; exit 2; }
for gate in "$@"; do
    case "${gate}" in
        build|test|contract|client|api|packaging|all) "gate_${gate}" ;;
        *) printf 'verify.sh: unknown gate %s\n' "${gate}" >&2; exit 2 ;;
    esac
done
