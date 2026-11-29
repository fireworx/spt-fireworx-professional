using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Professional;

/// <summary>
/// The stack of our open menus (author 2026-11-27): a window that covers another one (a station menu over the hideout overview, a list over the inventory) is on the stack with a callback that brings its
/// content up to date. When something changed on the server (a station was built, a craft started or taken, a station switched, items moved ...) the callbacks run, top most first, so the menu behind a window
/// no longer shows the old state. Opening and closing leave a TEST line in the log with what is covered.
/// </summary>
internal static class MenuStack
{
    private sealed class Entry
    {
        public string Name;
        public Action Changed;
    }

    private static readonly List<Entry> Stack = new List<Entry>();
    private static volatile bool _pending;
    private static bool _armed;
    private static float _due;

    internal static void Push(string name, Action changed)
    {
        Stack.RemoveAll(e => e.Name == name);
        var covering = Stack.Count > 0 ? ", covering " + Stack[Stack.Count - 1].Name : "";
        Stack.Add(new Entry { Name = name, Changed = changed });
        Plugin.Log("TEST menu: opened " + name + covering + " (" + Stack.Count + " open) - ok.");
    }

    internal static void Pop(string name)
    {
        if (Stack.RemoveAll(e => e.Name == name) > 0)
        {
            Plugin.Log("TEST menu: closed " + name + (Stack.Count > 0 ? ", back to " + Stack[Stack.Count - 1].Name : "") + " - ok.");
        }
    }

    /// <summary>Something changed (any thread): the open menus bring themselves up to date in a moment (several changes in a row become one).</summary>
    internal static void Changed()
    {
        _pending = true;
    }

    /// <summary>Every frame (Plugin.Update): runs the callbacks half a second after the last change was seen.</summary>
    internal static void Tick()
    {
        if (!_pending)
        {
            return;
        }

        if (!_armed)
        {
            _armed = true;
            _due = Time.unscaledTime + 0.5f;
            return;
        }

        if (Time.unscaledTime < _due)
        {
            return;
        }

        _pending = false;
        _armed = false;
        if (Stack.Count == 0)
        {
            return;
        }

        foreach (var entry in Stack.AsEnumerable().Reverse().ToList())
        {
            try
            {
                entry.Changed?.Invoke();
            }
            catch (Exception e)
            {
                Plugin.LogError("Menu stack: updating " + entry.Name + ": " + e.Message);
            }
        }

        Plugin.Log("TEST menu: " + Stack.Count + " open menu(s) brought up to date after a change - ok.");
    }
}
