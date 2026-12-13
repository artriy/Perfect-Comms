using BepInEx;
using BepInEx.Configuration;
using VoiceChatPlugin.VoiceChat;
using Xunit;

namespace PerfectComms.Starlight.Tests;

public sealed class StarlightConfigTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("relative")]
    public void UsesLauncherDirectoryOrFallsBackToInstanceConfig(string? invalidPath)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var metadata = new BepInPlugin("com.edgetel.perfectcomms", "Perfect Comms", "4.1.13");
            string instancePath = Path.Combine(root.FullName, "config", PerfectCommsConfigPath.FileName);
            var instance = new ConfigFile(instancePath, saveOnInit: false, metadata);
            string launcherPath = Path.Combine(root.FullName, "star data");
            var warnings = new List<string>();
            using var store = PerfectCommsConfigStore.Open(instance, metadata, invalidPath ?? launcherPath, _ => { }, warnings.Add);
            store.Config.Bind("Audio", "StartMuted", false).Value = true;
            store.CompleteInitialization();

            string expected = invalidPath == null
                ? Path.Combine(launcherPath, "PerfectComms", PerfectCommsConfigPath.FileName)
                : instancePath;
            Assert.Equal(expected, store.Path);
            Assert.Contains("StartMuted = true", File.ReadAllText(expected));
            if (invalidPath == null)
            {
                Assert.Empty(warnings);
                Assert.False(File.Exists(instancePath));
            }
            else
            {
                Assert.Contains("STAR_DATA_PATH", Assert.Single(warnings));
            }
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
