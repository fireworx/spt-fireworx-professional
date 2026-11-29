using UnityEngine;

namespace Professional;

/// <summary>
/// Zoom of the debug world map (author 2026-11-28): the mouse wheel zooms the grid towards the mouse (1 to 8 times), the middle mouse button drags it. The grid sits in a viewport that
/// cuts off what leaves it, so the bars of the map stay clean.
/// </summary>
internal sealed class MapZoom : MonoBehaviour
{
    internal RectTransform Grid;
    internal RectTransform View;

    private Vector3 _last;

    private void Update()
    {
        if (Grid == null || View == null)
        {
            return;
        }

        var canvas = View.GetComponentInParent<Canvas>();
        var cam = canvas == null || canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
        var mouse = Input.mousePosition;
        var inside = RectTransformUtility.RectangleContainsScreenPoint(View, mouse, cam);
        var wheel = Input.mouseScrollDelta.y;
        if (inside && Mathf.Abs(wheel) > 0.01f)
        {
            var s = Grid.localScale.x;
            var next = Mathf.Clamp(s * Mathf.Pow(1.2f, wheel), 1f, 8f);
            if (RectTransformUtility.ScreenPointToLocalPointInRectangle(Grid, mouse, cam, out var p))
            {
                Grid.anchoredPosition += new Vector2(p.x, p.y) * (s - next); // the point under the mouse stays under it
            }

            Grid.localScale = new Vector3(next, next, 1f);
            Clamp();
        }

        if (inside && Input.GetMouseButtonDown(2))
        {
            _last = mouse;
        }

        if (Input.GetMouseButton(2) && Grid.localScale.x > 1.001f)
        {
            Grid.anchoredPosition += new Vector2(mouse.x - _last.x, mouse.y - _last.y);
            _last = mouse;
            Clamp();
        }
    }

    // the grid never leaves the viewport: at scale 1 it sits still, zoomed it can be moved by half of what it has grown
    private void Clamp()
    {
        var s = Grid.localScale.x;
        var size = View.rect.size;
        var limit = new Vector2(size.x * (s - 1f) / 2f, size.y * (s - 1f) / 2f);
        var pos = Grid.anchoredPosition;
        Grid.anchoredPosition = new Vector2(Mathf.Clamp(pos.x, -limit.x, limit.x), Mathf.Clamp(pos.y, -limit.y, limit.y));
    }
}
