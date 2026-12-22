using System;
using UnityEngine;

namespace Professional;

/// <summary>
/// The Unity messages of the plugin (SPT 5.0, IL2CPP): a BepInEx 6 plugin is no MonoBehaviour, so this injected component calls the loop of the plugin.
/// </summary>
public class ProRunner : MonoBehaviour
{
    public ProRunner(IntPtr pointer) : base(pointer)
    {
    }

    private void Update()
    {
        Plugin.Instance.Tick();
    }

    private void OnGUI()
    {
        Plugin.Instance.Draw();
    }

    private void LateUpdate()
    {
        Plugin.Instance.Late();
    }
}
