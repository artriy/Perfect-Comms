using TMPro;
using UnityEngine;

namespace VoiceChatPlugin.VoiceChat;

internal static partial class VoiceUiKit
{
    internal sealed class SettingsList
    {
        private static readonly Color32 Separator = new(56, 56, 56, 255);
        private VoiceSettingsLayout _layout;
        private RectTransform? _surface;
        private RectTransform? _guide;
        private readonly float _width;
        internal RectTransform Root { get; }
        internal float Height => _layout.Height;

        internal SettingsList(PanelShell panel)
        {
            _width = panel.PaneWidth - 2f * VoiceSettingsLayout.Gutter;
            Root = Rect("SettingsList", panel.PaneRoot);
            Place(Root, 0f, _width, 0f);
        }

        private static void Place(RectTransform rect, float top, float width, float height, float x = 0f)
        {
            rect.Anchor(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f));
            rect.sizeDelta = new Vector2(width, height);
            rect.anchoredPosition = new Vector2(x, -top);
        }

        internal SettingPosition Add(string? section, float height, SettingKind kind = SettingKind.Option)
        {
            var position = _layout.Place(section, kind, height, _width);
            if (position.StartGroup)
            {
                _guide = null;
                _surface = null;
                if (position.ShowHeading)
                {
                    var title = Text("SectionHeading", Root, section!, 31f, TextPrimary, TextAlignmentOptions.Left, FontStyles.Bold);
                    title.richText = false;
                    Place(title.rectTransform, position.Top - VoiceSettingsLayout.HeadingHeight, _width, 40f);
                }
                if (section != null)
                {
                    _surface = Panel("SettingsGroup", Root, CardSurface).Round(12f).rectTransform;
                    Place(_surface, position.Top, _width, height);
                }
            }
            else if (_surface != null)
            {
                _surface.sizeDelta = new Vector2(_width, Height + _surface.anchoredPosition.y);
            }

            if (position.Divider)
            {
                var divider = Panel("RowDivider", Root, Separator, false);
                Place(divider.rectTransform, position.Top, position.Width - 2f * Row.EdgePad, 1.5f, position.Indent * 0.5f);
            }
            if (position.Indent == 0f)
                _guide = null;
            else
            {
                float x = -_width * 0.5f + Row.EdgePad + 4f;
                if (_guide == null)
                {
                    _guide = Panel("ChildGuide", Root, Divider, false).rectTransform;
                    Place(_guide, position.Top + 5f, 3f, height - 10f, x);
                }
                else
                    _guide.sizeDelta = new Vector2(3f, Height + _guide.anchoredPosition.y - 5f);
                if (kind == SettingKind.Grandchild)
                    Place(Panel("ChildGuide", Root, Divider, false).rectTransform, position.Top + 5f,
                        3f, height - 10f, x + VoiceSettingsLayout.Indent);
            }
            return position;
        }
    }
}
