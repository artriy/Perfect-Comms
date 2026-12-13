namespace VoiceChatPlugin.VoiceChat;

internal static class MicrophoneTestLifecyclePolicy
{
    internal static bool ShouldDisableForCategory(VoiceSettingsCategory category)
        => category != VoiceSettingsCategory.Devices;
}
