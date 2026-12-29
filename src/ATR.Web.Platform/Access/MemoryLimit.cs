using System.Globalization;
using System.Text;

namespace ATR.Web.Platform.Access;

/// <summary>
/// The memory limit this process runs under, as its cgroup states it: a number of bytes, no limit, or not known
/// because it could not be read. A test registers its own before <c>Program.Build</c>.
/// </summary>
public sealed record MemoryLimit
{
    private MemoryLimit(long? bytes, string? readFailure)
    {
        Bytes = bytes;
        ReadFailure = readFailure;
    }

    /// <summary>The limit; null without one, and null where <see cref="ReadFailure"/> says why it is not known.</summary>
    public long? Bytes { get; }

    /// <summary>Why the limit is not known, or null.</summary>
    public string? ReadFailure { get; }

    public static MemoryLimit None { get; } = new(null, null);

    public static MemoryLimit Of(long bytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(bytes);
        return new(bytes, null);
    }

    public static MemoryLimit NotKnown(string readFailure)
    {
        ArgumentException.ThrowIfNullOrEmpty(readFailure);
        return new(null, readFailure);
    }

    /// <summary>
    /// Reads the limit from the cgroup v2 files, which the kernel enforces for this process: the smallest
    /// <c>memory.max</c> of its own cgroup and of each ancestor, since cgroup v2 has no file for the limit that results
    /// from them. The limit the garbage collector reports is not used: it is a share of this one that a setting of the
    /// runtime changes.
    /// <para>The hierarchy's root and a cgroup without the memory controller do not have the file, so a missing file is
    /// a cgroup without a limit. Any other failure leaves the limit not known, whatever the files read before it said:
    /// a file or a cgroup's directory that cannot be read, a file past its size bound, and content out of its form.
    /// </para>
    /// <para><paramref name="root"/> is the directory that holds <c>proc</c> and <c>sys</c>.</para>
    /// </summary>
    internal static MemoryLimit Read(string root = "/")
    {
        try
        {
            var cgroup = ParseMembership(ReadText(Path.Join(root, "proc/self/cgroup"), MaxMembershipBytes));
            var hierarchy = Path.Join(root, "sys/fs/cgroup");
            long? smallest = null;
            while (true)
            {
                if (ReadMemoryMax(Path.Join(hierarchy, cgroup, "memory.max")) is { } limit
                    && (smallest is null || limit < smallest))
                {
                    smallest = limit;
                }

                if (cgroup == "/")
                {
                    return smallest is { } bytes ? Of(bytes) : None;
                }

                cgroup = cgroup[..Math.Max(1, cgroup.LastIndexOf('/'))];
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or FormatException)
        {
            return NotKnown(exception.Message);
        }
    }

    // A cgroup v1 host has a line for each controller, and a cgroup's path is at most 4096 bytes.
    private const int MaxMembershipBytes = 16 * 1024;

    // A 64-bit number and a line feed.
    private const int MaxMemoryMaxBytes = 32;

    /// <summary>The path of the process's cgroup in the v2 hierarchy, from the line <c>0::&lt;path&gt;</c>. Throws
    /// <see cref="FormatException"/> without that line, as on a cgroup v1 host, whose limits are not read, and for
    /// a path that is not absolute or has an empty, <c>.</c> or <c>..</c> segment: the kernel writes <c>..</c> for
    /// a cgroup outside the process's cgroup namespace.</summary>
    internal static string ParseMembership(string text)
    {
        const string Unified = "0::";
        var membership = text.Split('\n').FirstOrDefault(line => line.StartsWith(Unified, StringComparison.Ordinal))
            ?? throw new FormatException("/proc/self/cgroup names no cgroup v2");
        var path = membership[Unified.Length..];
        return path == "/"
            || (path.StartsWith('/') && path[1..].Split('/').All(segment => segment is not ("" or "." or "..")))
                ? path
                : throw new FormatException("/proc/self/cgroup names a cgroup outside the hierarchy");
    }

    /// <summary>A cgroup's own limit from the text of its <c>memory.max</c>: decimal digits, or <c>max</c>, for which
    /// it is null, and a line feed after either. Throws <see cref="FormatException"/> for any other text.</summary>
    internal static long? ParseMemoryMax(string text)
    {
        var value = text.EndsWith('\n') ? text[..^1] : text;
        if (value == "max")
        {
            return null;
        }

        return long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var bytes)
            ? bytes
            : throw new FormatException("memory.max is neither a number of bytes nor max");
    }

    private static long? ReadMemoryMax(string path)
    {
        try
        {
            return ParseMemoryMax(ReadText(path, MaxMemoryMaxBytes));
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (FormatException exception)
        {
            throw new FormatException($"{path}: {exception.Message}", exception);
        }
    }

    // The kernel's files state a length of 0, so the text ends where a read ends and the bound is one byte past it.
    private static string ReadText(string path, int maxBytes)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 0);
        var buffer = new byte[maxBytes + 1];
        var length = file.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        return length <= maxBytes
            ? Encoding.UTF8.GetString(buffer, 0, length)
            : throw new FormatException($"{path} is longer than {maxBytes} bytes");
    }
}
