using System.Collections.Generic;
using BepInEx;
using BepInEx.Unity.IL2CPP;

namespace Professional;

/// <summary>BepInEx 6 has no static Chainloader with PluginInfos: the loaded plugins come from the IL2CPP chainloader (SPT 5.0 port).</summary>
internal static class Chainloader
{
    internal static IDictionary<string, PluginInfo> PluginInfos => IL2CPPChainloader.Instance.Plugins;
}
