using Xunit;

namespace VoiceChatPlugin.VoiceChat.Tests;

public sealed class MicrophoneTestLifecyclePolicyTests
{
    [Fact]
    public void MicrophoneTestOnlyRemainsActiveOnDevicesTab()
    {
        Assert.True(MicrophoneTestLifecyclePolicy.ShouldDisableForCategory(VoiceSettingsCategory.Audio));
        Assert.False(MicrophoneTestLifecyclePolicy.ShouldDisableForCategory(VoiceSettingsCategory.Devices));
        Assert.True(MicrophoneTestLifecyclePolicy.ShouldDisableForCategory(VoiceSettingsCategory.Keybinds));
        Assert.True(MicrophoneTestLifecyclePolicy.ShouldDisableForCategory(VoiceSettingsCategory.Hud));
        Assert.True(MicrophoneTestLifecyclePolicy.ShouldDisableForCategory(VoiceSettingsCategory.Advanced));
    }
}
