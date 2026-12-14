using System;

namespace VoiceChatPlugin.VoiceChat;

internal enum VoiceQuickAction
{
    None,
    Launcher,
    Move,
    Mute,
    Deafen,
    Mixer,
    Membership,
    Settings
}

internal struct VoiceQuickGesture
{
    internal bool Expanded { get; private set; }
    internal bool Dragging { get; private set; }
    internal int Finger { get; private set; }
    internal VoiceQuickAction Pressed { get; private set; }
    internal VoiceHudPoint Position { get; private set; }
    private VoiceHudPoint _start;
    private VoiceHudPoint _offset;
    private bool _moved;

    internal static int RowCount(bool mediaEnabled, bool pushToTalk)
    {
        var first = !mediaEnabled ? VoiceQuickAction.Membership
            : pushToTalk ? VoiceQuickAction.Deafen : VoiceQuickAction.Mute;
        return VoiceQuickAction.Settings - first + 1;
    }

    internal VoiceQuickAction Hit(in VoiceHudLayout layout, int count, float x, float y)
    {
        if (VoiceHudLayout.Contains(layout.Launcher, x, y)) return VoiceQuickAction.Launcher;
        if (!Expanded) return VoiceQuickAction.None;
        var popup = layout.QuickActions(count);
        if (!VoiceHudLayout.Contains(popup, x, y)) return VoiceQuickAction.None;
        int row = Math.Min(count - 1, (int)((y - popup.Y) * count / popup.Height));
        return VoiceQuickAction.Settings - row;
    }

    internal void Begin(in VoiceHudLayout layout, int count, int finger, float x, float y)
    {
        if (Pressed != VoiceQuickAction.None) return;
        Pressed = Hit(layout, count, x, y);
        if (Pressed == VoiceQuickAction.None)
        {
            Expanded = false;
            return;
        }
        Finger = finger;
        _start = new VoiceHudPoint(x, y);
        _offset = layout.GrabOffset(x, y);
    }

    internal void Move(in VoiceHudLayout layout, float x, float y)
    {
        var safe = layout.Safe;
        float dx = x - _start.X, dy = y - _start.Y;
        float threshold = MathF.Max(5f, MathF.Min(safe.Width, safe.Height) * 0.014f);
        if (!_moved && dx * dx + dy * dy < threshold * threshold) return;
        _moved = true;
        if (Pressed != VoiceQuickAction.Launcher) return;
        Dragging = true;
        Expanded = false;
        Position = VoiceHudLayout.Drag(layout.DragRange, x, y, _offset);
    }

    internal VoiceQuickAction End(in VoiceHudLayout layout, int count, float x, float y)
    {
        Move(layout, x, y);
        var action = Pressed;
        if (Dragging) action = VoiceQuickAction.Move;
        else if (_moved || Hit(layout, count, x, y) != action) action = VoiceQuickAction.None;
        if (action != VoiceQuickAction.None)
            Expanded = action == VoiceQuickAction.Launcher && !Expanded;
        Pressed = VoiceQuickAction.None;
        _moved = Dragging = false;
        return action;
    }
}
