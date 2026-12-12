using System.ComponentModel.DataAnnotations;

namespace ATR.WebUI.ServiceInterface.Access;

/// <summary>Configuration section <c>Session</c>: how long a browser stays signed in.</summary>
public sealed class SessionLifetimeOptions
{
    public const string Section = "Session";

    /// <summary>A session no request used for this many days has ended. A request in the second half of the
    /// timeout renews the cookie, so a browser in use stays signed in.</summary>
    [Range(1, 3650)]
    public int IdleTimeoutDays { get; set; } = 30;

    /// <summary>A session ends this many days after its sign-in, however much it was used: the bound on a stolen
    /// cookie that is kept in use. Not below <see cref="IdleTimeoutDays"/>.</summary>
    [Range(1, 3650)]
    public int AbsoluteLifetimeDays { get; set; } = 90;
}
