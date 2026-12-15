#!/usr/bin/env bash
# SPDX-License-Identifier: MIT
# Writes the snapshot roots under tests/fixtures/snapshots/, one per case SnapshotReaderTests names, in the layout
# packaging/atr-webui-snapshot.sh writes: `current` linking to `runs/<id>`, and in the run `meta` plus `<report>.cmd`,
# `.stdout`, `.stderr` and `.exit`. NUnit tests point Snapshots:Root at a root, and the client is checked against them
# by hand, so the output is committed; run this again after changing it.
#
#   tests/fixtures/snapshots/generate.sh
#
# Every stream field is written here already escaped (ai-tools-records(5), FIELD ENCODING), and record-id is computed
# from those wire values by the page's recipe (RECORD IDENTITY), since ENC(code), ENC(subject) and ENC(item) are the
# fields as written. Finding tokens and codes are ATR's own (layout.lib.sh, ai-tools-admin.sh).
set -euo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
readonly here
readonly RUN=20261105T120000Z
readonly OBSERVED=2026-11-05T12:00:04Z
readonly ADMIN=/usr/local/libexec/ai-tools/ai-tools-admin
readonly HEADER=$'observed-at\toccurred-at\tcode\trecord-id\tseverity\tfinding\tsubject-type\toperator\titem\tsubject\tdetail'
readonly FIXTURES=(clean findings unreadable malformed exit-mismatch header-only meta-missing never-collected vanished)

# row <code> <severity> <finding> <subject-type> <operator> <item> <subject> <detail>: print one row; every argument is
# a wire value, and record-id is the first 16 hex digits of SHA-256 over code TAB subject TAB item.
row() {
    local id
    id="$(printf '%s\t%s\t%s' "$1" "$7" "$6" | sha256sum | cut -c1-16)"
    printf '%s\t\t%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\n' "${OBSERVED}" "$1" "${id}" "$2" "$3" "$4" "$5" "$6" "$7" "$8"
}

# run_dir <fixture>: create the fixture's run directory and point `current` at it; prints the run directory.
run_dir() {
    local root="${here}/$1"
    mkdir -p "${root}/runs/${RUN}"
    ln -s "runs/${RUN}" "${root}/current"
    printf '%s\n' "${root}/runs/${RUN}"
}

write_meta() {
    printf 'STARTED_AT=2026-11-05T12:00:00Z\nFINISHED_AT=2026-11-05T12:03:12Z\nAI_TOOLS_VERSION=ai-tools-admin 1.42.0\nCOLLECTOR_VERSION=1\n' \
        > "$1/meta"
}

# report <run> <name> <exit> <argv>: write <name>.cmd and <name>.exit, and an empty .stderr; stdin becomes .stdout.
report() {
    printf '%s\n' "$4" > "$1/$2.cmd"
    printf '%s\n' "$3" > "$1/$2.exit"
    : > "$1/$2.stderr"
    cat > "$1/$2.stdout"
}

layout_cmd="${ADMIN} system layout --check --all --format tsv"
post_upgrade_cmd="${ADMIN} system post-upgrade --check --all --format tsv"
assets_cmd="${ADMIN} assets list"
status_cmd="${ADMIN} status"
audit_cmd="/usr/local/bin/ai-tools audit"

status_page() {
    printf 'Agent Tools Restricted — host status\n\n  SELinux        enforcing, ai_tools module loaded\n'
    printf '  Operators      op, null.pointer\n  Agents         acme (enabled)\n  Sessions       none running\n'
}

for fixture in "${FIXTURES[@]}"; do
    rm -rf "${here:?}/${fixture}"
done

# clean: every records report exits 0; layout and post-upgrade print ok and info rows under --all.
run="$(run_dir clean)"
{ printf '%s\n' "${HEADER}"
  row MSG-P7W4 ok ok directory '' '' /opt/ai-tools 'matches the layout table'
  row MSG-P7W4 ok ok file '' '' /etc/sudoers.d/ai-tools 'matches the layout table'
} | report "${run}" layout 0 "${layout_cmd}"
{ printf '%s\n' "${HEADER}"
  row MSG-W8F8 info copy-kept file '' '' /etc/ai-tools/operator.conf 'the edited copy is kept'
} | report "${run}" post-upgrade 0 "${post_upgrade_cmd}"
report "${run}" assets 0 "${assets_cmd}" < /dev/null
status_page | report "${run}" status 0 "${status_cmd}"
printf 'No audit findings.\n' | report "${run}" audit 0 "${audit_cmd}"
write_meta "${run}"

