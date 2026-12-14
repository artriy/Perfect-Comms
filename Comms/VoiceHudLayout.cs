using System;
using UnityEngine;

namespace VoiceChatPlugin.VoiceChat;

internal readonly struct VoiceHudLayout
{
#if ANDROID
    internal const float DefaultX = 0.05f;
    internal const float DefaultY = 0.64f;
#else
    internal const float DefaultX = 0.99f;
    internal const float DefaultY = 0.10f;
#endif
    internal const float FaceScale = 0.82f;
    internal readonly VoiceHudRect Mic;
    internal readonly VoiceHudRect Speaker;
    internal readonly VoiceHudRect Radio;
    internal readonly VoiceHudRect Launcher;
    internal readonly VoiceHudRect Group;
    internal readonly VoiceHudRect Safe;
    internal VoiceHudRect Anchor => Launcher.Width > 0f ? Launcher : Mic;

#if !ANDROID
    internal VoiceHudLayout(VoiceHudRect safe, float x, float y, VoiceControlsLayout layout,
        float buttonWidth, float buttonHeight, float spacing) : this()
    {
        Safe = safe;
        float dx = layout == VoiceControlsLayout.Horizontal ? spacing : 0f;
        float dy = layout == VoiceControlsLayout.Vertical ? spacing : 0f;
        Group = PositionGroup(safe, x, y, buttonWidth + dx, buttonHeight + dy);
        Mic = new VoiceHudRect(Group.X, Group.Y + dy, buttonWidth, buttonHeight);
        Speaker = new VoiceHudRect(Group.X + dx, Group.Y, buttonWidth, buttonHeight);
    }

    internal VoiceHudRect Tooltip(VoiceHudRect button, float width, float height)
    {
        float gap = MathF.Min(Safe.Width, Safe.Height) * 0.012f;
        float left = Group.XMin - gap - width;
        float right = Group.XMax + gap;
        float minX = Safe.XMin + gap, maxX = Safe.XMax - gap - width;
        float minY = Safe.YMin + gap, maxY = Safe.YMax - gap - height;
        bool preferRight = button.X > Group.X || (button.Width == Group.Width && Group.CenterX < Safe.CenterX);
        float x = preferRight ? right : left;
        float y = button.CenterY - height / 2f;
        if (left < minX && right > maxX)
        {
            x = button.CenterX - width / 2f;
            y = Group.CenterY < Safe.CenterY ? Group.YMax + gap : Group.YMin - gap - height;
        }
        else if (x < minX || x > maxX)
            x = preferRight ? left : right;
        return new VoiceHudRect(Math.Clamp(x, minX, maxX), Math.Clamp(y, minY, maxY), width, height);
    }

    private static VoiceHudRect PositionGroup(VoiceHudRect safe, float x, float y, float width, float height)
    {
        float left = safe.X + (safe.Width - width) * (width > safe.Width ? 0.5f : x);
        float bottom = safe.Y + (safe.Height - height) * (height > safe.Height ? 0.5f : y);
        return new VoiceHudRect(left, bottom, width, height);
    }
#endif

    internal VoiceHudLayout(VoiceHudRect safe, float x, float y, VoiceControlsLayout layout,
        float scale, bool radioVisible, bool compact = false, bool holdMic = false)
    {
        Safe = safe;
        bool vertical = layout == VoiceControlsLayout.Vertical;
        float shortSide = MathF.Min(safe.Width, safe.Height);
#if ANDROID
        float size = shortSide * (0.045f + scale * 0.07f);
#else
        float size = shortSide * (0.034f + scale * 0.026f);
#endif
        bool second = !compact || holdMic;
        int steps = (radioVisible ? 1 : 0) + (second ? 1 : 0);
        float dx = vertical ? 0f : size * 1.1f;
        float dy = vertical ? size * 1.1f : 0f;
        float width = size + steps * dx, height = size + steps * dy;
#if ANDROID
        var anchor = VoiceChatHudState.SafeViewportAnchor(safe, x, y);
        float left = Math.Clamp(anchor.X - size / 2f, safe.XMin, safe.XMax - width);
        float bottom = Math.Clamp(anchor.Y - size / 2f - (second ? dy : 0f), safe.YMin, safe.YMax - height);
        Group = new VoiceHudRect(left, bottom, width, height);
#else
        Group = PositionGroup(safe, x, y, width, height);
#endif
        var first = new VoiceHudRect(Group.X, Group.Y + (second ? dy : 0f), size, size);
        var next = new VoiceHudRect(Group.X + dx, Group.Y, size, size);
        Launcher = compact ? first : default;
        Mic = !compact ? first : holdMic ? next : default;
        Speaker = compact ? default : next;
        Radio = radioVisible ? new VoiceHudRect(Group.X + steps * dx, Group.Y + steps * dy, size, size) : default;
    }

    internal VoiceHudRect QuickActions(bool pushToTalk)
    {
        float side = MathF.Min(Safe.Width, Safe.Height);
#if ANDROID
        float row = side * 0.112f;
#else
        float row = side * 0.064f;
#endif
        int count = pushToTalk ? 3 : 4;
        float gap = side * 0.025f;
        float across = MathF.Max(Group.XMin - Safe.XMin, Safe.XMax - Group.XMax) - gap;
        float along = MathF.Max(Group.YMin - Safe.YMin, Safe.YMax - Group.YMax) - gap;
        bool beside = across >= row * 3.55f || across / 3.55f >= along / count;
        row = MathF.Min(row, beside ? across / 3.55f : along / count);
        float w = row * 3.55f, h = row * count;
        float x = Launcher.CenterX - w / 2f, y = Launcher.CenterY - h / 2f;
        if (beside)
            x = Group.CenterX <= Safe.CenterX ? Group.XMax + gap : Group.XMin - gap - w;
        else
            y = Group.CenterY <= Safe.CenterY ? Group.YMax + gap : Group.YMin - gap - h;
        return new VoiceHudRect(Math.Clamp(x, Safe.XMin, Safe.XMax - w),
            Math.Clamp(y, Safe.YMin, Safe.YMax - h), w, h);
    }

    internal static bool Contains(VoiceHudRect target, float x, float y)
        => x >= target.XMin && x < target.XMax && y >= target.YMin && y < target.YMax;

    internal VoiceHudPoint GrabOffset(float x, float y)
        => Contains(Group, x, y) ? new VoiceHudPoint(Anchor.CenterX - x, Anchor.CenterY - y) : default;

    internal VoiceHudRect DragRange
    {
        get
        {
#if ANDROID
            return Safe;
#else
            return new VoiceHudRect(Safe.X + Anchor.CenterX - Group.X, Safe.Y + Anchor.CenterY - Group.Y,
                Safe.Width - Group.Width, Safe.Height - Group.Height);
#endif
        }
    }

    internal static VoiceHudPoint Drag(VoiceHudRect safe, float x, float y, VoiceHudPoint offset)
        => new(Math.Clamp((x + offset.X - safe.X) / safe.Width, 0f, 1f),
            Math.Clamp((y + offset.Y - safe.Y) / safe.Height, 0f, 1f));

    internal static VoiceHudRect SafePixels(Camera? camera)
    {
        Rect safe = Screen.safeArea;
        Rect pixels = camera != null ? camera.pixelRect : new Rect(0f, 0f, Screen.width, Screen.height);
        if (pixels.width <= 0f || pixels.height <= 0f)
            pixels = new Rect(0f, 0f, Screen.width, Screen.height);
        var viewport = VoiceChatHudState.CameraRelativeSafeViewportRect(
            new VoiceHudRect(safe.x, safe.y, safe.width, safe.height),
            new VoiceHudRect(pixels.x, pixels.y, pixels.width, pixels.height));
        return new VoiceHudRect(pixels.x + viewport.X * pixels.width, pixels.y + viewport.Y * pixels.height,
            viewport.Width * pixels.width, viewport.Height * pixels.height);
    }
}
