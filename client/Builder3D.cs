using System;
using Comfort.Common;
using EFT.InventoryLogic;
using EFT.UI;
using EFT.UI.WeaponModding;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Professional;

/// <summary>
/// The 3D view of the weapon builder (author 2026-12-04, an experiment, switch 3D in the builder): the game's own weapon preview (the one of its inspect window) builds the weapon with all parts and renders it into a texture
/// that the builder shows instead of the flat picture; the mouse turns it, the wheel zooms. Every failure falls back to the flat picture.
/// </summary>
internal static class Builder3D
{
    internal static bool On;
    internal static WeaponPreview Preview;
    private static RenderTexture _texture;
    private static string _key = "";
    private static float _lastUse, _stateLog, _stateLog2, _spotLog;

    /// <summary>The 3D picture inside the host (null when the preview of the game could not be made).</summary>
    internal static RawImage Show(RectTransform host, Item item, string key)
    {
        try
        {
            var pool = ItemUiContext.Instance?.WeaponPreviewPool;
            if (Preview == null)
            {
                Preview = pool?.GetWeaponPreview();
            }

            if (Preview == null || item == null)
            {
                Plugin.Log("TEST weapon builder 3D: no weapon preview of the game available (pool " + (pool != null) + ") - fallback to the flat picture.");
                return null;
            }

            var camera = Preview.WeaponPreviewCamera;
            if (camera == null)
            {
                Plugin.Log("TEST weapon builder 3D: the preview has no camera - fallback to the flat picture.");
                return null;
            }

            if (_texture == null)
            {
                _texture = new RenderTexture(1024, 512, 24, RenderTextureFormat.ARGB32);
            }

            camera.targetTexture = _texture;
            camera.rect = new Rect(0f, 0f, 1f, 1f);
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0f, 0f, 0f, 0f);
            camera.enabled = true;
            if (key != _key)
            {
                _key = key;
                Preview.SetupItemPreview(item, null, null, result => { }, true, null, false);
                Plugin.Log("TEST weapon builder 3D: the weapon was set up in the preview of the game - ok.");
            }

            _lastUse = Time.unscaledTime;
            var node = Il2.Go("3D", typeof(RectTransform), typeof(RawImage), typeof(Builder3DDrag));
            node.transform.SetParent(host, false);
            var rect = (RectTransform)node.transform;
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            var raw = node.GetComponent<RawImage>();
            raw.texture = _texture;
            raw.raycastTarget = true;
            return raw;
        }
        catch (Exception e)
        {
            Plugin.LogError("Weapon builder 3D: " + e.Message);
            return null;
        }
    }

    /// <summary>The picture is on the screen: the preview stays, and its texture has the shape of the place it is shown in (a texture of another shape looked stretched).</summary>
    internal static void Touch(RawImage raw, Vector2 size)
    {
        _lastUse = Time.unscaledTime;
        if (_texture == null || Preview == null || size.x < 20f || size.y < 20f)
        {
            return;
        }

        // the preview of the game may put its camera away (switch it off, give it a screen again): every frame it is put back to render into the texture
        var cam = Preview.WeaponPreviewCamera;
        if (cam != null)
        {
            if (cam.targetTexture != _texture || !cam.enabled || !cam.gameObject.activeInHierarchy)
            {
                if (Time.unscaledTime > _stateLog)
                {
                    _stateLog = Time.unscaledTime + 3f;
                    Plugin.Log("TEST weapon builder 3D: the camera was changed by the game (texture " + (cam.targetTexture == _texture) + ", enabled " + cam.enabled + ", active " + cam.gameObject.activeInHierarchy + ") - put back.");
                }

                cam.gameObject.SetActive(true);
                cam.enabled = true;
                cam.targetTexture = _texture;
                cam.rect = new Rect(0f, 0f, 1f, 1f);
            }

            if (Time.unscaledTime > _stateLog2)
            {
                _stateLog2 = Time.unscaledTime + 6f;
                Plugin.Log("TEST weapon builder 3D: showing, texture " + _texture.width + "x" + _texture.height + ", camera " + cam.name + " mask " + cam.cullingMask + " pos " + cam.transform.position + ", rotator children " + (Preview.Rotator != null ? Preview.Rotator.childCount : -1) + " - ok.");
            }
        }

        var width = Mathf.Clamp((int)size.x, 64, 1400);
        var height = Mathf.Clamp((int)size.y, 64, 900);
        if (Mathf.Abs(_texture.width - width) > 24 || Mathf.Abs(_texture.height - height) > 24)
        {
            var camera = Preview.WeaponPreviewCamera;
            var fresh = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
            if (camera != null)
            {
                camera.targetTexture = fresh;
            }

            raw.texture = fresh;
            var old = _texture;
            _texture = fresh;
            old.Release();
            UnityEngine.Object.Destroy(old);
        }
    }

    /// <summary>
    /// Where a slot is in the 3D picture, as a place of the picture (0 to 1 from the left and from the bottom): the mount of the slot in the model of the game carries the name of the slot (mod_barrel ...), the path of
    /// the slots is followed from the weapon down. Null when the mount is not found or lies behind the camera.
    /// </summary>
    internal static Vector2? SpotOf(string key)
    {
        try
        {
            var camera = Preview?.WeaponPreviewCamera;
            var node = Preview?.Rotator;
            if (camera == null || node == null)
            {
                return null;
            }

            foreach (var name in key.Split('/'))
            {
                Transform found = null;
                foreach (var t in node.GetComponentsInChildren<Transform>(true))
                {
                    if (!Il2.Same(t, node) && string.Equals(t.name, name, StringComparison.OrdinalIgnoreCase))
                    {
                        found = t;
                        break;
                    }
                }

                if (found == null)
                {
                    if (Time.unscaledTime > _spotLog)
                    {
                        _spotLog = Time.unscaledTime + 10f;
                        var names = new System.Collections.Generic.List<string>();
                        foreach (var t in node.GetComponentsInChildren<Transform>(true))
                        {
                            if (names.Count < 40 && t.name.StartsWith("mod_", StringComparison.OrdinalIgnoreCase))
                            {
                                names.Add(t.name);
                            }
                        }

                        Plugin.Log("TEST weapon builder 3D: no mount '" + name + "' (key " + key + ") in the model; mounts there: " + string.Join(", ", names));
                    }

                    return null;
                }

                node = found;
            }

            var view = camera.WorldToViewportPoint(node.position);
            return view.z > 0f ? new Vector2(view.x, view.y) : (Vector2?)null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>When the builder is no longer shown the preview goes back to the pool of the game.</summary>
    internal static void Tick()
    {
        if (Preview == null || Time.unscaledTime - _lastUse < 1.5f)
        {
            return;
        }

        try
        {
            var camera = Preview.WeaponPreviewCamera;
            if (camera != null)
            {
                camera.targetTexture = null;
            }

            ItemUiContext.Instance?.WeaponPreviewPool?.ReturnToPool(Preview);
        }
        catch (Exception e)
        {
            Plugin.Trace("Builder 3D release: " + e.Message);
        }

        Preview = null;
        _key = "";
        if (_texture != null)
        {
            _texture.Release();
            UnityEngine.Object.Destroy(_texture);
            _texture = null;
        }
    }
}

/// <summary>The mouse turns the 3D weapon, the wheel zooms.</summary>
public sealed class Builder3DDrag : MonoBehaviour, IDragHandler, IScrollHandler
{
    public Builder3DDrag(System.IntPtr pointer) : base(pointer)
    {
    }

    private void Update()
    {
        var raw = GetComponent<RawImage>();
        if (raw != null)
        {
            Builder3D.Touch(raw, ((RectTransform)transform).rect.size);
            VStash.Dot3DTick();
        }
    }

    public void OnDrag(PointerEventData data)
    {
        try
        {
            Builder3D.Preview?.Rotate(-data.delta.x * 0.4f, data.delta.y * 0.4f, -80f, 80f);
        }
        catch (Exception)
        {
        }
    }

    public void OnScroll(PointerEventData data)
    {
        try
        {
            Builder3D.Preview?.Zoom(data.scrollDelta.y);
        }
        catch (Exception)
        {
        }
    }
}
