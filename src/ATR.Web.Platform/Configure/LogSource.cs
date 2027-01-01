using System.Reflection;

namespace ATR.Web.Platform.Configure;

/// <summary>
/// What tells the events of one installed service from those of another where a program collects the log files of
/// several hosts: the host, the application, and the versions of the application and of .NET. Each value is read once,
/// at start, from the process itself: no file and no other process is asked.
/// </summary>
/// <param name="MachineName">The host's short name.</param>
/// <param name="Application">The name of the application's assembly.</param>
/// <param name="ApplicationVersion">The version the build stated, with the commit where the build knew one
/// (<c>1.0.0+&lt;commit&gt;</c>); null where the assembly states none.</param>
/// <param name="DotNetVersion">The version of the runtime the process runs on.</param>
internal sealed record LogSource(string MachineName, string Application, string? ApplicationVersion, string DotNetVersion)
{
    public const string MachineNameField = "MachineName";
    public const string ApplicationField = "Application";
    public const string ApplicationVersionField = "ApplicationVersion";
    public const string DotNetVersionField = "DotNetVersion";

    /// <summary>The source of this process, with <paramref name="application"/> as the assembly of its host.</summary>
    public static LogSource Of(Assembly application)
    {
        ArgumentNullException.ThrowIfNull(application);
        var name = application.GetName();
        var version = application.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? name.Version?.ToString();
        return new LogSource(Environment.MachineName, name.Name ?? throw new ArgumentException(
            "The application's assembly has no name.", nameof(application)), version, Environment.Version.ToString());
    }

    /// <summary>The fields an event takes, in the order they are written.</summary>
    public IEnumerable<KeyValuePair<string, string>> Fields()
    {
        yield return new(ApplicationField, Application);
        if (ApplicationVersion is not null)
        {
            yield return new(ApplicationVersionField, ApplicationVersion);
        }

        yield return new(DotNetVersionField, DotNetVersion);
        yield return new(MachineNameField, MachineName);
    }
}
