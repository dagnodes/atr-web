namespace ATR.Web.ServiceModel.Types;

/// <summary>The severity of one record. A token outside this set reads as <see cref="Attention"/>. No member is
/// zero, so a value that was never assigned names none of them.</summary>
public enum AtrRecordSeverity
{
    Ok = 1,
    Info = 2,
    Attention = 3,
    Unreadable = 4,
}
