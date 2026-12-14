#if ANDROID
using System;
using UnityEngine;

namespace VoiceChatPlugin.VoiceChat;

internal static partial class VoiceUiKit
{
    private static readonly AndroidPanelGesture Gesture = new();
    private static int _finger = -1;
    private static int _lastTouchFrame = -10;
    private static int _boundsFrame = -1;
    private static AndroidPanelBounds _bounds;
    private static RectTransform? _swipeClip;
    private static Vector2 _touchPosition;
    private static bool _touchInput;
    private static bool _touchBegan;
    private static bool _helpOpen;
    private static bool _pointerConsumed;

    internal static AndroidPanelBounds MobileBounds
    {
        get
        {
            int frame = Time.frameCount;
            if (_boundsFrame != frame)
            {
                var canvas = CanvasRect.rect;
                var safe = Screen.safeArea;
                _bounds = AndroidPanelBounds.FromScreen(canvas.width, canvas.height, Screen.width, Screen.height,
                    safe.xMin, safe.yMin, safe.xMax, safe.yMax);
                _boundsFrame = frame;
            }
            return _bounds;
        }
    }

    internal static float MobileFit(float width, float height) => MobileBounds.Fit(width, height,
        VoiceSettings.Instance?.MenuSize.Value ?? AndroidMenuSize.Standard);

    internal static bool PointerDown => !_pointerConsumed && (_touchInput ? Gesture.Tap : Input.GetMouseButtonDown(0));
    internal static bool RowDown => !_pointerConsumed && (_touchInput ? Gesture.RowDown : Input.GetMouseButtonDown(0));
    internal static bool PointerHeld => _touchInput ? Gesture.Held : Input.GetMouseButton(0);
    private static bool Pressing => _touchInput ? _finger >= 0 : Input.GetMouseButton(0);
    private static Vector2 PointerPosition => _touchInput ? _touchPosition : (Vector2)Input.mousePosition;
    private static Vector2 TouchOrigin => new(Gesture.StartX, Gesture.StartY);

    private static void ReadPanelTouch(int frame)
    {
        _pointerConsumed = false;
        _touchBegan = false;
        Gesture.NextFrame();
        int count = Input.touchCount;
        if (count != 0) _lastTouchFrame = frame;
        _touchInput = frame - _lastTouchFrame <= 1;
        for (int i = 0; i < count; i++)
        {
            Touch touch = Input.GetTouch(i);
            if (_finger < 0)
            {
                if (touch.phase != TouchPhase.Began) continue;
                _finger = touch.fingerId;
                _touchPosition = touch.position;
                _touchBegan = true;
                bool insideScrollingList = Gesture.Motion == AndroidPanelMotion.Coast && _swipeClip != null &&
                    RectTransformUtility.RectangleContainsScreenPoint(_swipeClip, _touchPosition, null);
                _swipeClip = null;
                Gesture.Begin(_touchPosition.x, _touchPosition.y, Screen.height, insideScrollingList);
                break;
            }
            if (touch.fingerId != _finger) continue;
            if (touch.phase == TouchPhase.Canceled || touch.phase == TouchPhase.Began) break;
            _touchPosition = touch.position;
            bool ended = touch.phase == TouchPhase.Ended;
            Gesture.Move(_touchPosition.x, _touchPosition.y, ended);
            if (ended) _finger = -1;
            return;
        }
        if (!_touchBegan && _finger >= 0)
        {
            _finger = -1;
            Gesture.Cancel();
        }
        if (!AnyPanelOpen)
        {
            _helpOpen = false;
            if (Gesture.Motion == AndroidPanelMotion.Coast) Gesture.Cancel();
        }
        if (_helpOpen && (_touchBegan || PointerDown))
        {
            _helpOpen = false;
            if (_tooltipRoot != null && Contains(_tooltipRoot))
            {
                _pointerConsumed = true;
                _finger = -1;
                Gesture.Cancel();
            }
        }
    }

    private static bool ContainsPointer(RectTransform rt)
    {
        if (!_touchInput) return RectTransformUtility.RectangleContainsScreenPoint(rt, Input.mousePosition, null);
        if (Gesture.Motion is AndroidPanelMotion.Idle or AndroidPanelMotion.Swipe or AndroidPanelMotion.Coast)
            return false;
        if (Gesture.StartingSlider || Gesture.Tap)
        {
            if (!RectTransformUtility.RectangleContainsScreenPoint(rt, TouchOrigin, null)) return false;
            if (Gesture.StartingSlider) return true;
        }
        return RectTransformUtility.RectangleContainsScreenPoint(rt, _touchPosition, null);
    }

    internal static bool ScrollTouch(RectTransform clip, ref float scroll, float maxScroll)
    {
        if (_touchBegan && _swipeClip == null && Contains(clip)) _swipeClip = clip;
        if (_swipeClip != clip) return false;
        if (Gesture.Motion == AndroidPanelMotion.Pending) return true;
        if (Gesture.Motion is not (AndroidPanelMotion.Swipe or AndroidPanelMotion.Coast)) return false;
        float units = 1f;
        if (Gesture.Motion == AndroidPanelMotion.Swipe)
        {
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(clip, Vector2.zero, null, out var origin) ||
                !RectTransformUtility.ScreenPointToLocalPointInRectangle(clip, new Vector2(0f, Screen.height), null, out var top))
                return true;
            units = (top.y - origin.y) / Screen.height;
        }
        scroll = Gesture.Scroll(scroll, maxScroll, _touchPosition.y, units, Time.unscaledDeltaTime);
        return true;
    }

    private static void PlaceTouchHelp()
    {
        var safe = MobileBounds;
        float scale = safe.Fit(1240f, 740f, AndroidMenuSize.Large);
        float width = Math.Min(840f, safe.Width / scale - 44f);
        _tooltipRoot!.localScale = new Vector3(scale, scale, 1f);
        _tooltipText!.fontSize = 32f;
        _tooltipRoot.sizeDelta = new Vector2(width, 100f);
        _tooltipText.ForceMeshUpdate();
        float height = Mathf.Clamp(_tooltipText.preferredHeight + 36f, 96f, safe.Height / scale - 48f);
        _tooltipRoot.sizeDelta = new Vector2(width, height);
        LocalPoint(CanvasRect, out var point);
        float y = (safe.Height - height * scale) * 0.5f - 18f * scale;
        _tooltipRoot.anchoredPosition = new Vector2(safe.CenterX, safe.CenterY + (point.y > safe.CenterY ? -y : y));
        _helpOpen = true;
    }
}
#endif
