#!/usr/bin/env bash
# SPDX-License-Identifier: MIT
# Gate runner for the stages in docs/plan.md. Each argument is one gate, run in the order given:
#   ./verify.sh build test
# A gate whose stage has not landed exits 2 and names the stage, so a missing gate is not read as a passing one.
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

gate_client() {
    install_client
    (cd "${CLIENT}" && CI=1 npx ng test --watch=false)
}

refuse_unlanded_gate() {
    printf 'verify.sh %s: this gate lands in stage %s of docs/plan.md\n' "$1" "$2" >&2
    exit 2
}

gate_api() { refuse_unlanded_gate api A2; }

# `all` grows with the stages: A2 adds the OpenAPI client drift check to client.
gate_all() {
    gate_build
    gate_contract
    gate_test
    gate_client
}

[[ $# -gt 0 ]] || { printf 'usage: verify.sh build|test|contract|client|api|all ...\n' >&2; exit 2; }
for gate in "$@"; do
    case "${gate}" in
        build|test|contract|client|api|all) "gate_${gate}" ;;
        *) printf 'verify.sh: unknown gate %s\n' "${gate}" >&2; exit 2 ;;
    esac
done
