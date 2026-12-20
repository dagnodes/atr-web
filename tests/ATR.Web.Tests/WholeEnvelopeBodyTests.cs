using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using ATR.Web.Platform.Endpoints;
using ATR.Web.PlatformModel.Types;
using ATR.Web.ServiceModel;
using ATR.Web.ServiceModel.Types;

namespace ATR.Web.Tests;

/// <summary>
/// The bytes of a success as <see cref="WholeEnvelopeBody"/> holds them: the serializer's own bytes for the same
/// envelope and options, whatever a string holds and wherever a segment of it ends, in arrays none of which is
/// longer than a segment.
/// </summary>
[TestFixture]
public sealed class WholeEnvelopeBodyTests
{
    private const int Segment = WholeEnvelopeBody.SegmentCharacters;
    private const string Pair = "\U0001F512";
    private static readonly DateTimeOffset At = new(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);

    private JsonSerializerOptions _options = null!;

    [OneTimeSetUp]
    public async Task ReadOptionsAsync() => _options = await TestHost.SerializerOptionsAsync().ConfigureAwait(false);

    private static byte[] Joined(WholeEnvelopeBody body)
    {
        var bytes = new byte[body.Length];
        var offset = 0;
        foreach (var segment in body.Segments)
        {
            segment.CopyTo(bytes.AsMemory(offset));
            offset += segment.Length;
        }

        Assert.That(offset, Is.EqualTo(body.Length), "the segments are the body's length");
        return bytes;
    }

    private static string Repeat(string text, int count) => new StringBuilder(text.Length * count).Insert(0, text, count).ToString();

    /// <summary>Strings by what the encoder does with them and by where a segment ends in them. A name is the
    /// test's, since a case of a megabyte does not print.</summary>
    private static IEnumerable<TestCaseData> Strings()
    {
        yield return new TestCaseData("").SetArgDisplayNames("empty");
        yield return new TestCaseData("mode 0775, the table states 0755").SetArgDisplayNames("short");
        yield return new TestCaseData(new string('a', Segment - 1)).SetArgDisplayNames("one under a segment");
        yield return new TestCaseData(new string('a', Segment)).SetArgDisplayNames("a segment");
        yield return new TestCaseData(new string('a', Segment + 1)).SetArgDisplayNames("one over a segment");
        yield return new TestCaseData(new string('a', 2 * Segment)).SetArgDisplayNames("two segments");
        yield return new TestCaseData(new string('a', (2 * Segment) + 1)).SetArgDisplayNames("one over two segments");
        yield return new TestCaseData(new string('a', 1024 * 1024)).SetArgDisplayNames("1 MiB of ASCII");
        yield return new TestCaseData(new string('\u0001', 1024 * 1024)).SetArgDisplayNames("1 MiB of U+0001");
        yield return new TestCaseData(Repeat("a\tb\r\n\"quoted\" \\ <tag> & 'it' + \u007f\u0000\u001b[31m", 4000))
            .SetArgDisplayNames("what the encoder escapes in ASCII");
        yield return new TestCaseData(Repeat("Příliš žluťoučký kůň úpěl ďábelské ódy. ", 1000)).SetArgDisplayNames("two-byte characters");
        yield return new TestCaseData(Repeat("設定ファイルを読み込めません。", 2000)).SetArgDisplayNames("three-byte characters");
        yield return new TestCaseData(Repeat("\u2028\u2029\u00a0\ufffd\ufeff", 3000)).SetArgDisplayNames("separators and U+FFFD");
        // A pair across the end of a segment, at each of its two positions, and at the end of every segment.
        yield return new TestCaseData(new string('a', Segment - 1) + Pair + "b").SetArgDisplayNames("a pair across a segment's end");
        yield return new TestCaseData(new string('a', Segment - 2) + Pair + "b").SetArgDisplayNames("a pair that ends a segment");
        yield return new TestCaseData(new string('a', Segment) + Pair + "b").SetArgDisplayNames("a pair that begins a segment");
        yield return new TestCaseData(Repeat(Pair, 3 * Segment)).SetArgDisplayNames("pairs alone");
        yield return new TestCaseData("a" + Repeat(Pair, 3 * Segment)).SetArgDisplayNames("pairs alone, one character on");
        // Text that is not UTF-16: the serializer writes U+FFFD for each half without its other.
        yield return new TestCaseData(new string('a', Segment - 1) + "\ud83d" + "b").SetArgDisplayNames("a high half that ends a segment");
        yield return new TestCaseData(new string('a', Segment) + "\udd12" + "b").SetArgDisplayNames("a low half that begins a segment");
        yield return new TestCaseData(new string('a', Segment - 1) + "\udd12\ud83d" + "b").SetArgDisplayNames("halves in the wrong order");
        yield return new TestCaseData(new string('\ud83d', 3 * Segment)).SetArgDisplayNames("high halves alone");
        yield return new TestCaseData(new string('\udd12', 3 * Segment)).SetArgDisplayNames("low halves alone");
        yield return new TestCaseData(new string('a', (2 * Segment) - 1) + "\ud83d").SetArgDisplayNames("a high half that ends the string");
    }

