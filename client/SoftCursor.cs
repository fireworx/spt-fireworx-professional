#if SPT5
using UnityEngine;

namespace Professional;

/// <summary>
/// SPT 5.0 (author 2026-12-07 and 2026-12-11, "the arrow is still not seen"): in a raid the game's own pointer stays invisible over our windows, also when it is set to its normal pointer. While one of
/// our windows is open in a raid an arrow is drawn at the mouse with IMGUI, on top of everything: the picture of the game's own pointer (its hot spot at the mouse), or a drawn arrow when that is not there.
/// In the main menu the game draws its pointer itself.
/// </summary>
internal static class SoftCursor
{
    private static Texture2D _arrow;
    private static Texture2D _drawn;
    private static Vector2 _hotSpot;
    private static bool _logged;
    private static float _askAgain;

    internal static void Draw()
    {
        if (Event.current == null || Event.current.type != EventType.Repaint || !Plugin.IsInRaid() || !ZoneService.PointerWindowOpen())
        {
            return;
        }

        // the game's own pointer picture (author 2026-12-12: "use at least the original cursor image"); while it is not loaded yet it is asked for again every second, the drawn arrow only stands in
        if (_arrow == null && Time.unscaledTime >= _askAgain)
        {
            _askAgain = Time.unscaledTime + 1f;
            _arrow = GamePointer(out _hotSpot);
        }

        var picture = _arrow ?? (_drawn ??= Make());
        var spot = _arrow != null ? _hotSpot : Vector2.zero;
        var mouse = Input.mousePosition;
        var old = GUI.depth;
        GUI.depth = -10000;
        GUI.DrawTexture(new Rect(mouse.x - spot.x, Screen.height - mouse.y - spot.y, picture.width, picture.height), picture);
        GUI.depth = old;
    }

    /// <summary>The picture of the game's normal pointer (read only in a raid: the game has set it up by then).</summary>
    private static Texture2D GamePointer(out Vector2 hotSpot)
    {
        hotSpot = Vector2.zero;
        try
        {
            var cursors = EFT.UI.CursorSwitcher._cursors;
            if (cursors != null && cursors.TryGetValue(EFT.UI.ECursorType.Idle, out var idle) && idle?.Texture != null)
            {
                hotSpot = idle.HotSpot;
                Plugin.Log("TEST soft cursor: the game's pointer picture (" + idle.Texture.width + "x" + idle.Texture.height + ") is drawn over our windows in the raid - ok.");
                return idle.Texture;
            }
        }
        catch (System.Exception e)
        {
            Plugin.Trace("Soft cursor: the game's pointer: " + e.Message);
        }

        if (!_logged)
        {
            _logged = true;
            Plugin.Log("TEST soft cursor: the game's pointer picture is not there yet, a drawn arrow stands in until it is.");
        }

        return null;
    }

    /// <summary>A white arrow with a black edge, 14 x 22 pixels, tip at the top left.</summary>
    private static Texture2D Make()
    {
        const int w = 14, h = 22;
        var texture = new Texture2D(w, h, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point };
        var clear = new Color32(0, 0, 0, 0);
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                texture.SetPixel(x, h - 1 - y, clear);
            }
        }

        for (var y = 0; y < h; y++)
        {
            var width = y < 16 ? Mathf.Min(w - 1, y * 10 / 15) : 4;
            var from = y < 16 ? 0 : 3;
            for (var x = from; x <= width + (y < 16 ? 0 : from); x++)
            {
                var edge = x == from || x == width + (y < 16 ? 0 : from) || y == 0 || y == h - 1;
                texture.SetPixel(x, h - 1 - y, edge ? new Color32(0, 0, 0, 255) : new Color32(255, 255, 255, 255));
            }
        }

        texture.Apply();
        return texture;
    }
}
#endif
