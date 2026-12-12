using System.Runtime.CompilerServices;
using UnityEngine;

namespace UnityEngine
{
    public class Component : Object
    {
        public UI.GraphicRaycaster? Caster;
        public Component? GetComponentInParent(Type type) => type.IsInstanceOfType(Caster) ? Caster : null;
    }
    public class Behaviour : Component
    {
        public bool isActiveAndEnabled { get; set; } = true;
    }
}

namespace UnityEngine.EventSystems
{
    public class PointerInputModule
    {
        public record MouseState(int Id, string Source);
        public int UnityCalls;
        [MethodImpl(MethodImplOptions.NoInlining)]
        public virtual MouseState GetMousePointerEventData(int id) { UnityCalls++; return new(id, "Unity"); }
    }
}

namespace UnityEngine.UI
{
    public class GraphicRaycaster : Behaviour { public Camera? eventCamera { get; set; } }
    public static class LayoutUtility
    {
        public static float GetMinWidth(RectTransform r) => r.Minimum.x;
        public static float GetMinHeight(RectTransform r) => r.Minimum.y;
        public static float GetPreferredWidth(RectTransform r) => r.Preferred.x;
        public static float GetPreferredHeight(RectTransform r) => r.Preferred.y;
    }
    public class CanvasScaler : Behaviour
    {
        public Canvas m_Canvas = new();
        public Vector2 m_ReferenceResolution = new(1920,1080);
        public int m_ScreenMatchMode = 1;
        public float m_ReferencePixelsPerUnit = 93;
        public int OriginalCalls;
        public float Scale, Pixels;
        private void SetScaleFactor(float value) => Scale = value;
        private void SetReferencePixelsPerUnit(float value) => Pixels = value;
        [MethodImpl(MethodImplOptions.NoInlining)]
        public void HandleScaleWithScreenSize()
        {
            OriginalCalls++;
            var display = m_Canvas.renderingDisplaySize;
            Scale = Math.Min(display.x/m_ReferenceResolution.x,display.y/m_ReferenceResolution.y);
            Pixels = m_ReferencePixelsPerUnit;
        }
    }
}
namespace Qua.UI
{
    public class LongTapGesture : Behaviour
    {
        public Vector2 Position { get; set; }
        public Vector2 DragDelta { get; set; }
    }
}
namespace Campus.Common
{
    public class CampusInputModule : UnityEngine.EventSystems.PointerInputModule
    {
        public int DmmCalls;
        [MethodImpl(MethodImplOptions.NoInlining)]
        public override MouseState GetMousePointerEventData(int id) { DmmCalls++; return new(id, "DMM"); }
    }
    public class CampusCanvas : Behaviour
    {
        public UnityEngine.UI.CanvasScaler _canvasScaler = new();
        public Canvas _canvas;
        public CampusCanvas() => _canvas = _canvasScaler.m_Canvas;
    }
    public class SheetCommonView : Behaviour
    {
        public RectTransform _sheetRoot = new();
        public CampusCanvas _canvas = new();
        [MethodImpl(MethodImplOptions.NoInlining)] public void Initialize() { }
    }
}
namespace Campus.InGame.Schedule
{
    public class ScheduleScreenStepView
    {
        public RectTransform _areaRect = new();
        public Qua.UI.LongTapGesture _dragTraceableArea = new();
        public float _selectPositionX, Hit;
        [MethodImpl(MethodImplOptions.NoInlining)] public void CheckSelectPosition() => Hit = _selectPositionX;
    }
}
namespace Campus.InGame.Exam
{
    public class HandView
    {
        public RectTransform _handListRoot = new();
        public float _screenWidthCorrection = 1.25f;
    }
    public class HandPresenter
    {
        public HandView _view = new();
        public float _selectPositionX, _cardDragSumY;
        public Vector2 Hit;
        [MethodImpl(MethodImplOptions.NoInlining)] public void CheckSelectPosition() => Hit = new(_selectPositionX,_cardDragSumY);
        [MethodImpl(MethodImplOptions.NoInlining)] public void OnPressCallback(bool down, Qua.UI.LongTapGesture gesture) => CheckSelectPosition();
        [MethodImpl(MethodImplOptions.NoInlining)] public void OnDestroy() { }
    }
}
