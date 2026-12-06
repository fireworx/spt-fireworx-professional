using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SPT.Common.Http;
using UnityEngine;

namespace Professional;

/// <summary>
/// The automatic wishlist: what the hideout still needs (material of the next levels of the stations that can be built next, the tools
/// of the recipes that can be crafted, the items quests in progress ask to hand in, the stock of water filter and fuel) goes into the game's wishlist, group Hideout. The server writes the profile
/// and remembers what it added (the player's own entries stay as they are); the wishlist of the running game is changed here at once, so
/// the lists show it without a restart. Runs at the start of a raid, after changes made through the menus, and from the pocket menu.
/// </summary>
public static class WishlistSync
{
    private static bool _pending;
    private static float _due;
    private static bool _running;
    private static GameWorld _world;

    /// <summary>Asks for a run in a moment (several requests in a row become one).</summary>
    public static void Request()
    {
        if (!Plugin.AutoWishlist)
        {
            return;
        }

        _pending = true;
        _due = Time.unscaledTime + 1.5f;
    }

    private static Player _heard;
    private static float _pushAt = -1f;

    /// <summary>
    /// Pickups and drops outside the window (author 2026-12-05): a few seconds after the inventory reported a change, the carried gear is compared with the server again (crash safety;
    /// a wished item that came in updates the wishlist there). No polling: only the events of the inventory.
    /// </summary>
    private static void Listen()
    {
        var player = Singleton<GameWorld>.Instance?.MainPlayer;
        if (player != null && !ReferenceEquals(player, _heard) && Plugin.IsInRaid() && player.InventoryController != null)
        {
            _heard = player;
            player.InventoryController.AddItemEvent += _ => _pushAt = Time.unscaledTime + 3f;
            player.InventoryController.RemoveItemEvent += _ => _pushAt = Time.unscaledTime + 3f;
        }

        if (_pushAt > 0f && Time.unscaledTime >= _pushAt && !VStash.IsOpen) // an open window sends by itself, at the latest when it closes
        {
            _pushAt = -1f;
            _ = VStash.PushGear();
        }
    }

    public static void Tick()
    {
        Listen();
        var world = Singleton<GameWorld>.Instance;
        if (world != null && world != _world && Plugin.IsInRaid())
        {
            _world = world;
            Request();
            _due = Time.unscaledTime + 8f; // the raid is still loading
        }

        if (!_pending || _running || Time.unscaledTime < _due || !Plugin.IsInRaid() || Singleton<GameWorld>.Instance?.MainPlayer == null)
        {
            return;
        }

        _pending = false;
        _ = Run(false);
    }

    private static object Manager()
    {
        var profile = GamePlayerOwner.MyPlayer?.Profile;
        if (profile == null)
        {
            return null;
        }

        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        var type = profile.GetType();
        var property = type.GetProperties(all).FirstOrDefault(p => p.PropertyType.Name == "WishlistManager" && p.GetIndexParameters().Length == 0);
        if (property != null)
        {
            return property.GetValue(profile);
        }

        return type.GetFields(all).FirstOrDefault(f => f.FieldType.Name == "WishlistManager")?.GetValue(profile);
    }

    /// <summary>Reads the needs anew only to know the reasons (nothing of the wishlist is changed).</summary>
    internal static async void ReadReasons()
    {
        WishReasons.Asked();
        try
        {
            await Desired();
        }
        catch (Exception e)
        {
            Plugin.Trace("Wish reasons: " + e.Message);
        }
    }

