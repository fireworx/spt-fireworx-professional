using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using HarmonyLib;

namespace Professional;

/// <summary>
/// What the server tells at once over the open websocket of the game (author 2026-12-06: no polling): a ping with the extra field pro = kind. The handler of the game's websocket is wrapped, the
/// message of ours is taken out and given to the handler of its kind (called on the thread of the socket: set a flag, do not touch Unity), everything else goes on as before.
/// </summary>
public static class ServerPush
{
    private static readonly Dictionary<string, Action> Handlers = new();
    private static readonly Regex Kind = new("\"pro\":\"([a-z0-9-]+)\"", RegexOptions.Compiled);
    private static bool _installed;

    public static void On(string kind, Action handler)
    {
        Handlers[kind] = handler;
        if (_installed)
        {
            return;
        }

        _installed = true;
        var getter = typeof(EFT.Communications.LongPollingRequestAbstract).GetProperty("OnReceiveMessage").GetGetMethod();
        if (getter.ReturnType == typeof(Action<long, byte[]>))
        {
            new Harmony("com.fireworx.professional.serverpush").Patch(getter,
                postfix: new HarmonyMethod(typeof(ServerPush), nameof(Wrap)));
        }
        else
        {
            // 5.0's interop returns an Il2Cpp delegate here; a managed wrapper cannot be built for it, so the push hook stays out instead of failing every tick.
            Plugin.Trace("Server push: the game returns " + getter.ReturnType + ", the wrapper is not installed on this interop.");
        }
    }

    private static void Wrap(ref Action<long, byte[]> __result)
    {
        var original = __result;
        if (original == null)
        {
            return;
        }

        __result = (code, data) =>
        {
            try
            {
                if (data != null && data.Length < 400)
                {
                    var match = Kind.Match(System.Text.Encoding.UTF8.GetString(data));
                    if (match.Success)
                    {
                        if (Handlers.TryGetValue(match.Groups[1].Value, out var handler))
                        {
                            handler();
                        }

                        return;
                    }
                }
            }
            catch
            {
            }

            original(code, data);
        };
    }
}
