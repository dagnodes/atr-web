#!/usr/bin/env bash
# SPDX-License-Identifier: MIT
# Writes tests/vectors/vectors.json: the answers the reference decoder of ai-tools-records(5) gives over the inputs
# ATR's tests/unit/records.sh drives through it, plus the cases this backend adds. RecordStreamTests replays the file,
# so the C# reader is held to the page's own decoder and not to a second reading of its prose.
#
#   tests/vectors/generate.sh /path/to/tools-agent-tools-restricted
#
# The decoder is the block between the page's records-decoder-begin and -end markers, rendered by groff under a .TH of
# its own and dedented, as records.sh renders it. Each input is hex in the JSON, so a raw tab, a CR or a byte that is
# not UTF-8 survives the file; an answer of null is a rejection. Requires groff, python3 and git.
set -euo pipefail

[[ $# -eq 1 ]] || { printf 'usage: %s ATR_CHECKOUT\n' "$0" >&2; exit 2; }
atr="$(cd "$1" && pwd)"
page="${atr}/src/usr/local/share/man/man5/ai-tools-records.5"
out="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/vectors.json"
for tool in groff python3 git; do
    command -v "${tool}" >/dev/null || { printf 'generate.sh: %s is not installed\n' "${tool}" >&2; exit 1; }
done
[[ -r "${page}" ]] || { printf 'generate.sh: %s is not readable\n' "${page}" >&2; exit 1; }
[[ "$(grep -c '^\.\\" records-decoder-begin$' "${page}")" == 1 && "$(grep -c '^\.\\" records-decoder-end$' "${page}")" == 1 ]] \
    || { printf 'generate.sh: %s does not carry exactly one marked decoder block\n' "${page}" >&2; exit 1; }

work="$(mktemp -d)"
trap 'rm -rf "${work}"' EXIT
{
    printf '.TH RECORDS-DECODER 5 "" "" ""\n'
    awk '/^\.\\" records-decoder-begin$/{f=1; next} /^\.\\" records-decoder-end$/{f=0} f' "${page}"
} > "${work}/decoder.roff"
groff -man -Tascii -P-cbou "${work}/decoder.roff" > "${work}/decoder.rendered"

commit="$(git -C "${atr}" rev-parse HEAD)"
page_sha256="$(sha256sum "${page}" | cut -d' ' -f1)"

python3 -I - "${work}/decoder.rendered" "${out}" "${commit}" "${page_sha256}" <<'EOF'
import json, sys, textwrap

rendered, out, commit, page_sha256 = sys.argv[1:]
lines = [l for l in open(rendered).read().splitlines(True) if 'RECORDS-DECODER(5)' not in l]
source = textwrap.dedent(''.join(lines))
if 'def decode_field' not in source or 'def read_stream' not in source:
    sys.exit('generate.sh: the rendered decoder does not define decode_field and read_stream')
ns = {}
exec(source, ns)


def answer(fn, data):
    try:
        return fn(data), None
    except ValueError as e:
        return None, str(e)


# Fields: the 255 known answers records.sh writes from the page's three rules, then its decoder fixtures.
fields = []
for b in range(1, 256):
    if b == 0x5c:
        e = b'\\\\'
    elif b in (0x09, 0x0a, 0x0d):
        e = {0x09: b'\\t', 0x0a: b'\\n', 0x0d: b'\\r'}[b]
    elif 0x20 <= b <= 0x7e:
        e = bytes([b])
    else:
        e = b'\\x%02x' % b
    fields.append(e)
fields += [b'\\x41', b'\\x0a', b'\\x09', b'\\x0d', b'\\x00', b'\\xC3', b'\\xc', b'\\x', b'\\q', b'a\\',
           b'a\\tb\\\\c\\xc3\\xa9', b'plain', b'', b'a\\\\\\\\b', b'a\tb', b'\x01', b'\x1b[31m', 'café'.encode()]

# Items, as the field arrives on the wire: the page's ITEMS table, then the rejections the framing implies.
items = [b'', b'key', b'a\\\\tb\\tc', b'a\\tb\\\\tc', b'hooks\\tx', b'caf\\\\xc3', b'\\t', b'a\\t', b'\\ta',
         b'a\\\\q', b'a\tb']

H = b'observed-at\toccurred-at\tcode\trecord-id\tseverity\tfinding\tsubject-type\toperator\titem\tsubject\tdetail'
ROW = b't\t\tc\ti\t%s\tf\tfile\top\t\t/p\td\n'
streams = [
    # records.sh, "the reader rules over a whole stream"
    ('empty stdout is the clean result', b''),
    ('an appended unknown column is kept', H + b'\textra\nt\t\tc\ti\tinfo\tf\tfile\top\t\t/p\td\tx\n'),
    ('a missing canonical column rejects the stream', H.replace(b'\tdetail', b'') + b'\nt\t\tc\ti\tinfo\tf\tfile\top\t\t/p\n'),
    ('a duplicate column rejects the stream', H + b'\tcode\n'),
    ('a first row that is not a header rejects the stream', b'x\ty\tz\n'),
    ("a row whose field count differs from the header's rejects the stream", H + b'\na\tb\n'),
    ('a truncated final line rejects the stream', H),
    ('leading, adjacent and trailing empty fields keep their positions', H + b'\n\t\t\tr\tinfo\t\t\t\t\t\t\n'),
    ('a raw byte in a row rejects the row', H + b'\nt\t\tc\ti\tinfo\tf\tfile\top\t\t/p\x01\td\n'),
    ('an unknown severity reads as attention', H + b'\n' + ROW % b'weird'),
    ('a known unreadable wins over an unknown severity', H + b'\n' + ROW % b'weird' + ROW % b'unreadable'),
    # added by this backend
    ('a header-only stream has no rows', H + b'\n'),
    ('a CR in the header rejects the stream', H + b'\r\n'),
    ('a CR at the end of a row rejects the row', H + b'\n' + ROW[:-1] + b'\r\n'),
    ('a blank line after the header rejects the stream', H + b'\n\n'),
    ('a lone line feed rejects the stream', b'\n'),
    ('a non-UTF-8 operator decodes to its bytes', H + b'\nt\t\tc\ti\tinfo\tf\tfile\top\\xff\t\t/p\td\n'),
    ('a non-UTF-8 item component decodes to its bytes', H + b'\nt\t\tc\ti\tinfo\tf\tfile\top\tcaf\\\\xc3\\tk\t/p\td\n'),
    ('a subject holding a tab and a line feed decodes to its bytes', H + b'\nt\t\tc\ti\tok\tf\tfile\t\t\t/a\\tb\\nc\td\n'),
    ('an attention row and an ok row fold to 4', H + b'\n' + ROW % b'ok' + ROW % b'attention'),
    ('ok and info rows fold to 0', H + b'\n' + ROW % b'ok' + ROW % b'info'),
]


def hex_or_none(value):
    return None if value is None else value.hex()


doc = {
    'provenance': {
        'decoder': 'ai-tools-records(5), the block between records-decoder-begin and records-decoder-end',
        'inputs': 'tests/unit/records.sh known answers and stream cases, plus the cases this backend adds',
        'atrCommit': commit,
        'pageSha256': page_sha256,
        'generator': 'tests/vectors/generate.sh',
        'encoding': 'every input and output is hex; a null output is a rejection',
    },
    'fields': [],
    'items': [],
    'streams': [],
}
for f in fields:
    value, error = answer(ns['decode_field'], f)
    doc['fields'].append({'input': f.hex(), 'output': hex_or_none(value), 'error': error})
for f in items:
    value, error = answer(ns['decode_item'], f)
    doc['items'].append({'input': f.hex(),
                         'components': None if value is None else [c.hex() for c in value], 'error': error})
for label, data in streams:
    rows, error = answer(ns['read_stream'], data)
    doc['streams'].append({
        'label': label,
        'input': data.hex(),
        'rows': None if rows is None else [{k: v.hex() for k, v in row.items()} for row in rows],
        'exit': None if rows is None else ns['exit_status'](rows),
        'error': error,
    })
with open(out, 'w') as handle:
    json.dump(doc, handle, indent=1, sort_keys=False)
    handle.write('\n')
print('wrote %s: %d fields, %d items, %d streams' % (out, len(doc['fields']), len(doc['items']), len(doc['streams'])))
EOF
