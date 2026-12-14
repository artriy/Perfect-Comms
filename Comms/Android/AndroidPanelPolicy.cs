#if ANDROID
using System;

namespace VoiceChatPlugin.VoiceChat;

internal enum AndroidMenuSize
{
    Compact,
    Standard,
    Large
}

internal readonly record struct AndroidPanelBounds(float CenterX, float CenterY, float Width, float Height)
{
    internal static AndroidPanelBounds FromScreen(float canvasWidth, float canvasHeight,
        float width, float height, float left, float bottom, float right, float top)
    {
        if (width <= 0 || height <= 0 || right <= left || top <= bottom)
            return new(0f, 0f, canvasWidth, canvasHeight);
        float x = canvasWidth / width;
        float y = canvasHeight / height;
        return new((left + right - width) * x * 0.5f, (bottom + top - height) * y * 0.5f,
            (right - left) * x, (top - bottom) * y);
    }

    internal const float SettingsHeader = 92f;
    internal const float SettingsPadding = 12f;

    internal (float Width, float Height) SettingsSize()
    {
        const float minWidth = 1240f;
        const float margins = SettingsHeader + 2f * SettingsPadding;
        const float row = VoiceSettingsPanel.RowHeight;
        float aspect = Math.Clamp(Width / Math.Max(1f, Height), 1.25f, 2.1f);
        float rows = Math.Max(6f, MathF.Round((minWidth / aspect - margins) / row));
        float height = margins + rows * row;
        return (Math.Max(minWidth, height * aspect), height);
    }

    internal float Fit(float width, float height, AndroidMenuSize size)
    {
        float fraction = size switch
        {
            AndroidMenuSize.Compact => 0.82f,
            AndroidMenuSize.Standard => 0.91f,
            _ => 0.97f,
        };
        return Math.Min(Width / width, Height / height) * fraction;
    }
}

internal enum AndroidPanelMotion
{
    Idle,
    Pending,
    Tap,
    Slider,
    Swipe,
    Coast
}

internal sealed class AndroidPanelGesture
{
    private float _slop;
    private float _velocity;
    private float _previousY;
    private bool _braking;
    internal AndroidPanelMotion Motion { get; private set; }
    internal float StartX { get; private set; }
    internal float StartY { get; private set; }
    internal bool StartingSlider { get; private set; }
    internal bool Released { get; private set; }
    internal bool Tap => Motion == AndroidPanelMotion.Tap;
    internal bool RowDown => Tap || StartingSlider;
    internal bool Held => Tap || Motion == AndroidPanelMotion.Slider;

    internal void Begin(float x, float y, float screenHeight, bool insideScrollingList)
    {
        _braking = insideScrollingList && Motion == AndroidPanelMotion.Coast && Math.Abs(_velocity) > 100f;
        _velocity = 0f;
        StartX = x;
        StartY = _previousY = y;
        _slop = Math.Max(6f, screenHeight * 0.016f);
        StartingSlider = Released = false;
        Motion = AndroidPanelMotion.Pending;
    }

    internal void Move(float x, float y, bool released)
    {
        StartingSlider = false;
        Released = released;
        if (Motion != AndroidPanelMotion.Pending) return;
        float dx = Math.Abs(x - StartX);
        float dy = Math.Abs(y - StartY);
        if (dx * dx + dy * dy >= _slop * _slop)
        {
            StartingSlider = dx > dy * 1.25f;
            Motion = StartingSlider ? AndroidPanelMotion.Slider : AndroidPanelMotion.Swipe;
        }
        else if (released)
        {
            Motion = _braking ? AndroidPanelMotion.Idle : AndroidPanelMotion.Tap;
        }
    }

    internal void NextFrame()
    {
        StartingSlider = false;
        if (!Released) return;
        Released = false;
        Motion = Motion == AndroidPanelMotion.Swipe && Math.Abs(_velocity) > 30f
            ? AndroidPanelMotion.Coast : AndroidPanelMotion.Idle;
    }

    internal void Cancel()
    {
        Motion = AndroidPanelMotion.Idle;
        StartingSlider = Released = false;
        _velocity = 0f;
    }

    internal float Scroll(float current, float maxScroll, float screenY, float unitsPerPixel, float dt)
    {
        float delta;
        if (Motion == AndroidPanelMotion.Swipe)
        {
            delta = (screenY - _previousY) * unitsPerPixel;
            _previousY = screenY;
            if (dt > 0f && (!Released || delta != 0f))
            {
                float speed = Math.Clamp(delta / dt, -4000f, 4000f);
                _velocity += (speed - _velocity) * (1f - MathF.Exp(-25f * dt));
            }
        }
        else if (Motion == AndroidPanelMotion.Coast)
        {
            float decay = MathF.Exp(-7f * dt);
            delta = _velocity * (1f - decay) / 7f;
            _velocity *= decay;
            if (Math.Abs(_velocity) < 10f) Cancel();
        }
        else return current;

        float next = VoiceSettingsScrollPolicy.Clamp(current + delta, maxScroll);
        if (next != current + delta)
        {
            _velocity = 0f;
            if (Motion == AndroidPanelMotion.Coast) Cancel();
        }
        return next;
    }
}
#endif