    private static GetAtrReportResponseDTO Detail(string text) => new()
    {
        Result = new GetAtrReportResponse
        {
            Report = new AtrReportDetail
            {
                Name = "status",
                Kind = AtrReportKind.Text,
                Verdict = AtrReportVerdict.Clean,
                Stale = false,
                SnapshotId = "20261219T100000Z",
                CollectedAt = At,
                ExitCode = 0,
                Command = "ai-tools status",
                Text = text,
                Stderr = text,
            },
        },
    };

    [TestCaseSource(nameof(Strings))]
    public void ATextReportsBytesAreTheSerializersOwn(string text)
    {
        var envelope = Detail(text);
        Assert.That(Joined(WholeEnvelopeBody.Serialize(envelope, _options)),
            Is.EqualTo(JsonSerializer.SerializeToUtf8Bytes(envelope, _options)));
    }

    /// <summary>The members a page of records has beside plain strings: a list, a nested text with its base64,
    /// an enum, a time, a number, a boolean and members that are absent.</summary>
    [TestCaseSource(nameof(Strings))]
    public void APageOfRecordsBytesAreTheSerializersOwn(string text)
    {
        var envelope = Page(text);
        Assert.That(Joined(WholeEnvelopeBody.Serialize(envelope, _options)),
            Is.EqualTo(JsonSerializer.SerializeToUtf8Bytes(envelope, _options)));
    }

