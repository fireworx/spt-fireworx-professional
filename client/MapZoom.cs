using UnityEngine;

namespace Professional;

/// <summary>
/// Zoom of the debug world map (author 2026-11-28): the mouse wheel zooms the grid towards the mouse (1 to 24 times), the middle mouse button drags it. The grid sits in a viewport that
/// cuts off what leaves it, so the bars of the map stay clean.
/// </summary>
internal sealed class MapZoom : MonoBehaviour
{
    public MapZoom(System.IntPtr pointer) : base(pointer)
    {
    }

    internal RectTransform Grid;
    internal RectTransform View;

    private Vector3 _last;
    private bool _leftDrag;

    private static bool OverButton(Vector3 mouse)
    {
        var system = UnityEngine.EventSystems.EventSystem.current;
        if (system == null)
        {
            return false;
        }

        var hits = new Il2CppSystem.Collections.Generic.List<UnityEngine.EventSystems.RaycastResult>();
        system.RaycastAll(new UnityEngine.EventSystems.PointerEventData(system) { position = mouse }, hits);
        foreach (var hit in hits)
        {
            if (hit.gameObject != null && hit.gameObject.GetComponentInParent<UnityEngine.UI.Selectable>() != null)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>How far the world map is zoomed (1 = not): the dots keep their size on the screen by it.</summary>
    internal static float Factor = 1f;

    /// <summary>The mouse buttons do not move the map (the raid map, where the cursor is hidden); the wheel still zooms.</summary>
    internal bool NoDrag;

    /// <summary>
    /// Zoom and place of the map are kept when it is built again after an edit (author 2026-12-03: a new way reset the view): the state is saved while the map is used, and taken again when the
    /// next build asks for it (<see cref="KeepOnRebuild"/>); a map opened anew starts at 1.
    /// </summary>
    internal static bool KeepOnRebuild;
    private static float _savedScale = 1f;
    private static Vector2 _savedPos;

    internal static void ForgetView()
    {
        _savedScale = 1f;
        _savedPos = Vector2.zero;
    }

    private void Awake() => Factor = 1f;

    private void OnDestroy() => Factor = 1f;

    /// <summary>After the layout: the saved zoom and place are put back when the build asked for it.</summary>
    internal void RestoreIfAsked()
    {
        if (!KeepOnRebuild)
        {
            ForgetView();
            return;
        }

        KeepOnRebuild = false;
        if (Grid == null || _savedScale <= 1.001f)
        {
            return;
        }

        Grid.localScale = new Vector3(_savedScale, _savedScale, 1f);
        Grid.anchoredPosition = _savedPos;
        Factor = _savedScale;
        Clamp();
    }

    private void Save()
    {
        _savedScale = Grid.localScale.x;
        _savedPos = Grid.anchoredPosition;
    }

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
            var next = Mathf.Clamp(s * Mathf.Pow(1.2f, wheel), 1f, 24f);
            if (RectTransformUtility.ScreenPointToLocalPointInRectangle(Grid, mouse, cam, out var p))
            {
                Grid.anchoredPosition += new Vector2(p.x, p.y) * (s - next); // the point under the mouse stays under it
            }

            Grid.localScale = new Vector3(next, next, 1f);
            Factor = next;
            Clamp();
            Save();
        }

        if (inside && Input.GetMouseButtonDown(2))
        {
            _last = mouse;
        }

        // the left button moves the map as well (author 2026-12-04), when it was pressed on no button (a dot or a line)
        if (inside && Input.GetMouseButtonDown(0))
        {
            _last = mouse;
            _leftDrag = !OverButton(mouse);
        }

        if (!Input.GetMouseButton(0))
        {
            _leftDrag = false;
        }

        if (!NoDrag && (Input.GetMouseButton(2) || _leftDrag) && Grid.localScale.x > 1.001f)
        {
            Grid.anchoredPosition += new Vector2(mouse.x - _last.x, mouse.y - _last.y);
            _last = mouse;
            Clamp();
            Save();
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

/// <summary>
/// A dot of the world map keeps its size on the screen when the map is zoomed (author 2026-11-29: dots close together stayed on top of each other and the right one could hardly be hit).
/// </summary>
internal sealed class DotKeepsSize : MonoBehaviour
{
    public DotKeepsSize(System.IntPtr pointer) : base(pointer)
    {
    }

    private Vector2 _size, _outline;
    private float _for = 1f;

    private void LateUpdate()
    {
        var factor = MapZoom.Factor;
        if (Mathf.Approximately(factor, _for))
        {
            return;
        }

        var rect = (RectTransform)transform;
        var outline = GetComponent<UnityEngine.UI.Outline>();
        if (_size == Vector2.zero)
        {
            _size = rect.sizeDelta * _for;
            _outline = outline != null ? outline.effectDistance * _for : Vector2.zero;
        }

        _for = factor;
        rect.sizeDelta = _size / factor;
        if (outline != null)
        {
            outline.effectDistance = _outline / factor;
        }
    }
}
