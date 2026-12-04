using System;
using UnityEngine;
using UnityEngine.EventSystems;

namespace Professional;

/// <summary>Pointer enter and exit as two actions (the slot chips of the weapon builder mark their place on the picture while the mouse is over them).</summary>
public sealed class BuilderHover : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
{
    public Action OnEnter;
    public Action OnExit;

    public void OnPointerEnter(PointerEventData data) => OnEnter?.Invoke();

    public void OnPointerExit(PointerEventData data) => OnExit?.Invoke();

    private void OnDisable() => OnExit?.Invoke();
}