    private static QueryAtrReportRecordsResponseDTO Page(string text)
    {
        AtrRecord Record(int index) => new()
        {
            ObservedAt = At,
            OccurredAt = index % 2 == 0 ? At.AddSeconds(index) : null,
            Code = "MSG-A7Z4",
            RecordId = index.ToString("x16", System.Globalization.CultureInfo.InvariantCulture),
            Severity = AtrRecordSeverity.Attention,
            SeverityRaw = index % 3 == 0 ? text : null,
            Finding = "mode-drift",
            SubjectType = "directory",
            Operator = index % 2 == 0 ? new AtrRawText { Text = "operator" } : null,
            Item = [new AtrRawText { Text = text, RawBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(text)) }],
            Subject = new AtrRawText { Text = "/opt/ai-tools/share/item-" + index },
            Detail = text,
        };
        return new QueryAtrReportRecordsResponseDTO
        {
            Result = new QueryAtrReportRecordsResponse
            {
                Report = new AtrReportSummary
                {
                    Name = "layout",
                    Kind = AtrReportKind.Records,
                    Verdict = AtrReportVerdict.Attention,
                    Stale = true,
                    Counts = new AtrRecordSeverityCounts { Ok = 1, Info = 2, Attention = 3, Unreadable = 0 },
                },
                Items = [Record(0), Record(1), Record(2)],
                Limit = 3,
                HasMore = true,
                NextCursor = "cursor",
            },
        };
    }

    /// <summary>An envelope's type holds a dictionary, whose keys the string converter writes too.</summary>
    [TestCaseSource(nameof(Strings))]
    public void ADictionarysBytesAreTheSerializersOwn(string text)
    {
        var envelope = new ErrorResponse
        {
            ResponseStatus = new ResponseStatus
            {
                ErrorCode = "Probe",
                Message = text,
                Errors = [new ResponseError { ErrorCode = "Probe", FieldName = "field", Message = text }],
                Meta = new Dictionary<string, string> { ["traceId"] = text, ["k" + text] = "value" },
            },
        };
        Assert.That(Joined(WholeEnvelopeBody.Serialize(envelope, _options)),
            Is.EqualTo(JsonSerializer.SerializeToUtf8Bytes(envelope, _options)));
    }

    /// <summary>The length of the array a segment lies in, which is what the body allocated for it: a segment
    /// can be a short part of a long array.</summary>
    private static int ArrayLength(ReadOnlyMemory<byte> segment) =>
        MemoryMarshal.TryGetArray(segment, out var array) ? array.Array!.Length : throw new InvalidOperationException();

    /// <summary>The largest detail the reader gives and a page of records with long values: no array the body
    /// allocated is longer than a segment, which is under the size the runtime keeps apart as a large object,
    /// and the arrays are full but for the room the writer asks for ahead of a string segment.</summary>
    [Test]
    public void NoArrayOfALongBodyIsLongerThanASegment()
    {
        var text = new string('\u0001', 1024 * 1024);
        var detail = WholeEnvelopeBody.Serialize(Detail(text), _options);
        var page = WholeEnvelopeBody.Serialize(Page(text), _options);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(detail.Length, Is.GreaterThan(12 * 1024 * 1024));
            Assert.That(detail.Segments.Max(ArrayLength), Is.EqualTo(WholeEnvelopeBody.SegmentBytes));
            Assert.That(page.Segments.Max(ArrayLength), Is.EqualTo(WholeEnvelopeBody.SegmentBytes));
            Assert.That(WholeEnvelopeBody.SegmentBytes, Is.LessThan(85_000), "the runtime's threshold of a large object");
            Assert.That(detail.Segments, Has.Count.LessThan(2 * detail.Length / WholeEnvelopeBody.SegmentBytes),
                "the arrays are more than half full");
        }
    }

    /// <summary>A dictionary's key is one write of the serializer, whatever its length, so the body gives it an
    /// array of the size the writer asks for. No value of a report is written so.</summary>
    [Test]
    public void AWriteInOnePieceHasAnArrayOfItsOwnSize()
    {
        var envelope = new ErrorResponse
        {
            ResponseStatus = new ResponseStatus
            {
                ErrorCode = "Probe",
                Meta = new Dictionary<string, string> { [new string('k', 200_000)] = "value" },
            },
        };
        var body = WholeEnvelopeBody.Serialize(envelope, _options);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Joined(body), Is.EqualTo(JsonSerializer.SerializeToUtf8Bytes(envelope, _options)));
            Assert.That(body.Segments.Max(ArrayLength), Is.GreaterThan(200_000));
        }
    }

    /// <summary>The options' policy for a dictionary's keys names them here as in the serializer. The
    /// application's options do not set one; the body does not depend on that.</summary>
    [Test]
    public void ADictionarysKeysTakeTheOptionsPolicy()
    {
        var options = new JsonSerializerOptions(_options) { DictionaryKeyPolicy = JsonNamingPolicy.CamelCase };
        var envelope = new ErrorResponse
        {
            ResponseStatus = new ResponseStatus
            {
                ErrorCode = "Probe",
                Meta = new Dictionary<string, string> { ["KeyName"] = "Value" },
            },
        };
        var bytes = Joined(WholeEnvelopeBody.Serialize(envelope, options));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(bytes, Is.EqualTo(JsonSerializer.SerializeToUtf8Bytes(envelope, options)));
            Assert.That(Encoding.UTF8.GetString(bytes), Does.Contain("\"keyName\":\"Value\""));
        }
    }

    /// <summary>The body serializes with a copy of the options it was first given, so it makes those options
    /// read-only: a later change is refused where it is made, and does not go unseen by the copy.</summary>
    [Test]
    public void TheOptionsAreReadOnlyOnceABodyWasSerializedWithThem()
    {
        var options = new JsonSerializerOptions(_options);
        WholeEnvelopeBody.Serialize(Detail("text"), options);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(options.IsReadOnly, Is.True);
            Assert.That(() => options.PropertyNamingPolicy = null, Throws.InvalidOperationException);
        }
    }

    /// <summary>The application's own options, which the OpenAPI document reads, do not take the converter.</summary>
    [Test]
    public void TheApplicationsOptionsKeepTheirConverters()
    {
        var converters = _options.Converters.Count;
        WholeEnvelopeBody.Serialize(Detail("text"), _options);
        Assert.That(_options.Converters, Has.Count.EqualTo(converters));
    }
}
