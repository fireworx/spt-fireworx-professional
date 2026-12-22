using System;
using System.Collections.Generic;
using Comfort.Common;
using EFT;
using EFT.SynchronizableObjects;
using UnityEngine;

namespace Professional;

/// <summary>
/// Notices about airdrops (author 2026-12-05): when the plane is there, and where the crate has landed (direction as one stands, and distance). The landed crate is on the map of DynamicMaps.
/// </summary>
internal static class Airdrops
{
    /// <summary>Where crates have landed in this raid.</summary>
    internal static readonly List<Vector3> Landed = new List<Vector3>();

    private sealed class Seen
    {
        public Vector3 At;
        public float Still;
        public bool Told;
    }

    private static readonly Dictionary<int, Seen> Crates = new Dictionary<int, Seen>();
    private static readonly HashSet<int> Planes = new HashSet<int>();
    private static GameWorld _world;
    private static float _next;

    internal static void Tick()
    {
        if (Time.unscaledTime < _next)
        {
            return;
        }

        _next = Time.unscaledTime + 2f;
        try
        {
            var world = Singleton<GameWorld>.Instance;
            if (!Il2.Same(world, _world))
            {
                _world = world;
                Crates.Clear();
                Planes.Clear();
                Landed.Clear();
            }

            var player = world?.MainPlayer;
            var processor = world?.SynchronizableObjectLogicProcessor;
            if (player == null || processor == null || !Plugin.IsInRaid())
            {
                return;
            }

            foreach (var thing in processor.GetSynchronizableObjects())
            {
                if (thing == null || thing.IsStatic || !thing.gameObject.activeInHierarchy)
                {
                    continue;
                }

                var id = thing.GetInstanceID();
                if (thing is AirplaneSynchronizableObject)
                {
                    if (Planes.Add(id))
                    {
                        Tell("An airdrop plane is on its way - " + Where(player, thing.transform.position));
                    }
                }
                else if (thing is AirdropSynchronizableObject)
                {
                    if (!Crates.TryGetValue(id, out var crate))
                    {
                        Crates[id] = new Seen { At = thing.transform.position };
                        continue;
                    }

                    var at = thing.transform.position;
                    crate.Still = Vector3.Distance(at, crate.At) < 0.3f ? crate.Still + 2f : 0f;
                    crate.At = at;
                    if (!crate.Told && crate.Still >= 6f)
                    {
                        crate.Told = true;
                        Landed.Add(at);
                        SceneObjects.ContainersChanged(); // the crate is a container of the raid now (loot markers, saved loot)
                        ProMarkers.Refreshed();
                        Tell("Airdrop landed - " + Where(player, at));
                    }
                }
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Airdrops: " + e.Message);
        }
    }

    private static void Tell(string text)
    {
        NotificationGate.Quest(text); // 15 seconds, as the quest notices
        Plugin.Log("TEST airdrop: " + text);
    }

    private static string Where(Player player, Vector3 at)
    {
        var way = at - player.Position;
        var look = player.Transform.forward;
        var angle = Vector3.SignedAngle(new Vector3(look.x, 0f, look.z), new Vector3(way.x, 0f, way.z), Vector3.up);
        var side = Mathf.Abs(angle) <= 45f ? "ahead of you" : Mathf.Abs(angle) >= 135f ? "behind you" : angle > 0f ? "to your right" : "to your left";
        way.y = 0f;
        return Mathf.RoundToInt(way.magnitude / 10f) * 10 + " m " + side;
    }
}
