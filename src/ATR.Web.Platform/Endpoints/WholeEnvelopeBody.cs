using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace ATR.Web.Platform.Endpoints;

/// <summary>
/// The serialized envelope of a success: the bytes <c>JsonSerializer.SerializeToUtf8Bytes</c> gives, held as
/// segments of <see cref="SegmentBytes"/> in memory that belongs to the request alone, so what the service holds
/// for its answers grows with the requests it answers at one time (<c>ConcurrencyLimit</c>) and with no other
/// number.
/// <para>The serializer's own way rents its buffers from <c>ArrayPool.Shared</c>: the output, which doubles to
/// the next power of two, and for each string a buffer of six characters for each of its characters. That pool
/// keeps a returned array for the thread that returned it, so after answers of several MiB each thread of the
/// thread pool can hold arrays of that size, as many as the host has processors and more. Here the output is
/// arrays of the garbage collector's, and a long string value is written in segments, so for the values of
/// a report, which are where an answer's length is, no array is as large as the runtime keeps apart as a large
/// object and no buffer larger than a segment's is rented. A write the serializer makes in one piece has an
/// array of its own size where it needs more than <see cref="SegmentBytes"/>: a dictionary's key, or a string
/// a converter of a type writes itself.</para>
/// </summary>
internal sealed class WholeEnvelopeBody : IBufferWriter<byte>
{
    /// <summary>The size of an array of the body; one write of the serializer that needs more has an array of
    /// its own size.</summary>
    internal const int SegmentBytes = 64 * 1024;

    /// <summary>The characters of a string written in one call. A longer string is written in segments of this
    /// many: to escape one the writer rents six times as many characters at the most, an array of 24 KiB, which
    /// is what the shared pool then keeps for a thread in place of one sized by the whole string.</summary>
    internal const int SegmentCharacters = 2048;

    // The application's options and the converter below, made once for each options instance, which is made
    // read-only then: a later change to it would not reach the copy. The application's own options do not take
    // the converter: the OpenAPI document reads them, and describes a type that has a converter of the
    // application's without its schema.
    private static readonly ConditionalWeakTable<JsonSerializerOptions, JsonSerializerOptions> SegmentingOptions = [];

    private readonly List<ReadOnlyMemory<byte>> _segments = [];
    private byte[] _currentSegment = [];
    private int _bytesWrittenInSegment;

    private WholeEnvelopeBody()
    {
    }

    /// <summary>The body's bytes, in order.</summary>
    public IReadOnlyList<ReadOnlyMemory<byte>> Segments => _segments;

    public long Length { get; private set; }

    public static WholeEnvelopeBody Serialize<TEnvelope>(TEnvelope envelope, JsonSerializerOptions options)
    {
        var segmenting = SegmentingOptions.GetValue(options, static source =>
        {
            source.MakeReadOnly(populateMissingResolver: true);
            var copy = new JsonSerializerOptions(source);
            copy.Converters.Add(new SegmentedStringConverter());
            return copy;
        });
        var body = new WholeEnvelopeBody();
        using (var writer = new Utf8JsonWriter(body, new JsonWriterOptions
        {
            Encoder = options.Encoder,
            Indented = options.WriteIndented,
            IndentCharacter = options.IndentCharacter,
            IndentSize = options.IndentSize,
            NewLine = options.NewLine,
            MaxDepth = options.MaxDepth,
            // As the serializer's own writer has it: the serializer writes a well-formed document.
            SkipValidation = true,
        }))
        {
            JsonSerializer.Serialize(writer, envelope, segmenting);
        }

        body.CommitCurrentSegment();
        return body;
    }

    public void Advance(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, _currentSegment.Length - _bytesWrittenInSegment);
        _bytesWrittenInSegment += count;
        Length += count;
    }

    public Memory<byte> GetMemory(int sizeHint = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(sizeHint);
        if (_currentSegment.Length - _bytesWrittenInSegment < Math.Max(sizeHint, 1))
        {
            CommitCurrentSegment();
            _currentSegment = GC.AllocateUninitializedArray<byte>(Math.Max(sizeHint, SegmentBytes));
        }

        return _currentSegment.AsMemory(_bytesWrittenInSegment);
    }

    public Span<byte> GetSpan(int sizeHint = 0) => GetMemory(sizeHint).Span;

    private void CommitCurrentSegment()
    {
        if (_bytesWrittenInSegment > 0)
        {
            _segments.Add(_currentSegment.AsMemory(0, _bytesWrittenInSegment));
        }

        _currentSegment = [];
        _bytesWrittenInSegment = 0;
    }

    /// <summary>Writes a string value as the serializer does, a long one in segments. The writer carries the first
    /// half of a surrogate pair that a segment's end divides over to the next segment, so the bytes are those of
    /// one write wherever a segment ends. Reading, and a string as a dictionary's key, which the options' key
    /// policy names, are the serializer's own converter's.</summary>
    private sealed class SegmentedStringConverter : JsonConverter<string>
    {
        private static readonly JsonConverter<string?> BuiltIn = JsonMetadataServices.StringConverter;

        public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            BuiltIn.Read(ref reader, typeToConvert, options);

        public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options)
        {
            var remainingChars = value.AsSpan();
            if (remainingChars.Length <= SegmentCharacters)
            {
                writer.WriteStringValue(remainingChars);
                return;
            }

            while (remainingChars.Length > SegmentCharacters)
            {
                writer.WriteStringValueSegment(remainingChars[..SegmentCharacters], isFinalSegment: false);
                remainingChars = remainingChars[SegmentCharacters..];
            }

            writer.WriteStringValueSegment(remainingChars, isFinalSegment: true);
        }

        public override string ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert,
            JsonSerializerOptions options) => BuiltIn.ReadAsPropertyName(ref reader, typeToConvert, options)!;

        public override void WriteAsPropertyName(Utf8JsonWriter writer, string value, JsonSerializerOptions options) =>
            BuiltIn.WriteAsPropertyName(writer, value, options);
    }
}
