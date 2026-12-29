using System.ComponentModel.DataAnnotations;

namespace ATR.Web.Platform.Configure;

/// <summary>Configuration section <c>LogFile</c>.</summary>
internal sealed class LogFileOptions
{
    public const string Section = "LogFile";

    /// <summary>The directory of the log files, an absolute path of a directory that exists; empty for no file. It has
    /// no default: the unit that makes the directory writable names it beside that, so a run without the unit writes
    /// none.</summary>
    public string Directory { get; set; } = "";

    /// <summary>The files kept, the current one included. A day has more than one where a file reached
    /// <see cref="MaxFileMiB"/>.</summary>
    [Range(1, 3650)]
    public int RetainedFiles { get; set; } = 31;

    /// <summary>The size at which a day's file continues in another. It is a threshold: the sink looks at the size before
    /// it writes an event, so a file passes it by its last event at the most
    /// (<see cref="GuardedEventFormatter.MaxEventBytes"/>).</summary>
    [Range(1, 1024)]
    public int MaxFileMiB { get; set; } = 50;
}
