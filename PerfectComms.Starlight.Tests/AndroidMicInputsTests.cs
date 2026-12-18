using VoiceChatPlugin.VoiceChat;
using Xunit;

namespace PerfectComms.Starlight.Tests;

public sealed class AndroidMicInputsTests
{
    private static readonly AndroidMicInput Phone = new(6, 15, "Phone");
    private static readonly AndroidMicInput Headset = new(20, 7, "Buds");

    private static List<VoiceDeviceInfo> Devices(AndroidMicInputs inputs)
    {
        var devices = new List<VoiceDeviceInfo> { new("", "Default", true) };
        inputs.AddDevices(devices);
        return devices;
    }

    [Fact]
    public void UnsupportedOrSingleInputKeepsSystemRoutingWithoutPicker()
    {
        var unsupported = new AndroidMicInputs([]);
        Assert.False(unsupported.ShowPicker(""));
        Assert.True(unsupported.Resolve("").Accepts(0, 0));
        var phone = new AndroidMicInputs([Phone, Phone with { Id = 7 }, new(18, 18, "Call"), new(0, 3, "")]);
        Assert.False(phone.ShowPicker(""));
        Assert.Equal(["Default", "Built-in mic"], Devices(phone).Select(d => d.Name));
        Assert.True(phone.Resolve("").Accepts(Headset.Id, Headset.Type));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(26)]
    [InlineData(11)]
    [InlineData(12)]
    [InlineData(22)]
    public void PhoneAndHeadsetRequireConfirmedRecordingRoutes(int type)
    {
        var external = Headset with { Type = type };
        var inputs = new AndroidMicInputs([external, Phone]);
        Assert.True(inputs.ShowPicker(""));
        var devices = Devices(inputs);
        var builtIn = inputs.Resolve(devices[1].Id);
        Assert.True(builtIn.Accepts(Phone.Id, Phone.Type));
        Assert.True(builtIn.Accepts(55, Phone.Type));
        Assert.False(builtIn.Accepts(external.Id, type));
        Assert.False(builtIn.Accepts(0, 0));
        var headset = inputs.Resolve(devices[2].Id);
        Assert.True(headset.Accepts(external.Id, type));
        Assert.False(headset.Accepts(0, 0));
        Assert.False(headset.Accepts(Phone.Id, Phone.Type));
        Assert.False(headset.Accepts(external.Id, Phone.Type));
        Assert.False(headset.Accepts(45, type));
        Assert.Contains("Buds", inputs.Using(external.Id, type));
        Assert.DoesNotContain("Buds", inputs.Using(0, 0));
        Assert.Contains("Built-in mic", inputs.Using(Phone.Id, Phone.Type));
    }

    [Fact]
    public void DisconnectedInputIsResettableAndReconnectsWithANewAndroidId()
    {
        var selected = Devices(new AndroidMicInputs([Phone, Headset]))[2];
        var disconnected = new AndroidMicInputs([Phone]);
        Assert.True(disconnected.ShowPicker(selected.Id));
        Assert.False(disconnected.Resolve(selected.Id).Available);
        Assert.False(disconnected.Resolve(selected.Id).Accepts(Phone.Id, Phone.Type));
        var list = VoiceChatLocalSettings.WithUnavailableSelection(Devices(disconnected).ToArray(), selected.Id, selected.Name, "Microphone");
        int index = VoiceChatLocalSettings.ResolveDeviceIndex(selected.Id, selected.Name, list, 0, out _);
        Assert.False(FirstRunSetupDraft.CanSelectDeviceIndex(index, list));
        Assert.True(FirstRunSetupDraft.CanSelectDeviceIndex(0, list));
        Assert.False(disconnected.ShowPicker(""));
        var reconnected = new AndroidMicInputs([Headset with { Id = 44 }, Phone]);
        Assert.True(reconnected.Resolve(selected.Id).Accepts(44, Headset.Type));
        Assert.False(reconnected.Resolve(selected.Id).Accepts(Headset.Id, Headset.Type));
        Assert.Equal(selected.Id, Devices(reconnected)[2].Id);
    }

    [Fact]
    public void IdenticalProductNamesNeverSelectTheOtherConnectedInput()
    {
        var second = Headset with { Id = 27 };
        var inputs = new AndroidMicInputs([Headset, second]);
        var devices = Devices(inputs);
        Assert.NotEqual(devices[1].Name, devices[2].Name);
        Assert.NotEqual(devices[1].Id, devices[2].Id);
        var reversed = new AndroidMicInputs([second, Headset]);
        Assert.Equal(devices, Devices(reversed));
        var chosen = reversed.Resolve(devices[1].Id);
        Assert.NotEqual(chosen.Accepts(Headset.Id, Headset.Type), chosen.Accepts(second.Id, second.Type));
        Assert.False(new AndroidMicInputs([second]).Resolve(devices[1].Id).Available);
    }

    [Fact]
    public void FirstRunMeterDoesNotRecordOrReplayAndReportsRejectedRoute()
    {
        var monitor = new AndroidMicrophoneMonitor();
        var test = monitor.Begin(1f, replay: false);
        test.Write(Enumerable.Repeat(0.8f, 150_000).ToArray());
        var output = new float[960];
        test.MixInto(output, 20_000, 300);
        Assert.All(output, sample => Assert.Equal(0f, sample));
        Assert.True(test.Recording);
        Assert.False(test.Playing);
        test.Fail(AndroidMicInputs.Rejection(Headset.Type));
        monitor.Cancel();
        Assert.True(test.Ended);
        Assert.False(test.Completed);
        Assert.Contains("Bluetooth", test.Status);
        Assert.Contains("Default", test.Status);
    }
}
