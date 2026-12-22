using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Professional;

/// <summary>
/// Keeps HUD mods out of our full-screen menus (trader screen, weapon builds, hideout menu). HudBreakout draws its HUD in an own
/// overlay canvas (object "HudBreakout", DontDestroyOnLoad, hidden flags) and hides it only in the game's escape menu; it rewrites its
/// CanvasGroup alpha every frame, but never touches the Canvas component, so switching that component off holds. The mod's object
/// itself must stay active (its plugin recreates it within 2 s otherwise). See notes/KNOWLEDGE.md, "Andere Mods".
/// The canvas is looked up by the mod's own component type (HudBreakout.HudRoot, found by assembly and type name), with the object
/// name as a second way (the first version searched only by name and found nothing in the CHECK of 2026-11-23); when both find
/// nothing the candidates are written to the log once.
/// Hide is cheap to call every frame; Restore puts back exactly what Hide switched off.
/// </summary>
public static class HudGuard
{
    private const string HudBreakoutName = "HudBreakout";
    private static readonly List<Canvas> Hidden = new List<Canvas>();
    private static float _nextSearch;
    private static bool _logged, _noneLogged;
    private static Type _hudRootType;
    private static bool _typeSearched;

    /// <summary>Number of HUD mod canvases switched off right now.</summary>
    public static int Count
    {
        get
        {
            Hidden.RemoveAll(c => c == null);
            return Hidden.Count;
        }
    }

    private static Type HudRootType()
    {
        if (!_typeSearched)
        {
            _typeSearched = true;
            try
            {
                foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (assembly.GetName().Name == HudBreakoutName)
                    {
                        _hudRootType = assembly.GetType("HudBreakout.HudRoot");
                        break;
                    }
                }
            }
            catch (Exception e)
            {
                Plugin.Log("HUD guard: looking for the HudBreakout type failed: " + e.Message);
            }
        }

        return _hudRootType;
    }

    public static void Hide()
    {
        // a canvas that is switched on again (the mod rebuilt itself, theme reload) is caught by the next search
        var needSearch = Hidden.Count == 0 || Hidden.Exists(c => c == null || c.enabled);
        if (!needSearch || Time.unscaledTime < _nextSearch)
        {
            return;
        }

        _nextSearch = Time.unscaledTime + 1f; // FindObjectsOfTypeAll is not cheap
        var found = new List<Canvas>();
        var type = HudRootType();
        var instances = 0;
        if (type != null)
        {
            foreach (var instance in Resources.FindObjectsOfTypeAll(Il2.Of(type)))
            {
                if (instance is Component component && component != null)
                {
                    instances++;
                    found.AddRange(component.GetComponentsInChildren<Canvas>(true));
                }
            }
        }

        var all = Resources.FindObjectsOfTypeAll<Canvas>();
        foreach (var canvas in all)
        {
            if (canvas != null && canvas.gameObject.name == HudBreakoutName && !found.Contains(canvas))
            {
                found.Add(canvas);
            }
        }

        foreach (var canvas in found)
        {
            if (canvas != null && canvas.enabled)
            {
                canvas.enabled = false;
                if (!Hidden.Contains(canvas))
                {
                    Hidden.Add(canvas);
                }
            }
        }

        Hidden.RemoveAll(c => c == null);
        if (!_logged && Hidden.Count > 0)
        {
            _logged = true;
            Plugin.Log("HUD guard: " + Hidden.Count + " HUD mod canvas(es) switched off while a full-screen menu is open (HudBreakout: " + string.Join(", ", Hidden.Select(c => c.gameObject.name + " " + c.renderMode)) + ").");
        }

        if (Hidden.Count == 0 && !_noneLogged)
        {
            _noneLogged = true;
            var candidates = all
                .Where(c => c != null && (c.gameObject.name.IndexOf("hud", StringComparison.OrdinalIgnoreCase) >= 0 || c.transform.root.name.IndexOf("hud", StringComparison.OrdinalIgnoreCase) >= 0))
                .Select(c => c.transform.root.name + "/" + c.gameObject.name + " (" + c.renderMode + ", enabled " + c.enabled + ", active " + c.gameObject.activeInHierarchy + ")")
                .Distinct()
                .Take(12);
            Plugin.Log("HUD guard: nothing found to switch off. HudBreakout type " + (type != null ? "found" : "not found") + ", HudRoot instances " + instances + ", canvases in all " + all.Length
                + "; candidates with 'hud' in the name: " + string.Join("; ", candidates) + ".");
        }
    }

    public static void Restore()
    {
        foreach (var canvas in Hidden)
        {
            if (canvas != null)
            {
                canvas.enabled = true;
            }
        }

        Hidden.Clear();
        _nextSearch = 0f;
        _noneLogged = false;
    }
}
