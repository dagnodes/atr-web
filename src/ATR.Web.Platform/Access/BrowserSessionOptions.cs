using System.ComponentModel.DataAnnotations;

namespace ATR.Web.Platform.Access;

/// <summary>Configuration section <c>Session</c>: the host name a browser signs in on, and how long it stays
/// signed in.</summary>
public sealed class BrowserSessionOptions
{
    public const string Section = "Session";

    /// <summary>
    /// The one host name, without a port, on which the service sets and reads the session cookie. A cookie belongs
    /// to a host name and not to a port, so a cookie set for <c>localhost</c> or <c>127.0.0.1</c> would be sent to
    /// every other program that listens on that name; a name of the service's own is sent to this service and to
    /// a listener someone opens under that same name. An API key in <c>X-Api-Key</c> is accepted on every allowed
    /// host. The application states the name in its settings: without one the service does not start.
    /// </summary>
    [Required]
    public string Host { get; set; } = "";

    /// <summary>A session no request used for this many days has ended. A request in the second half of the
    /// timeout renews the cookie, so a browser in use stays signed in.</summary>
    [Range(1, 3650)]
    public int IdleTimeoutDays { get; set; } = 30;

    /// <summary>A session ends this many days after its sign-in, however much it was used: the bound on a stolen
    /// cookie that is kept in use. At least <see cref="IdleTimeoutDays"/>.</summary>
    [Range(1, 3650)]
    public int AbsoluteLifetimeDays { get; set; } = 90;
}
