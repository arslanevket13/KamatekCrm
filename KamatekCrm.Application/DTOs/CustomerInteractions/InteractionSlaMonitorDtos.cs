namespace KamatekCrm.ApplicationCore.DTOs.CustomerInteractions;

public sealed record InteractionSlaMonitorResult(int WarnedCount, int EscalatedCount)
{
    public int TotalChanged => WarnedCount + EscalatedCount;
}
