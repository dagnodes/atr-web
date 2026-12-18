namespace ATR.Web.ServiceModel.Types;

/// <summary>Records per severity, counted after an unknown severity folds to attention.</summary>
public sealed class AtrRecordSeverityCounts
{
    public required int Ok { get; set; }

    public required int Info { get; set; }

    public required int Attention { get; set; }

    public required int Unreadable { get; set; }
}
