#!/usr/bin/env bash
# SPDX-License-Identifier: MIT
# Writes the snapshot roots under tests/fixtures/snapshots/, one per case the tests name, in the layout
# packaging/atr-web-collector.sh writes: `reports/<report>/current` linking to `<id>`, and in the capture `meta` plus
# `<report>.cmd`, `.stdout`, `.stderr` and `.exit`. NUnit tests point Snapshots:Root at a root, and the client is checked
# against them by hand, so the output is committed; run this again after changing it.
#
#   tests/fixtures/snapshots/generate.sh
#
# Unless a case says otherwise, a report's capture has the id and the times one run gives it: layout starts at
# 12:00:00 UTC and each later report when the one before it ends, with the durations measured on an EL10 host. Every
# stream field is written here already escaped (ai-tools-records(5), FIELD ENCODING), and record-id is computed from
# those wire values by the page's recipe (RECORD IDENTITY), since ENC(code), ENC(subject) and ENC(item) are the fields as
# written. Finding tokens and codes are ATR's own (layout.lib.sh, ai-tools-admin.sh).
set -euo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
readonly here
readonly OBSERVED=2026-11-05T12:00:04Z
readonly VERSION='ai-tools-admin 1.42.0'
readonly ADMIN=/usr/local/libexec/ai-tools/ai-tools-admin
readonly HEADER=$'observed-at\toccurred-at\tcode\trecord-id\tseverity\tfinding\tsubject-type\toperator\titem\tsubject\tdetail'
readonly FIXTURES=(clean findings unreadable malformed exit-mismatch header-only meta-missing never-collected vanished
    mixed timed-out paged)
declare -rA START=([layout]=2026-11-05T12:00:00Z [post-upgrade]=2026-11-05T12:00:10Z [assets]=2026-11-05T12:00:11Z
    [status]=2026-11-05T12:00:12Z [audit]=2026-11-05T12:00:16Z)
declare -rA DURATION=([layout]=10 [post-upgrade]=1 [assets]=1 [status]=4 [audit]=21)
declare -rA COMMAND=([layout]="${ADMIN} system layout --check --all --format tsv"
    [post-upgrade]="${ADMIN} system post-upgrade --check --all --format tsv" [assets]="${ADMIN} assets list"
    [status]="${ADMIN} status" [audit]="/usr/local/bin/ai-tools audit")

# row <code> <severity> <finding> <subject-type> <operator> <item> <subject> <detail>: print one row; every argument is
# a wire value, and record-id is the first 16 hex digits of SHA-256 over code TAB subject TAB item.
row() {
    local id
    id="$(printf '%s\t%s\t%s' "$1" "$7" "$6" | sha256sum | cut -c1-16)"
    printf '%s\t\t%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\n' "${OBSERVED}" "$1" "${id}" "$2" "$3" "$4" "$5" "$6" "$7" "$8"
}

id_of() { date -u -d "$1" +%Y%m%dT%H%M%SZ; }

# capture_dir <fixture> <report> [start]: the directory of the report's capture that started then (default: START),
# created.
capture_dir() {
    local dir
    dir="${here}/$1/reports/$2/$(id_of "${3:-${START[$2]}}")"
    mkdir -p "${dir}"
    printf '%s\n' "${dir}"
}

