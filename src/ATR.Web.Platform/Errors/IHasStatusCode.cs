namespace ATR.Web.Platform.Errors;

/// <summary>An exception that states the HTTP status <see cref="ExceptionMapper"/> writes for it.</summary>
public interface IHasStatusCode
{
    int StatusCode { get; }
}
