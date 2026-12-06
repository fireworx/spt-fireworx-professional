using System.Diagnostics;
using System.Reflection;
using SPTarkov.DI.Annotations;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.Controllers;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Eft.Bot;

namespace Professional.Server;

/// <summary>
/// The stock of bot profiles at the raid start (author 2026-12-05: bot/generate is what slows the raid start): SPT makes presetBatch profiles per role and difficulty (45 scavs, 15 of each PMC side ...), far more than a raid
/// shows. The setting Bot Preload Percent of the client makes the stock smaller (SPT's files stay as they are), and every request is written to the log with its roles, sizes and time.
/// </summary>
[Injectable(TypePriority = 100006)]
public class ProBotPreload : IOnLoad
{
    internal const int Floor = 3;

    /// <summary>The setting of the client in percent (100 = as SPT does it), kept in botpreload.txt for the next start of the server.</summary>
    internal static int Percent { get; private set; } = 100;

    private static string FilePath => System.IO.Path.Combine(ProLog.Folder, "botpreload.txt");

    internal static void Set(int percent)
    {
        percent = Math.Clamp(percent, 0, 100);
        if (percent == Percent)
        {
            return;
        }

        Percent = percent;
        File.WriteAllText(FilePath, percent.ToString());
        ProLog.Info("Bot preload: the stock of bot profiles is now " + percent + " % of what SPT makes (setting of the client).");
    }

    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (File.Exists(FilePath) && int.TryParse(File.ReadAllText(FilePath).Trim(), out var kept))
            {
                Percent = Math.Clamp(kept, 0, 100);
            }

            new BotPresetLimitPatch().Enable();
            new BotGenerateTimePatch().Enable();
            ProLog.Info("TEST bot preload: " + Percent + " % - patches in place.");
        }
        catch (Exception e)
        {
            ProLog.Error("bot preload", e);
        }

        return Task.CompletedTask;
    }
}

/// <summary>How many profiles are made per role: the share of the setting, at least three (or SPT's number when that is smaller).</summary>
public sealed class BotPresetLimitPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() => typeof(BotController).GetMethod("GetBotPresetGenerationLimit", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;

    [PatchPostfix]
    public static void Postfix(ref int __result)
    {
        if (ProBotPreload.Percent < 100 && __result > 0)
        {
            __result = Math.Max(Math.Min(ProBotPreload.Floor, __result), (int)Math.Ceiling(__result * ProBotPreload.Percent / 100.0));
        }
    }
}

/// <summary>Every bot request: roles, difficulty, the number asked for and the time the server needed.</summary>
public sealed class BotGenerateTimePatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() => typeof(BotController).GetMethod("Generate", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;

    [PatchPrefix]
    public static void Prefix(out Stopwatch __state, object[] __args)
    {
        __state = Stopwatch.StartNew();
        // a request for many profiles of one role (30 PMCs for each PMC wave, GCHECK 2026-12-05) is not covered by the stock limit: its own number is reduced by the same share
        if (ProBotPreload.Percent >= 100)
        {
            return;
        }

        foreach (var condition in __args.OfType<GenerateBotsRequestData>().FirstOrDefault()?.Conditions ?? [])
        {
            if (condition.Limit > ProBotPreload.Floor)
            {
                condition.Limit = Math.Max(ProBotPreload.Floor, (int)Math.Ceiling((double)condition.Limit * ProBotPreload.Percent / 100.0));
            }
        }
    }

    [PatchPostfix]
    public static void Postfix(Stopwatch __state, object[] __args, object __result)
    {
        try
        {
            var asked = string.Join(", ", (__args.OfType<GenerateBotsRequestData>().FirstOrDefault()?.Conditions ?? []).Select(c => c.Role + "/" + c.Difficulty + " x" + c.Limit));
            if (__result is not Task task)
            {
                ProLog.Info("TEST bot generate: " + asked + " in " + __state.ElapsedMilliseconds + " ms.");
                return;
            }

            task.ContinueWith(done =>
            {
                var made = done.IsCompletedSuccessfully && done.GetType().GetProperty("Result")?.GetValue(done) is System.Collections.IEnumerable list ? list.Cast<object>().Count() : -1;
                ProLog.Info("TEST bot generate: " + asked + " -> " + made + " profile(s) in " + __state.ElapsedMilliseconds + " ms (preload " + ProBotPreload.Percent + " %).");
            }, TaskScheduler.Default);
        }
        catch (Exception e)
        {
            ProLog.Error("bot generate log", e);
        }
    }
}
