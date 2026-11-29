using SPTarkov.Server.Core.Models.Spt.Tables;
using Professional.Shared.Data;
using Professional.Shared.Enums;
using Professional.Server.Core.Config;

namespace Professional.Server.Core.Services;

internal static class ConfigVerificationService
{
    private static readonly Lock ProblemsLock = new();
    private static readonly List<string> Problems = new();

    private static int _skippedRows;
    private static int _droppedItems;

    public static void ReportSkippedRow(string file, int index, string reason)
    {
        Record($"{file} row {index}: {reason}", skippedRow: true);
    }

    public static void ReportDroppedItem(string file, string subject, string reason)
    {
        Record($"{file} ({subject}): {reason}", skippedRow: false);
    }

    private static void Record(string message, bool skippedRow)
    {
        lock (ProblemsLock)
        {
            Problems.Add(message);
            if (skippedRow)
            {
                _skippedRows++;
            }
            else
            {
                _droppedItems++;
            }
        }

        ProLogger.Error($"CONFIG: {message}");
    }

    public static void VerifyAgainstDatabase(TradersTable tradersTable)
    {
        VerifyTraderLocations(tradersTable);
    }

    private static void VerifyTraderLocations(TradersTable tradersTable)
    {
        var kept = new List<Professional.Shared.Definitions.TraderLocation>(HideoutService.TraderLocations.Count);

        foreach (var row in HideoutService.TraderLocations)
        {
            var subject = $"trader {row.TraderId} / {row.ExfilIdentifier}";

            if (row.Raid == RaidLocation.Nil)
            {
                ReportDroppedItem("trader_locations.json", subject, "raid is not a supported raid name.");
                continue;
            }

            if (!tradersTable.ContainsKey(row.TraderId))
            {
                ReportDroppedItem("trader_locations.json", subject,
                    $"traderId '{row.TraderId}' does not exist in the trader database.");
                continue;
            }

            if (!IsKnownExtract(row.Raid, row.ExfilIdentifier))
            {
                ReportDroppedItem("trader_locations.json", subject,
                    $"exfilIdentifier '{row.ExfilIdentifier}' is not defined in the {row.Raid} exfil config.");
                continue;
            }

            kept.Add(row);
        }

        if (kept.Count != HideoutService.TraderLocations.Count)
        {
            HideoutService.LoadTraderLocations(kept);
        }
    }

    private static bool IsKnownExtract(RaidLocation raid, string identifier)
    {
        if (ExfilsConfig.Maps.TryGetValue(raid, out var entry) &&
            entry.Extracts.Exists(x => string.Equals(x.Identifier, identifier, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return ExfilService.GetCustomExfils(raid)
            .Any(x => !x.IsTransit && string.Equals(x.Identifier, identifier, StringComparison.OrdinalIgnoreCase));
    }

    public static void LogSummary()
    {
        int skipped;
        int dropped;
        lock (ProblemsLock)
        {
            skipped = _skippedRows;
            dropped = _droppedItems;
        }

        if (skipped == 0 && dropped == 0)
        {
            return;
        }

        ProLogger.Critical(
            $"CONFIG PROBLEMS: {skipped} config row(s) skipped, {dropped} entry/entries dropped. " +
            "Profi is running with the remaining valid entries. See the CONFIG lines above for the " +
            "file, row and value at fault.");
    }
}