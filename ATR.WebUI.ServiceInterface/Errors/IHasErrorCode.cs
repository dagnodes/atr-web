namespace ATR.WebUI.ServiceInterface.Errors;

/// <summary>An exception that states the <c>ResponseStatus.ErrorCode</c> <see cref="ExceptionMapper"/> writes for
/// it.</summary>
public interface IHasErrorCode
{
    string ErrorCode { get; }
}
