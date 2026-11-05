using System.ComponentModel.DataAnnotations;

namespace ATR.WebUI.ServiceInterface.Records;

/// <summary>Configuration section <c>Snapshots</c>.</summary>
public sealed class SnapshotsOptions
{
    public const string Section = "Snapshots";

    /// <summary>The absolute path of the directory that holds <c>current</c> and <c>runs/</c>.</summary>
    [Required]
    public string Root { get; set; } = "";

    /// <summary>A report whose run started longer ago than this reads as <c>stale</c>; three timer intervals by
    /// default, so one missed run does not mark it.</summary>
    public TimeSpan StaleAfter { get; set; } = TimeSpan.FromMinutes(45);
}
