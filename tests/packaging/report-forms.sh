# SPDX-License-Identifier: MIT
# shellcheck shell=bash
# The forms a report's directory takes on a host, which packaging/atr-web-collector.sh acts on and the
# get_collection_state of packaging/install.sh names, sourced by tests/packaging/collector.sh and
# tests/packaging/install.sh so that both scripts are checked against the same trees:
#
#   make_report_form <snapshot root> <report> <form>
#
# REPORT_FORMS gives each form its state: `uncollected`, no capture, which the collector starts; `collected`, which it
# publishes over; `damaged`, which it refuses and leaves as it is. A form's captures are FORM_OLDER, FORM_NEWER and
# FORM_NEWEST, ids before 2026-11-05T12:30:00Z, the clock of the collector's suite. What a form keeps outside the
# report's directory is under <snapshot root>/elsewhere/<report>.

# The suites read these, which ShellCheck does not see in this file alone.
# shellcheck disable=SC2034
readonly FORM_OLDER=20261105T120000Z FORM_NEWER=20261105T121000Z FORM_NEWEST=20261105T122000Z
# shellcheck disable=SC2034
declare -rA REPORT_FORMS=(
    [absent]=uncollected
    [empty]=uncollected
    [partial-only]=uncollected
    [current]=collected
    [newer-than-current]=collected
    [stale-swap-link]=collected
    [unrelated-dot-entries]=collected
    [two-newer-than-current]=damaged
    [captures-without-current]=damaged
    [dangling-current]=damaged
    [current-line-feed]=damaged
    [current-line-feeds]=damaged
    [current-not-an-id]=damaged
    [current-slash]=damaged
    [current-dot-slash]=damaged
    [current-path]=damaged
    [current-file]=damaged
    [current-directory]=damaged
    [current-to-link]=damaged
    [swap-directory]=damaged
    [swap-file]=damaged
    [report-link]=damaged
    [report-file]=damaged
)

# make_form_capture <report directory> <id>: a capture directory holding a meta.
make_form_capture() {
    mkdir -p "$1/$2"
    printf 'STARTED_AT=x\n' > "$1/$2/meta"
}

# make_report_form <snapshot root> <report> <form>: reports/<report> in that form, under a root that holds reports/.
make_report_form() {
    local dir="$1/reports/$2" elsewhere="$1/elsewhere/$2"
    mkdir -p "$1/reports" "${elsewhere}"
    case "$3" in
        absent) ;;
        empty) mkdir "${dir}" ;;
        partial-only) mkdir -p "${dir}/.partial-${FORM_NEWER}" ;;
        current)
            make_form_capture "${dir}" "${FORM_OLDER}"
            ln -s "${FORM_OLDER}" "${dir}/current"
            ;;
        # A run that stopped between its rename and its swap.
        newer-than-current)
            make_form_capture "${dir}" "${FORM_OLDER}"
            make_form_capture "${dir}" "${FORM_NEWER}"
            ln -s "${FORM_OLDER}" "${dir}/current"
            ;;
        # A run that stopped after it made the link of its swap, before its renames.
        stale-swap-link)
            make_form_capture "${dir}" "${FORM_OLDER}"
            ln -s "${FORM_OLDER}" "${dir}/current"
            ln -s "${FORM_NEWER}" "${dir}/.current.tmp"
            ;;
        # Beside what a stopped run left, entries the collector never writes: a directory and a file whose names
        # begin as its own do, and a link that has the form of a stopped run's directory.
        unrelated-dot-entries)
            make_form_capture "${dir}" "${FORM_OLDER}"
            ln -s "${FORM_OLDER}" "${dir}/current"
            mkdir "${dir}/.partial-${FORM_NEWER}" "${dir}/.pruned-${FORM_NEWEST}" "${dir}/.partial-backup"
            printf 'notes\n' > "${dir}/.pruned-notes"
            ln -s "${FORM_OLDER}" "${dir}/.partial-${FORM_NEWEST}"
            ;;
        two-newer-than-current)
            make_form_capture "${dir}" "${FORM_OLDER}"
            make_form_capture "${dir}" "${FORM_NEWER}"
            make_form_capture "${dir}" "${FORM_NEWEST}"
            ln -s "${FORM_OLDER}" "${dir}/current"
            ;;
        captures-without-current) make_form_capture "${dir}" "${FORM_OLDER}" ;;
        dangling-current)
            make_form_capture "${dir}" "${FORM_OLDER}"
            ln -s "${FORM_NEWER}" "${dir}/current"
            ;;
        # An id and a line feed, and three, which a command substitution would drop: the link dangles, and the
        # capture newer than the id it seems to name is not a stopped run's.
        current-line-feed | current-line-feeds)
            make_form_capture "${dir}" "${FORM_OLDER}"
            make_form_capture "${dir}" "${FORM_NEWER}"
            if [[ "$3" == current-line-feed ]]; then
                ln -s "${FORM_OLDER}"$'\n' "${dir}/current"
            else
                ln -s "${FORM_OLDER}"$'\n\n\n' "${dir}/current"
            fi
            ;;
        current-not-an-id)
            make_form_capture "${dir}" not-an-id
            ln -s not-an-id "${dir}/current"
            ;;
        current-slash)
            make_form_capture "${dir}" "${FORM_OLDER}"
            ln -s "${FORM_OLDER}/" "${dir}/current"
            ;;
        current-dot-slash)
            make_form_capture "${dir}" "${FORM_OLDER}"
            ln -s "./${FORM_OLDER}" "${dir}/current"
            ;;
        current-path)
            make_form_capture "${dir}" "${FORM_OLDER}"
            ln -s "${dir}/${FORM_OLDER}" "${dir}/current"
            ;;
        current-file)
            make_form_capture "${dir}" "${FORM_OLDER}"
            printf '%s\n' "${FORM_OLDER}" > "${dir}/current"
            ;;
        current-directory)
            make_form_capture "${dir}" "${FORM_OLDER}"
            mkdir "${dir}/current"
            ;;
        # The id is a link to a capture directory elsewhere, not a capture directory of the report.
        current-to-link)
            make_form_capture "${elsewhere}" "${FORM_OLDER}"
            mkdir "${dir}"
            ln -s "${elsewhere}/${FORM_OLDER}" "${dir}/${FORM_OLDER}"
            ln -s "${FORM_OLDER}" "${dir}/current"
            ;;
        swap-directory | swap-file)
            make_form_capture "${dir}" "${FORM_OLDER}"
            ln -s "${FORM_OLDER}" "${dir}/current"
            if [[ "$3" == swap-directory ]]; then
                mkdir "${dir}/.current.tmp"
            else
                printf '%s\n' "${FORM_OLDER}" > "${dir}/.current.tmp"
            fi
            ;;
        # A report directory of the collected form, reached through a link.
        report-link)
            make_form_capture "${elsewhere}" "${FORM_OLDER}"
            ln -s "${FORM_OLDER}" "${elsewhere}/current"
            ln -s "${elsewhere}" "${dir}"
            ;;
        report-file) printf 'not a directory\n' > "${dir}" ;;
        *)
            printf 'make_report_form: unknown form %s\n' "$3" >&2
            return 1
            ;;
    esac
}
