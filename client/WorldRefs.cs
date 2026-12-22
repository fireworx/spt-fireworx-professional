using System;
using System.Linq;
using System.Reflection;
using Comfort.Common;
using EFT;

namespace Professional;

/// <summary>
/// When a raid is over (the GameWorld is gone, also at a change of the map by a transit) the add-on lets go of everything that still points to it (author 2026-12-03: "the old map is not unloaded at
/// once"): the static fields that hold the old GameWorld or the old player, and the lists of scene objects that were found once per raid. Without it the old raid stays in memory until the
/// add-on happens to look at the next one.
/// </summary>
internal static class WorldRefs
{
    private static bool _had;
    private static float _next;

    internal static void Tick()
    {
        if (UnityEngine.Time.unscaledTime < _next)
        {
            return;
        }

        _next = UnityEngine.Time.unscaledTime + 1f;
        var has = Singleton<GameWorld>.Instantiated && Singleton<GameWorld>.Instance != null;
        if (_had && !has)
        {
            Release();
        }

        _had = has;
    }

    private static void Release()
    {
        var count = 0;
        try
        {
            SceneObjects.Reset();
            ZoneService.ResetWorldCaches();
            foreach (var type in typeof(WorldRefs).Assembly.GetTypes())
            {
                FieldInfo[] fields;
                try
                {
                    fields = type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).Where(f => !f.IsInitOnly && !f.IsLiteral).ToArray();
                }
                catch (Exception)
                {
                    continue;
                }

                foreach (var field in fields)
                {
                    try
                    {
                        var holds = field.FieldType == typeof(GameWorld) || field.FieldType == typeof(Player)
                                    || (field.FieldType == typeof(object) && (field.GetValue(null) is GameWorld || field.GetValue(null) is Player));
                        if (holds && field.GetValue(null) != null)
                        {
                            field.SetValue(null, null);
                            count++;
                        }
                    }
                    catch (Exception)
                    {
                        // a field that cannot be read or set stays
                    }
                }
            }

            GC.Collect();
        }
        catch (Exception e)
        {
            Plugin.LogError("World refs: " + e.Message);
        }

        Plugin.Log("TEST world release: the raid is over, " + count + " reference(s) to its world and player were let go - ok.");
    }
}