    /// <summary>The items that are missing: from the needs the server lists, with what is carried counted in.</summary>
    private static async Task<List<string>> Desired()
    {
        var player = GamePlayerOwner.MyPlayer;
        if (player == null)
        {
            return null;
        }

        var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/needs", "{}"));
        if (!((bool?)reply["Ok"] ?? false))
        {
            Plugin.LogError("Wishlist: could not read the needs: " + reply["Error"]);
            return null;
        }

        var carried = HideoutBuild.Carried(player);
        int Have(string tpl, int stash)
        {
            carried.TryGetValue(tpl, out var have);
            return have + stash;
        }

        WishReasons.Take(reply, Have);
        var list = new List<string>();
        foreach (var station in reply["Stations"] as JArray ?? new JArray())
        {
            foreach (var cost in station["Items"] as JArray ?? new JArray())
            {
                var tpl = (string)cost["Tpl"];
                if (Have(tpl, (int?)cost["Stash"] ?? 0) < (int)cost["Count"])
                {
                    list.Add(tpl);
                }
            }
        }

        foreach (var tool in reply["Tools"] as JArray ?? new JArray())
        {
            var tpl = (string)tool["Tpl"];
            if (Have(tpl, (int?)tool["Stash"] ?? 0) < (int)tool["Count"])
            {
                list.Add(tpl);
            }
        }

        // items that quests in progress ask to hand in
        foreach (var quest in reply["Quests"] as JArray ?? new JArray())
        {
            var tpl = (string)quest["Tpl"];
            if (Have(tpl, (int?)quest["Stash"] ?? 0) < (int)quest["Count"])
            {
                list.Add(tpl);
            }
        }

        // what the crafts on the wished list need (items times the count, worked out by the server from the recipes)
        foreach (var need in reply["Crafts"] as JArray ?? new JArray())
        {
            var tpl = (string)need["Tpl"];
            if (Have(tpl, (int?)need["Stash"] ?? 0) < (int)need["Count"])
            {
                list.Add(tpl);
            }
        }

        // the parts of the WISH and QUEST weapon builds and what the weapon quests in progress name (the server counts stash, rented stashes, mail and mounted parts)
        foreach (var part in reply["Builds"] as JArray ?? new JArray())
        {
            var tpl = (string)part["Tpl"];
            if (Have(tpl, (int?)part["Stash"] ?? 0) < (int)part["Count"])
            {
                list.Add(tpl);
            }
        }

        // the stock to keep counts in the stash only
        foreach (var stock in reply["Reserves"] as JArray ?? new JArray())
        {
            if (((int?)stock["Stash"] ?? 0) < (int)stock["Count"])
            {
                list.Add((string)stock["Tpl"]);
            }
        }

        // keys of all maps with fewer than the wanted usable copies (carried, stash and key ring): 2, with keys without a limit 1 (the server says it)
        try
        {
            var keys = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/keys", Keyring.OwnedBody()));
            if ((bool?)keys["Ok"] ?? false)
            {
                var wanted = (int?)keys["Wanted"] ?? 2;
                foreach (var map in keys["Maps"] as JArray ?? new JArray())
                {
                    foreach (var key in map["Keys"] as JArray ?? new JArray())
                    {
                        var tpl = (string)key["Tpl"];
                        if (Have(tpl, (int?)key["Stash"] ?? 0) + Keyring.Count(tpl) < wanted) // the keys of the ring count too (author 2026-11-29)
                        {
                            WishReasons.Key(tpl, (string)map["Name"] ?? (string)map["Map"], Have(tpl, (int?)key["Stash"] ?? 0) + Keyring.Count(tpl), wanted);
                            list.Add(tpl);
                        }
                    }
                }
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Wishlist: could not read the keys: " + e.Message);
        }

        return list.Distinct().ToList();
    }

    /// <summary>Runs one comparison; quiet = no message on screen unless something changed.</summary>
    public static async Task Run(bool report)
    {
        if (_running)
        {
            return;
        }

        _running = true;
        try
        {
            var manager = Manager();
            if (manager == null)
            {
                Plugin.LogError("Wishlist: the wishlist of the profile was not found in the game.");
                if (report)
                {
                    NotificationGate.Warn("Wishlist not available.");
                }

                return;
            }

            var managerType = manager.GetType();
            var available = managerType.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .FirstOrDefault(m => m.Name == "IsAvailableForWishlist" && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType.Name == "MongoID");
            var groupType = managerType.Assembly.GetType("EFT.EWishlistGroup") ?? AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("EWishlistGroup") ?? a.GetType("EFT.EWishlistGroup")).FirstOrDefault(t => t != null);
            if (groupType == null)
            {
                Plugin.LogError("Wishlist: EWishlistGroup not found.");
                return;
            }

            var group = Enum.Parse(groupType, "Hideout");
            var desired = await Desired();
            if (desired == null)
            {
                return;
            }

            // currency, quest items and the like cannot be put on the wishlist
            if (available != null)
            {
                desired = desired.Where(tpl =>
                {
                    try
                    {
                        MongoID id = tpl;
                        return (bool)available.Invoke(manager, new object[] { id });
                    }
                    catch (Exception)
                    {
                        return true;
                    }
                }).ToList();
            }

            var body = JsonConvert.SerializeObject(new { Group = (int)Convert.ChangeType(group, typeof(int)), Desired = desired });
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/wishlist/sync", body));
            if (!((bool?)reply["Ok"] ?? false))
            {
                Plugin.LogError("Wishlist: the server could not update it: " + reply["Error"]);
                if (report)
                {
                    NotificationGate.Warn("Could not update the wishlist, see log.");
                }

                return;
            }

            var added = (reply["Added"] as JArray ?? new JArray()).Select(x => (string)x).ToList();
            var removed = (reply["Removed"] as JArray ?? new JArray()).Select(x => (string)x).ToList();
            var add = managerType.GetMethod("AddToWishlist");
            var remove = managerType.GetMethod("RemoveFromWishlist");
            foreach (var tpl in removed)
            {
                try
                {
                    MongoID id = tpl;
                    remove?.Invoke(manager, new object[] { id, false });
                }
                catch (Exception e)
                {
                    Plugin.Trace("Wishlist: could not remove " + tpl + " here: " + (e.InnerException ?? e).Message);
                }
            }

            foreach (var tpl in added)
            {
                try
                {
                    MongoID id = tpl;
                    add?.Invoke(manager, new object[] { id, group, false });
                }
                catch (Exception e)
                {
                    Plugin.Trace("Wishlist: could not add " + tpl + " here: " + (e.InnerException ?? e).Message);
                }
            }

            if (added.Count > 0 || removed.Count > 0)
            {
                VStash.WishesChanged(); // the blue frames of the open window follow at once
            }

            Plugin.Log("Wishlist: " + desired.Count + " wanted, " + added.Count + " added, " + removed.Count + " removed.");
            if (report || added.Count > 0 || removed.Count > 0)
            {
                NotificationGate.Message(added.Count == 0 && removed.Count == 0 ? "Wishlist is up to date." : "Wishlist updated: " + added.Count + " added, " + removed.Count + " removed.");
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Wishlist update failed: " + e);
            if (report)
            {
                NotificationGate.Warn("Could not update the wishlist, see log.");
            }
        }
        finally
        {
            _running = false;
        }
    }
}
