namespace ATR.WebUI.ServiceModel.Types;

/// <summary>What one saved report says about the host. Every verdict is a successful response.</summary>
public enum AtrVerdict
{
    /// <summary>Exit 0.</summary>
    Clean,

    /// <summary>Exit 4: findings need attention.</summary>
    Attention,

    /// <summary>Exit 5: the reading could not be made in full.</summary>
    Unreadable,

    /// <summary>Exit 2: the collector invoked the command wrongly.</summary>
    Usage,

    /// <summary>Exit 1 or any exit status not listed here.</summary>
    Failed,

    /// <summary>No snapshot holds this report.</summary>
    NotCollected,

    /// <summary>The saved files break their contract; <c>errorCode</c> names how.</summary>
    Malformed,
}
