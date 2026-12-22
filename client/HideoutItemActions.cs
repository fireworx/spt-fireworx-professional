using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using EFT.UI;
using HarmonyLib;
using JsonType;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SPTushonka.Common.Http;
using SPTushonka.Reflection.Patching;

namespace Professional;

/// <summary>
/// In the virtual hideout (the stash screen of the hideout zone) and in the rented stashes of the traders the cases that can only be unpacked outside of a raid can be
/// unpacked too (author 2026-11-25): the game's context menu (<c>ItemContextInteractionsSwitcher.IsActive</c>) offers "Unpack" only when <c>Gameplay</c> (in a raid) is
/// false. For an item in one of these stashes the entry is switched on.
/// </summary>
internal class HideoutUnpackPatch : ModulePatch
{
    private static float _logged;
    private static readonly Acc ItemField = Acc.Of(typeof(ItemContextInteractionsSwitcher), "_item");

    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(ItemContextInteractionsSwitcher), "IsActive", new[] { typeof(EItemInfoButton) });
    }

    [PatchPostfix]
    private static void Postfix(ItemContextInteractionsSwitcher __instance, EItemInfoButton button, ref bool __result)
    {
        try
        {
            if (__result || button != EItemInfoButton.Unpack || !Plugin.IsInRaid())
            {
                return;
            }

            // only items that have the Unpack button at all (the game checks this first and answers no; found 2026-11-25: the entry showed on weapon cases too and an unpack used them up)
            if (!(ItemField?.GetValue(__instance) is Item item) || !item.ItemInteractionButtons.Contains(EItemInfoButton.Unpack))
            {
                return;
            }

            // only what lies in the stash of the hideout zone or in a rented stash
            if (!StashScreen.Holds(item) && !RentStashScreen.Holds(item))
            {
                return;
            }

            __result = true;
            if (UnityEngine.Time.unscaledTime - _logged > 30f)
            {
                _logged = UnityEngine.Time.unscaledTime;
                Plugin.Log("TEST hideout unpack: Unpack is offered in a stash of the raid - ok.");
            }
        }
        catch (Exception)
        {
            // the menu stays as it is
        }
    }
}

