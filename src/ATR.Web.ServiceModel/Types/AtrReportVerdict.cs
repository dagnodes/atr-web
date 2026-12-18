namespace ATR.Web.ServiceModel.Types;

/// <summary>What one saved report says about the host. Every verdict is a successful response. No member is zero,
/// so a value that was never assigned names none of them, and the numbers are not ATR's exit statuses.</summary>
public enum AtrReportVerdict
{
    /// <summary>Exit 0.</summary>
    Clean = 1,

    /// <summary>Exit 4: findings need attention.</summary>
    Attention = 2,

    /// <summary>Exit 5: the reading could not be made in full.</summary>
    Unreadable = 3,

    /// <summary>Exit 2: the collector invoked the command wrongly.</summary>
    UsageError = 4,

    /// <summary>Exit 1 or any exit status not listed here.</summary>
    Failed = 5,

    /// <summary>No snapshot holds this report.</summary>
    NotCollected = 6,

    /// <summary>The saved files break their contract; <c>snapshotErrorCode</c> names how.</summary>
    Malformed = 7,
}