# findings: exit 4 with attention rows, an unknown severity, a subject and an operator that are not UTF-8, a
# subject holding a tab, and a two-component item.
run="$(run_dir findings)"
{ printf '%s\n' "${HEADER}"
  row MSG-A7Z4 attention mode-drift directory '' '' /opt/ai-tools/bin 'mode 0775, the table states 0755'
  row MSG-K7Y7 attention owner-drift file op '' '/home/op/projects/caf\xe9/.claude/settings.json' 'owner ai-tools, the table states op'
  row MSG-P3W4 advisory acl-drift directory 'null\xff.pointer' '' '/srv/a\tb' 'an unknown severity reads as attention'
  row MSG-P7W4 ok ok file '' '' /etc/sudoers.d/ai-tools 'matches the layout table'
} | report "${run}" layout 4 "${layout_cmd}"
{ printf '%s\n' "${HEADER}"
  row MSG-F2G7 attention hook-missing file '' 'hooks\tPostToolUse' /opt/ai-tools/agents/acme/settings.json 'the PostToolUse hook is not declared'
  row MSG-W8F8 info copy-kept file '' '' /etc/ai-tools/operator.conf 'the edited copy is kept'
} | report "${run}" post-upgrade 4 "${post_upgrade_cmd}"
{ printf '%s\n' "${HEADER}"
  row MSG-N9S4 attention asset-unlinked link op 'core' /home/op/.config/ai-tools/assets/core 'the asset set core is enabled and not linked'
} | report "${run}" assets 4 "${assets_cmd}"
status_page | report "${run}" status 4 "${status_cmd}"
printf 'No audit findings.\n' | report "${run}" audit 0 "${audit_cmd}"
write_meta "${run}"

# unreadable: exit 5 with an unreadable row, exit 5 with no row, and a failed text report with standard error.
run="$(run_dir unreadable)"
{ printf '%s\n' "${HEADER}"
  row MSG-Q6A4 unreadable unreadable directory '' '' /var/log/ai-tools 'the directory could not be read'
  row MSG-P7W4 ok ok file '' '' /etc/sudoers.d/ai-tools 'matches the layout table'
} | report "${run}" layout 5 "${layout_cmd}"
report "${run}" post-upgrade 5 "${post_upgrade_cmd}" < /dev/null
{ printf '%s\n' "${HEADER}"
  row MSG-Y3J5 unreadable error file '' '' /usr/local/lib/ai-tools/assets-bindings.d 'rpm -Vv could not be parsed'
} | report "${run}" assets 5 "${assets_cmd}"
status_page | report "${run}" status 5 "${status_cmd}"
report "${run}" audit 1 "${audit_cmd}" < /dev/null
printf 'ai-tools audit: the audit trail could not be read\n' > "${run}/audit.stderr"
write_meta "${run}"

# malformed: a CR in a records stream, an exit file that is not a status, a missing standard output, and a report
# with no file at all.
run="$(run_dir malformed)"
{ printf '%s\r\n' "${HEADER}"
} | report "${run}" layout 0 "${layout_cmd}"
report "${run}" post-upgrade 0 "${post_upgrade_cmd}" < /dev/null
printf 'four\n' > "${run}/post-upgrade.exit"
report "${run}" assets 0 "${assets_cmd}" < /dev/null
rm "${run}/assets.stdout"
status_page | report "${run}" status 0 "${status_cmd}"
write_meta "${run}"

# exit-mismatch: an attention row under exit 0 and an unreadable row under exit 4 disagree with their fold; exit 4
# with no row does not.
run="$(run_dir exit-mismatch)"
{ printf '%s\n' "${HEADER}"
  row MSG-A7Z4 attention mode-drift directory '' '' /opt/ai-tools/bin 'mode 0775, the table states 0755'
} | report "${run}" layout 0 "${layout_cmd}"
{ printf '%s\n' "${HEADER}"
  row MSG-Y3J5 unreadable error file '' '' /etc/ai-tools/operator.conf 'the file could not be read'
} | report "${run}" post-upgrade 4 "${post_upgrade_cmd}"
report "${run}" assets 4 "${assets_cmd}" < /dev/null
status_page | report "${run}" status 0 "${status_cmd}"
printf 'No audit findings.\n' | report "${run}" audit 0 "${audit_cmd}"
write_meta "${run}"

# header-only: a header and no row under exit 0 and 4, and a 0-byte stream.
run="$(run_dir header-only)"
printf '%s\n' "${HEADER}" | report "${run}" layout 0 "${layout_cmd}"
printf '%s\n' "${HEADER}" | report "${run}" post-upgrade 4 "${post_upgrade_cmd}"
report "${run}" assets 0 "${assets_cmd}" < /dev/null
status_page | report "${run}" status 0 "${status_cmd}"
printf 'No audit findings.\n' | report "${run}" audit 0 "${audit_cmd}"
write_meta "${run}"

# meta-missing: a complete set of report files in a run without meta.
run="$(run_dir meta-missing)"
report "${run}" layout 0 "${layout_cmd}" < /dev/null
status_page | report "${run}" status 0 "${status_cmd}"

# never-collected: no `current`; the one run directory is incomplete, so nothing points at it.
mkdir -p "${here}/never-collected/runs/${RUN}"
printf '0\n' > "${here}/never-collected/runs/${RUN}/layout.exit"

# vanished: `current` links to a run that no longer exists.
mkdir -p "${here}/vanished/runs"
ln -s "runs/${RUN}" "${here}/vanished/current"
printf 'This root holds a current link to a pruned run.\n' > "${here}/vanished/runs/README"

printf 'wrote %s fixture roots under %s\n' "${#FIXTURES[@]}" "${here}"