/// <summary>
/// The unpack in a raid goes by a route of ours (author 2026-11-25): the game's own way (<c>ItemUiContext.UnpackItem</c>, the operation queue of the backend session) does not
/// get its answer in a raid, the second unpack never left the client. The server does the unpack as SPT does it, with the chance that the case stays (setting Keep Rate).
/// What comes out of the container (the loot, and the case when it stays) is sent to the messages of the player and collected there, so the stash screens with their own
/// copies need no change; the container leaves the open stash.
/// </summary>
internal class UnpackNoticePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(ItemUiContext), "UnpackItem", new[] { typeof(Item) });
    }

    [PatchPrefix]
    private static bool Prefix(Item targetItem, ref Il2CppSystem.Threading.Tasks.Task<IResult> __result) // SPT 5.0: the game's task type
    {
        if (!Plugin.IsInRaid() || targetItem == null)
        {
            return true;
        }

        if (StashScreen.Holds(targetItem))
        {
            __result = Il2.Bridge(Run(targetItem, false));
            return false;
        }

        if (RentStashScreen.Holds(targetItem))
        {
            __result = Il2.Bridge(Run(targetItem, true));
            return false;
        }

        return true;
    }

    private static async Task<IResult> Run(Item container, bool rented)
    {
        var locked = false;
        try
        {
            var containerId = (string)container.Id;
            var name = container.ShortName.Localized();
            if (!rented)
            {
                // the stash of the hideout zone: the inventory is closed (it saves what it holds), the server unpacks into the stash, the inventory opens again (like TIDY UP, author 2026-11-25)
                MessagesPanel.LockInput(true);
                locked = true;
                if (!await StashWindow.CloseInventory())
                {
                    return new FailedResult("The stash is still being saved.");
                }

                return await RunInStash(containerId, name);
            }

            await RequestHandler.PostJsonAsync("/pro/keepcase/rate", "{\"Rate\":" + Plugin.KeepRatePercent + "}");
            // the container goes along with its parts: a rented stash is not part of the profile, and an item just put into the stash of the profile may not be saved yet
            var body = new JObject { ["Item"] = container.Id, ["Items"] = JArray.Parse(Singleton<ItemFactory>.Instance.TreeToFlatItems(new[] { container }).ToJson()) };
            body["TraderId"] = RentStashScreen.TraderId; // the loot comes as a message of that trader

            var reply = await ProServer.Ask("/pro/unpack", body.ToString(Formatting.None));
            if (!((bool?)reply["Ok"] ?? false))
            {
                var error = (string)reply["Error"] ?? "no answer";
                Plugin.Log("Unpack: the server refused: " + error);
                NotificationGate.Warn("Unpack failed: " + error);
                return new FailedResult(error);
            }

            // the container is gone from the open stash (the server has it unpacked already)
            if (!await RentStashScreen.DiscardFromStash(container))
            {
                Plugin.Log("Unpack: the container could not be taken out of the open stash, it shows until the stash is opened again.");
            }

            Plugin.Log("TEST unpack route: unpacked " + name + " in the rented stash, " + (int?)reply["Sent"] + " item(s) sent by mail - ok.");
            NotificationGate.Message("Unpacked. The loot is waiting in your messages.");
            if ((bool?)reply["Has"] ?? false)
            {
                var kept = (bool?)reply["Kept"] ?? false;
                NotificationGate.Message(kept ? "You got the loot and kept the case." : "You got the loot, but cracked the case.");
                Plugin.Log("Keep case: " + (kept ? "the case stayed." : "the case cracked."));
            }

            return SuccessfulResult.New;
        }
        catch (Exception e)
        {
            Plugin.LogError("Unpack: " + e);
            NotificationGate.Warn("Unpack failed, see log.");
            return new FailedResult(e.Message);
        }
        finally
        {
            if (locked)
            {
                MessagesPanel.LockInput(false);
            }
        }
    }

    /// <summary>The inventory is closed and saved: the server unpacks in the stash of the profile, the stash is opened again, the player is told how it went.</summary>
    private static async Task<IResult> RunInStash(string containerId, string name)
    {
        await RequestHandler.PostJsonAsync("/pro/keepcase/rate", "{\"Rate\":" + Plugin.KeepRatePercent + "}");
        var body = new JObject { ["Item"] = containerId, ["ToStash"] = true };
        var reply = await ProServer.Ask("/pro/unpack", body.ToString(Formatting.None));
        var ok = (bool?)reply["Ok"] ?? false;
        if (!ok)
        {
            var error = (string)reply["Error"] ?? "no answer";
            Plugin.Log("Unpack: the server refused: " + error);
        }

        StashScreen.Show();
        await Task.Delay(600);
        if (!ok)
        {
            NotificationGate.Warn("Unpack failed: " + ((string)reply["Error"] ?? "no answer"));
            return new FailedResult((string)reply["Error"] ?? "no answer");
        }

        Plugin.Log("TEST unpack route: unpacked " + name + " in the saved stash, " + (int?)reply["InStash"] + " item(s) in the stash, " + (int?)reply["Sent"] + " sent by mail - ok.");
        NotificationGate.Message((int?)reply["Sent"] > 0 ? "Unpacked. Some of it is waiting in your messages." : "Unpacked.");
        if ((bool?)reply["Has"] ?? false)
        {
            var kept = (bool?)reply["Kept"] ?? false;
            NotificationGate.Message(kept ? "You got the loot and kept the case." : "You got the loot, but cracked the case.");
            Plugin.Log("Keep case: " + (kept ? "the case stayed." : "the case cracked."));
        }

        return SuccessfulResult.New;
    }
}