# write_meta <capture> <start> <seconds> <version> [line...]: meta of a capture that started then and took that long,
# with further lines after the collector's four.
write_meta() {
    local capture="$1" start="$2" seconds="$3" version="$4"
    shift 4
    {
        printf 'STARTED_AT=%s\nFINISHED_AT=%s\nAI_TOOLS_VERSION=%s\nCOLLECTOR_VERSION=2\n' "${start}" \
            "$(date -u -d "${start} + ${seconds} seconds" +%Y-%m-%dT%H:%M:%SZ)" "${version}"
        if (($# > 0)); then printf '%s\n' "$@"; fi
    } > "${capture}/meta"
}

# publish <capture>: the report's `current` links to the capture by its id.
publish() { ln -s "$(basename "$1")" "$(dirname "$1")/current"; }

# report <fixture> <report> <exit> [start] [version]: the report's capture, published: stdin becomes .stdout, .stderr is
# empty, and .cmd holds the report's command.
report() {
    local capture start="${4:-${START[$2]}}"
    capture="$(capture_dir "$1" "$2" "${start}")"
    printf '%s\n' "${COMMAND[$2]}" > "${capture}/$2.cmd"
    printf '%s\n' "$3" > "${capture}/$2.exit"
    : > "${capture}/$2.stderr"
    cat > "${capture}/$2.stdout"
    write_meta "${capture}" "${start}" "${DURATION[$2]}" "${5-${VERSION}}"
    publish "${capture}"
}

# path_of <fixture> <report>: the directory of the report's capture with the id of its START.
path_of() { printf '%s\n' "${here}/$1/reports/$2/$(id_of "${START[$2]}")"; }

status_page() {
    printf 'Agent Tools Restricted — host status\n\n  SELinux        enforcing, ai_tools module loaded\n'
    printf '  Operators      op, null.pointer\n  Agents         acme (enabled)\n  Sessions       none running\n'
}

for fixture in "${FIXTURES[@]}"; do
    rm -rf "${here:?}/${fixture}"
done

# clean: every records report exits 0; layout and post-upgrade print ok and info rows under --all.
{ printf '%s\n' "${HEADER}"
  row MSG-P7W4 ok ok directory '' '' /opt/ai-tools 'matches the layout table'
  row MSG-P7W4 ok ok file '' '' /etc/sudoers.d/ai-tools 'matches the layout table'
} | report clean layout 0
{ printf '%s\n' "${HEADER}"
  row MSG-W8F8 info copy-kept file '' '' /etc/ai-tools/operator.conf 'the edited copy is kept'
} | report clean post-upgrade 0
report clean assets 0 < /dev/null
status_page | report clean status 0
printf 'No audit findings.\n' | report clean audit 0

# findings: exit 4 with attention rows, an unknown severity, a subject and an operator that are not UTF-8, a
# subject holding a tab, and a two-component item.
{ printf '%s\n' "${HEADER}"
  row MSG-A7Z4 attention mode-drift directory '' '' /opt/ai-tools/bin 'mode 0775, the table states 0755'
  row MSG-K7Y7 attention owner-drift file op '' '/home/op/projects/caf\xe9/.claude/settings.json' 'owner ai-tools, the table states op'
  row MSG-P3W4 advisory acl-drift directory 'null\xff.pointer' '' '/srv/a\tb' 'an unknown severity reads as attention'
  row MSG-P7W4 ok ok file '' '' /etc/sudoers.d/ai-tools 'matches the layout table'
} | report findings layout 4
{ printf '%s\n' "${HEADER}"
  row MSG-F2G7 attention hook-missing file '' 'hooks\tPostToolUse' /opt/ai-tools/agents/acme/settings.json 'the PostToolUse hook is not declared'
  row MSG-W8F8 info copy-kept file '' '' /etc/ai-tools/operator.conf 'the edited copy is kept'
} | report findings post-upgrade 4
{ printf '%s\n' "${HEADER}"
  row MSG-N9S4 attention asset-unlinked link op 'core' /home/op/.config/ai-tools/assets/core 'the asset set core is enabled and not linked'
} | report findings assets 4
status_page | report findings status 4
printf 'No audit findings.\n' | report findings audit 0

# unreadable: exit 5 with an unreadable row, exit 5 with no row, and a failed text report with standard error.
{ printf '%s\n' "${HEADER}"
  row MSG-Q6A4 unreadable unreadable directory '' '' /var/log/ai-tools 'the directory could not be read'
  row MSG-P7W4 ok ok file '' '' /etc/sudoers.d/ai-tools 'matches the layout table'
} | report unreadable layout 5
report unreadable post-upgrade 5 < /dev/null
{ printf '%s\n' "${HEADER}"
  row MSG-Y3J5 unreadable error file '' '' /usr/local/lib/ai-tools/assets-bindings.d 'rpm -Vv could not be parsed'
} | report unreadable assets 5
status_page | report unreadable status 5
report unreadable audit 1 < /dev/null
printf 'ai-tools audit: the audit trail could not be read\n' > "$(path_of unreadable audit)/audit.stderr"

# malformed: a CR in a records stream, an exit file that is not a status, a missing standard output, and a report
# that was never collected beside them.
{ printf '%s\r\n' "${HEADER}"
} | report malformed layout 0
report malformed post-upgrade 0 < /dev/null
printf 'four\n' > "$(path_of malformed post-upgrade)/post-upgrade.exit"
report malformed assets 0 < /dev/null
rm "$(path_of malformed assets)/assets.stdout"
status_page | report malformed status 0

# exit-mismatch: an attention row under exit 0 and an unreadable row under exit 4 disagree with their fold; exit 4
# with no row does not.
{ printf '%s\n' "${HEADER}"
  row MSG-A7Z4 attention mode-drift directory '' '' /opt/ai-tools/bin 'mode 0775, the table states 0755'
} | report exit-mismatch layout 0
{ printf '%s\n' "${HEADER}"
  row MSG-Y3J5 unreadable error file '' '' /etc/ai-tools/operator.conf 'the file could not be read'
} | report exit-mismatch post-upgrade 4
report exit-mismatch assets 4 < /dev/null
status_page | report exit-mismatch status 0
printf 'No audit findings.\n' | report exit-mismatch audit 0

# header-only: a header and no row under exit 0 and 4, and a 0-byte stream.
printf '%s\n' "${HEADER}" | report header-only layout 0
printf '%s\n' "${HEADER}" | report header-only post-upgrade 4
report header-only assets 0 < /dev/null
status_page | report header-only status 0
printf 'No audit findings.\n' | report header-only audit 0

# meta-missing: layout's current links to a capture without meta, post-upgrade's to one that holds meta alone; status
# is read beside them.
report meta-missing layout 0 < /dev/null
rm "$(path_of meta-missing layout)/meta"
capture="$(capture_dir meta-missing post-upgrade)"
write_meta "${capture}" "${START[post-upgrade]}" "${DURATION[post-upgrade]}" "${VERSION}"
publish "${capture}"
status_page | report meta-missing status 0

# never-collected: no `current`. layout holds a capture a run was writing when it stopped, post-upgrade a complete
# one that a first run renamed into place and stopped before its swap: neither was published.
mkdir -p "${here}/never-collected/reports/layout/.partial-$(id_of "${START[layout]}")"
printf '0\n' > "${here}/never-collected/reports/layout/.partial-$(id_of "${START[layout]}")/layout.exit"
report never-collected post-upgrade 0 < /dev/null
rm "${here}/never-collected/reports/post-upgrade/current"

# vanished: layout's current links to a capture that no longer exists; status is read beside it.
mkdir -p "${here}/vanished/reports/layout"
ln -s "$(id_of "${START[layout]}")" "${here}/vanished/reports/layout/current"
status_page | report vanished status 0

# mixed: the captures of different runs. post-upgrade is 1.5 hours older and of another version, assets has no
# version line, status was never collected, and audit is of a later run.
{ printf '%s\n' "${HEADER}"
  row MSG-P7W4 ok ok directory '' '' /opt/ai-tools 'matches the layout table'
} | report mixed layout 0
printf '%s\n' "${HEADER}" | report mixed post-upgrade 0 2026-11-05T10:30:10Z 'ai-tools-admin 1.41.0'
report mixed assets 0 "${START[assets]}" '' < /dev/null
printf 'No audit findings.\n' | report mixed audit 0 2026-11-05T12:15:16Z

# timed-out: layout outlasted its 90 seconds, ignored SIGTERM and ended by SIGKILL 10 seconds later in the middle of
# a row; status outlasted its 60 and ended at SIGTERM after a line. Each report after them started when the one before
# it ended.
printf '%s\nobserved-at\t\tMSG-P7W4' "${HEADER}" | report timed-out layout 137
write_meta "$(path_of timed-out layout)" "${START[layout]}" 100 "${VERSION}" TIMED_OUT_AFTER=90
printf '%s\n' "${HEADER}" | report timed-out post-upgrade 0 2026-11-05T12:01:40Z
report timed-out assets 0 2026-11-05T12:01:41Z < /dev/null
printf 'Agent Tools Restricted — host status\n' | report timed-out status 143 2026-11-05T12:01:42Z
write_meta "$(capture_dir timed-out status 2026-11-05T12:01:42Z)" 2026-11-05T12:01:42Z 60 "${VERSION}" \
    TIMED_OUT_AFTER=60
printf 'No audit findings.\n' | report timed-out audit 0 2026-11-05T12:02:42Z

# paged: layout's 101 records of distinct identities fill three pages of the client's 50, the last a partial page of
# one, for a walk forward and back; every third needs attention, which gives the severity filter a page of 34 and
# a walk of 67 ok records. The other reports were never collected.
{ printf '%s\n' "${HEADER}"
  for ((i = 1; i <= 101; i++)); do
      subject="$(printf '/opt/ai-tools/paged/file-%03d' "${i}")"
      if ((i % 3 == 1)); then
          row MSG-A7Z4 attention mode-drift file '' '' "${subject}" 'mode 0664, the table states 0644'
      else
          row MSG-P7W4 ok ok file '' '' "${subject}" 'matches the layout table'
      fi
  done
} | report paged layout 4

printf 'wrote %s fixture roots under %s\n' "${#FIXTURES[@]}" "${here}"
