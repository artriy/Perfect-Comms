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

    [Theory]
    [InlineData(7)]
    [InlineData(26)]
    public void CommunicationOutputMatchesTheHeadsetNotItsInputPortOrMediaProfile(int type)
    {
        var outputs = new AndroidMicInputs.BluetoothOutputs(type, "AB:CD");
        outputs.Add(8, "AB:CD", 0);
        outputs.Add(type == 7 ? 26 : 7, "AB:CD", 1);
        outputs.Add(type, "EF:00", 2);
        Assert.Equal(-1, outputs.Index);
        outputs.Add(type, "ab:cd", 3);
        outputs.Add(type, "", 4);
        Assert.Equal(3, outputs.Index);
        outputs.Add(type, "AB:CD", 5);
        Assert.Equal(-1, outputs.Index);
    }

    [Theory]
    [InlineData("")]
    [InlineData("02:00:00:00:00:00")]
    public void HiddenAddressesRequireAnUnambiguousCommunicationOutput(string hidden)
    {
        var outputs = new AndroidMicInputs.BluetoothOutputs(7, hidden);
        outputs.Add(7, "AB:CD", 0);
        Assert.Equal(0, outputs.Index);
        outputs.Add(7, "EF:00", 1);
        Assert.Equal(-1, outputs.Index);
    }

    [Fact]
    public void HeadsetSetupAndDelayedReleaseDoNotRestartTheMicOrCancelItsReplay()
    {
        var output = new AndroidOutputRoute();
        Assert.False(output.Update(48_000, 12, 43, 11, 0));
        Assert.False(output.Update(48_000, 12, 43, 11, 21));
        Assert.False(output.Update(16_000, 12, 43, 21, 21));
        Assert.False(output.Update(16_000, 12, 43, 21, 0));
        Assert.False(output.Update(48_000, 12, 43, 11, 0));
        Assert.True(output.Update(48_000, 12, 43, 21, 0));
        Assert.True(output.Update(44_100, 12, 43, 21, 0));
    }

    [Theory]
    [InlineData(21, 48_000)]
    [InlineData(11, 16_000)]
    public void ReplaySurvivesRateAndEndpointRestorationInEitherOrder(int endpoint, int rate)
    {
        var output = new AndroidOutputRoute();
        output.Update(48_000, 12, 43, 11, 0);
        Assert.False(output.Update(16_000, 12, 43, 21, 21));
        Assert.False(output.Update(rate, 12, 43, endpoint, 0));
        Assert.False(output.Update(48_000, 12, 43, 11, 0));
        Assert.True(output.Update(48_000, 12, 43, 21, 0));
    }

    [Fact]
    public void ExternalRouteChangesStillInterruptHeadsetCaptureAndReplay()
    {
        var output = new AndroidOutputRoute();
        output.Update(48_000, 12, 43, 11, 0);
        Assert.False(output.Update(16_000, 12, 43, 21, 21));
        Assert.True(output.Update(16_000, 12, 43, 22, 21));
        Assert.True(output.Update(16_000, 12, 44, 21, 21));
        Assert.True(output.Update(48_000, 4, 11, 11, 0));
    }

    [Fact]
    public void LegacyScoRateChangePreservesTheTestButAnUnplugCancelsIt()
    {
        var output = new AndroidOutputRoute();
        output.Update(48_000, 12, 43, 0, 0);
        Assert.False(output.Update(8_000, 12, 43, 0, -1));
        Assert.False(output.Update(8_000, 12, 43, 0, 0));
        Assert.False(output.Update(48_000, 12, 43, 0, 0));
        Assert.True(output.Update(48_000, 4, 11, 0, 0));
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
