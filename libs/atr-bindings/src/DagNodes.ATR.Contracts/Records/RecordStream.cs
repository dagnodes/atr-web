// SPDX-License-Identifier: MIT
// Adapted from the reference reader in tools-agent-tools-restricted, docs/system/record-streams.md. The rules are
// those of ai-tools-records(5), FIELD ENCODING and ITEMS; tests/vectors/vectors.json of this library holds the answers
// the page's own Python decoder gives, and RecordStreamTests replays them.
using System.Text;

namespace DagNodes.ATR.Contracts.Records;

/// <summary>The field encoding and item rules of <c>ai-tools-records(5)</c>. Each method throws
/// <see cref="FormatException"/> on input the rules reject; the message names the rule, never the input.</summary>
#pragma warning disable CA1711 // "record stream" is the page's name for what this reads; the suffix claims no System.IO.Stream
public static class RecordStream
#pragma warning restore CA1711
{
    /// <summary>The columns every stream's header holds, in the order a producer writes them.</summary>
    public static IReadOnlyList<string> CanonicalColumns { get; } =
    [
        "observed-at", "occurred-at", "code", "record-id", "severity", "finding",
        "subject-type", "operator", "item", "subject", "detail",
    ];

    /// <summary>Returns one stream's rows as column-name-to-bytes maps, in stream order. A 0-byte stream and a
    /// header-only stream both have no rows. A column after the canonical set is kept.</summary>
    public static List<Dictionary<string, byte[]>> Read(ReadOnlySpan<byte> data)
    {
        var rows = new List<Dictionary<string, byte[]>>();
        if (data.IsEmpty)
        {
            return rows;
        }

        if (data[^1] != (byte)'\n')
        {
            throw new FormatException("truncated final line");
        }

        // Each line and each cell is read where it lies in the stream, and not copied first.
        var body = data[..^1];
        string[]? header = null;
        foreach (var line in body.Split((byte)'\n'))
        {
            if (header is null)
            {
                header = ReadHeader(body[line]);
                continue;
            }

            rows.Add(ReadRow(body[line], header));
        }

        return rows;
    }

    private static string[] ReadHeader(ReadOnlySpan<byte> line)
    {
        var header = new string[line.Count((byte)'\t') + 1];
        var index = 0;
        foreach (var cell in line.Split((byte)'\t'))
        {
            // The range check also rejects a CR, so a header written with CRLF line ends is not a header.
            if (line[cell].ContainsAnyExceptInRange((byte)0x20, (byte)0x7e))
            {
                throw new FormatException("no header");
            }

            header[index++] = Encoding.ASCII.GetString(line[cell]);
        }

        if (header.Distinct(StringComparer.Ordinal).Count() != header.Length)
        {
            throw new FormatException("duplicate column");
        }

        if (CanonicalColumns.Any(column => !header.Contains(column, StringComparer.Ordinal)))
        {
            throw new FormatException("missing canonical column");
        }

        return header;
    }

    private static Dictionary<string, byte[]> ReadRow(ReadOnlySpan<byte> line, string[] header)
    {
        if (line.Count((byte)'\t') + 1 != header.Length)
        {
            throw new FormatException("field count differs from the header");
        }

        var row = new Dictionary<string, byte[]>(header.Length, StringComparer.Ordinal);
        var index = 0;
        foreach (var cell in line.Split((byte)'\t'))
        {
            row[header[index++]] = DecodeField(line[cell]);
        }

        return row;
    }

    /// <summary>Returns the bytes one field encodes.</summary>
    public static byte[] DecodeField(ReadOnlySpan<byte> field)
    {
        if (field.ContainsAnyExceptInRange((byte)0x20, (byte)0x7e))
        {
            throw new FormatException("raw byte outside 0x20-0x7e");
        }

        if (!field.Contains((byte)'\\'))
        {
            return field.ToArray();
        }

        var output = new List<byte>(field.Length);
        for (var i = 0; i < field.Length; i++)
        {
            if (field[i] != (byte)'\\')
            {
                output.Add(field[i]);
                continue;
            }

            if (i + 1 >= field.Length)
            {
                throw new FormatException("truncated escape");
            }

            switch (field[++i])
            {
                case (byte)'\\': output.Add((byte)'\\'); break;
                case (byte)'t': output.Add((byte)'\t'); break;
                case (byte)'n': output.Add((byte)'\n'); break;
                case (byte)'r': output.Add((byte)'\r'); break;
                case (byte)'x':
                    if (i + 2 >= field.Length || !IsLowerHex(field[i + 1]) || !IsLowerHex(field[i + 2]))
                    {
                        throw new FormatException("unknown or truncated escape");
                    }

                    var value = (byte)((HexValue(field[i + 1]) << 4) | HexValue(field[i + 2]));
                    if (value == 0 || value is >= 0x20 and <= 0x7e || value is 0x09 or 0x0a or 0x0d)
                    {
                        throw new FormatException("escape for a byte with a shorter form");
                    }

                    output.Add(value);
                    i += 2;
                    break;
                default: throw new FormatException("unknown escape");
            }
        }

        return [.. output];
    }

    /// <summary>Returns the components of an item field as it arrives on the wire; the empty field is the empty
    /// list.</summary>
    public static List<byte[]> DecodeItem(ReadOnlySpan<byte> field) => SplitItem(DecodeField(field));

    /// <summary>Returns the components of an item field that <see cref="Read"/> has already decoded once.</summary>
    public static List<byte[]> SplitItem(ReadOnlySpan<byte> decoded)
    {
        if (decoded.IsEmpty)
        {
            return [];
        }

        var parts = new List<byte[]>(decoded.Count((byte)'\t') + 1);
        foreach (var part in decoded.Split((byte)'\t'))
        {
            parts.Add(DecodeField(decoded[part]));
        }

        if (parts.Any(part => part.Length == 0))
        {
            throw new FormatException("empty item component");
        }

        return parts;
    }

    private static bool IsLowerHex(byte b) => b is >= (byte)'0' and <= (byte)'9' or >= (byte)'a' and <= (byte)'f';

    private static int HexValue(byte b) => b <= (byte)'9' ? b - '0' : b - 'a' + 10;
}
