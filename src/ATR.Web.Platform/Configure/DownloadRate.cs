using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Options;

namespace ATR.Web.Platform.Configure;

/// <summary>Configuration section <c>Download</c>.</summary>
internal sealed class DownloadOptions
{
    public const string Section = "Download";

    /// <summary>The slowest a client may take an answer, in kbit/s (1000 bits a second). The default is a quarter of
    /// 1 Mbit/s, so a mobile line at megabit speeds reads the largest answer. A lower value lets a client on
    /// a slower line finish and keep its place among the requests answered at one time for longer. It is the one limit
    /// of the listener that is a setting, and its range is the code's.</summary>
    [Range(16, 100_000)]
    public int MinKbitPerSecond { get; set; } = 256;
}

/// <summary>
/// The rate a client takes an answer at, or its connection is closed, so a client that stopped reading does not keep
/// the answer in memory and its place among the requests answered at one time (<c>ConcurrencyLimit</c>). It is resolved
/// once, and the two that apply it take it from here: Kestrel gives one write of n bytes the longer of n at this rate
/// and <see cref="GracePeriod"/>, and a success, which is written in parts, has <see cref="GetSendTimeout"/> of its
/// whole length (<c>WholeEnvelopeResult</c>).
/// </summary>
internal sealed class DownloadRate(IOptions<DownloadOptions> options)
{
    private const int BytesPerKbit = 1000 / 8;

    /// <summary>What an answer has at the least, whatever its size and the rate: a line that loses its signal for some
    /// seconds keeps a short answer. At the default rate it is the time of 960,000 bytes.</summary>
    public static readonly TimeSpan GracePeriod = TimeSpan.FromSeconds(30);

    public int KbitPerSecond { get; } = options.Value.MinKbitPerSecond;

    public int BytesPerSecond => KbitPerSecond * BytesPerKbit;

    /// <summary>The time an answer of <paramref name="bytes"/> bytes has to be sent: its length at
    /// <see cref="BytesPerSecond"/>, and <see cref="GracePeriod"/> at the least.</summary>
    public TimeSpan GetSendTimeout(long bytes)
    {
        var transferDuration = TimeSpan.FromSeconds((double)bytes / BytesPerSecond);
        return transferDuration > GracePeriod ? transferDuration : GracePeriod;
    }

    /// <summary>The same rate and grace period as Kestrel takes them.</summary>
    public MinDataRate ToMinDataRate() => new(BytesPerSecond, GracePeriod);
}
