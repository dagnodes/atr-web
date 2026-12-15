using System.ComponentModel.DataAnnotations;

namespace ATR.WebUI.ServiceInterface.Access;

/// <summary>Where the credentials are read from: the directory systemd names in <c>CREDENTIALS_DIRECTORY</c> for
/// the unit's <c>LoadCredential=</c> lines. It is not a setting of <c>appsettings.json</c>.</summary>
public sealed class CredentialsOptions
{
    /// <summary>The absolute path of the directory that holds <c>api-keys</c>, <c>session-key</c> and the
    /// <c>tls_</c> files.</summary>
    [Required(ErrorMessage = "CREDENTIALS_DIRECTORY is not set: atr-webui.service passes api-keys and session-key "
                             + "with LoadCredential=, and docs/development.md has the directory for dotnet run.")]
    public string Directory { get; set; } = "";
}

/// <summary>
/// Reads the credentials once, at start. A missing, oversized or malformed file stops the start: the service does
/// not answer without a key to check, with a session key it cannot sign with, or without a certificate it can
/// present. A message names the file and never its content.
/// </summary>
public static class CredentialFiles
{
    public const string ApiKeys = "api-keys";
    public const string SessionKey = "session-key";

    /// <summary>The prefix of the TLS files: <c>LoadCredential=tls:/etc/atr-webui/ws-certs.d</c> names each file of the
    /// directory <c>tls_&lt;file name&gt;</c>.</summary>
    public const string TlsPrefix = "tls_";

    // Many times the size of a real file; a file past its cap is not the file install.sh wrote.
    private const int MaxApiKeysLength = 64 * 1024;
    private const int MaxSessionKeyLength = 4096;

    // A chain in PEM or a key is a few KiB; systemd holds all of a unit's credentials to 1 MB together.
    private const int MaxTlsFileLength = 256 * 1024;

    private const string FromInstaller = "packaging/install.sh creates it";

    // Regular files alone: a symbolic link (a reparse point here) or a directory does not count, and systemd passes
    // neither from the certificate directory.
    private static readonly EnumerationOptions TlsEnumeration = new()
    {
        AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Directory,
        IgnoreInaccessible = false,
        MatchCasing = MatchCasing.CaseSensitive,
        MatchType = MatchType.Simple,
        RecurseSubdirectories = false,
    };

    public static ApiKeyStore LoadApiKeys(string directory)
    {
        var path = Path.Combine(directory, ApiKeys);
        try
        {
            return ApiKeyStore.Parse(System.Text.Encoding.ASCII.GetString(Read(path, MaxApiKeysLength, FromInstaller)));
        }
        catch (FormatException exception)
        {
            throw new InvalidOperationException($"{path}: {exception.Message}", exception);
        }
    }

    public static SessionTokens LoadSessionTokens(string directory)
    {
        var path = Path.Combine(directory, SessionKey);
        var key = Read(path, MaxSessionKeyLength, FromInstaller);
        return key.Length >= SessionTokens.MinimumKeyLength
            ? new SessionTokens(key)
            : throw new InvalidOperationException(
                $"{path} holds {key.Length} bytes; the session key is at least {SessionTokens.MinimumKeyLength} random bytes.");
    }

    /// <summary>
    /// The TLS files among the credentials: every regular file whose name begins with <c>tls_</c>, listed now and read
    /// when the loader asks for one, at most 256 KiB each.
    /// </summary>
    public static TlsFiles ListTlsFiles(string directory)
    {
        List<string> names;
        try
        {
            names = [.. Directory.EnumerateFiles(directory, TlsPrefix + "*", TlsEnumeration)
                .Select(path => Path.GetFileName(path)[TlsPrefix.Length..])];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"{directory} could not be listed ({exception.GetType().Name}).", exception);
        }

        return new TlsFiles(names, name => Read(Path.Combine(directory, TlsPrefix + name), MaxTlsFileLength,
            "atr-webui-certificate.sh check names what the certificate directory holds"));
    }

    private static byte[] Read(string path, int maxLength, string remedy)
    {
        try
        {
            // Read through the handle alone: a FileStream keeps its own buffer, which would hold a second copy of a key
            // after the loader has cleared the array it was given.
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var length = RandomAccess.GetLength(handle);
            if (length > maxLength)
            {
                throw new InvalidOperationException($"{path} is larger than {maxLength} bytes.");
            }

            var bytes = new byte[length];
            var read = 0;
            while (read < bytes.Length && RandomAccess.Read(handle, bytes.AsSpan(read), read) is var count and > 0)
            {
                read += count;
            }

            return read == bytes.Length
                ? bytes
                : throw new InvalidOperationException($"{path} changed while it was read.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The framework's message repeats the path, which this one already names.
            throw new InvalidOperationException(
                $"{path} could not be read ({exception.GetType().Name}); {remedy}.", exception);
        }
    }
}
