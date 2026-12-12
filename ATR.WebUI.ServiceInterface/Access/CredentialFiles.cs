using System.ComponentModel.DataAnnotations;

namespace ATR.WebUI.ServiceInterface.Access;

/// <summary>Where the two credentials are read from: the directory systemd names in <c>CREDENTIALS_DIRECTORY</c>
/// for the unit's <c>LoadCredential=</c> lines. It is not a setting of <c>appsettings.json</c>.</summary>
public sealed class CredentialsOptions
{
    /// <summary>The absolute path of the directory that holds <c>api-keys</c> and <c>session-key</c>.</summary>
    [Required(ErrorMessage = "CREDENTIALS_DIRECTORY is not set: atr-webui.service passes api-keys and session-key "
                             + "with LoadCredential=, and docs/development.md has the directory for dotnet run.")]
    public string Directory { get; set; } = "";
}

/// <summary>
/// Reads the credentials once, at start. A missing, oversized or malformed file stops the start: the service does
/// not answer without a key to check or with a session key it cannot sign with. A message names the file and never
/// its content.
/// </summary>
public static class CredentialFiles
{
    public const string ApiKeys = "api-keys";
    public const string SessionKey = "session-key";

    // Many times the size of a real file; a file past its cap is not the file install.sh wrote.
    private const int MaxApiKeysLength = 64 * 1024;
    private const int MaxSessionKeyLength = 4096;

    public static ApiKeyStore LoadApiKeys(string directory)
    {
        var path = Path.Combine(directory, ApiKeys);
        try
        {
            return ApiKeyStore.Parse(System.Text.Encoding.ASCII.GetString(Read(path, MaxApiKeysLength)));
        }
        catch (FormatException exception)
        {
            throw new InvalidOperationException($"{path}: {exception.Message}", exception);
        }
    }

    public static SessionTokens LoadSessionTokens(string directory)
    {
        var path = Path.Combine(directory, SessionKey);
        var key = Read(path, MaxSessionKeyLength);
        return key.Length >= SessionTokens.MinimumKeyLength
            ? new SessionTokens(key)
            : throw new InvalidOperationException(
                $"{path} holds {key.Length} bytes; the session key is at least {SessionTokens.MinimumKeyLength} random bytes.");
    }

    private static byte[] Read(string path, int maxLength)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > maxLength)
            {
                throw new InvalidOperationException($"{path} is larger than {maxLength} bytes.");
            }

            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            return bytes;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The framework's message repeats the path, which this one already names.
            throw new InvalidOperationException(
                $"{path} could not be read ({exception.GetType().Name}); packaging/install.sh creates it.", exception);
        }
    }
}
