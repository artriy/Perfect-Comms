using System;
#if !STARLIGHT
using System.Collections.Generic;
using System.IO;
#endif
using System.Reflection;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Configuration;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;
using VoiceChatPlugin.VoiceChat;

namespace VoiceChatPlugin;

[BepInPlugin(Id, "Perfect Comms", Version)]
#if !ANDROID
[BepInProcess("Among Us.exe")]
#endif
public class VoiceChatPluginMain : BasePlugin
{
    public const string Id = "com.edgetel.perfectcomms";
    public const string Version = "4.1.14";
    public static ManualLogSource Logger { get; private set; } = null!;
    internal static ConfigFile PluginConfig { get; private set; } = null!;
    private static PerfectCommsConfigStore? _configStore;
    public Harmony Harmony { get; } = new(Id);
#if !STARLIGHT
    private const string ResPrefix = "Lib.";
    private static readonly Dictionary<string, Assembly> _asmCache
        = new(StringComparer.OrdinalIgnoreCase);
#endif

    public static GameObject? ResidentObject { get; private set; }

    static VoiceChatPluginMain()
    {
#if !STARLIGHT
        AppDomain.CurrentDomain.AssemblyResolve += ResolveEmbeddedAssembly;
#endif
        AppDomain.CurrentDomain.ProcessExit += (_, _) => ShutdownVoiceRuntime("process-exit");
        AppDomain.CurrentDomain.DomainUnload += (_, _) => ShutdownVoiceRuntime("domain-unload");
    }

    internal static void ShutdownVoiceRuntime(string reason)
    {
        try { VoiceLobbyRegistryPublisher.ClearLocalListing(); }
        catch { /* listing deletion is best-effort and cannot block local audio/process teardown */ }
        try { VoiceChatRoom.ShutdownCurrentRoom(reason); }
        catch { /* process/domain shutdown must continue even if the room is already gone */ }
#if WINDOWS
        // Room release normally terminates the helper. This remains the final safety boundary for
        // shutdown while a room is active or if teardown was interrupted by process/domain unload.
        try { SidecarVoiceHost.Shutdown(reason); }
        catch { /* the OS will finish teardown; never block the remaining shutdown hooks */ }
#endif
        PerfectCommsConfigStore.TryFlushPending();
    }

#if !STARLIGHT
    private static Assembly? ResolveEmbeddedAssembly(object? sender, ResolveEventArgs args)
    {
        var shortName = new AssemblyName(args.Name).Name;
        if (shortName == null) return null;
        if (shortName.Equals("MiraAPI", StringComparison.OrdinalIgnoreCase) ||
            shortName.Equals("Reactor", StringComparison.OrdinalIgnoreCase))
            return null;
        if (_asmCache.TryGetValue(shortName, out var cached)) return cached;
        foreach (var resourceName in new[]
        {
            ResPrefix + shortName + ".dll",
            typeof(VoiceChatPluginMain).Namespace + ".Libs." + shortName + ".dll"
        })
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName);
            if (stream == null) continue;

            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            var loaded = Assembly.Load(ms.ToArray());
            _asmCache[shortName] = loaded;
            return loaded;
        }

        return null;
    }
#endif

    public override void Load()
    {
        Logger = Log;
#if STARLIGHT
        Log.LogInfo($"Perfect Comms Starlight startup build={typeof(VoiceChatPluginMain).Module.ModuleVersionId:N}");
        string dataPath = Environment.GetEnvironmentVariable("STAR_DATA_PATH") ?? string.Empty;
#else
        string dataPath = Application.persistentDataPath;
#endif
        _configStore = PerfectCommsConfigStore.Open(
            Config,
            new BepInPlugin(Id, "Perfect Comms", Version),
            dataPath,
            message => Log.LogInfo(message),
            message => Log.LogWarning(message));
        PluginConfig = _configStore.Config;
        VoiceModConfigPersistence.Config = PluginConfig;
        VoiceSettings.Instance = new VoiceChatLocalSettings(PluginConfig);
        VoiceSettings.Instance.WireRuntimeHandlers();
        VoiceChatKeybinds.Initialize(PluginConfig);
        VoiceChatGameOptions.GetInstance();
        _configStore.CompleteInitialization();
        VanillaLobbyDiagnostics.Configure(message => Logger.LogInfo(message), message => Logger.LogWarning(message));
        VoiceDiagnostics.DebugInfo("[VC] Loading Perfect Comms.");
        VoiceDiagnostics.Init();
        if (VoiceDiagnostics.IsEnabled && !string.IsNullOrEmpty(VoiceDiagnostics.Path))
            VoiceDiagnostics.DebugInfo($"[VC] Diagnostics log: {VoiceDiagnostics.Path}");
#if STARLIGHT
        Log.LogInfo("[PC-BOOT] Starlight startup: creating resident object");
#endif
        ResidentObject = new GameObject("PerfectComms_ResidentObject");
        GameObject.DontDestroyOnLoad(ResidentObject);
        ResidentObject.hideFlags |= HideFlags.DontUnloadUnusedAsset | HideFlags.HideAndDontSave;
#if STARLIGHT
        Log.LogInfo("[PC-BOOT] Starlight startup: registering scene hook");
#endif
        VCManager.RegisterSceneHook();
#if STARLIGHT
        Log.LogInfo("[PC-BOOT] Starlight startup: registering voice UI component");
#endif
        VoiceUiDriver.Register();
        VoiceChatHudState.Init();
        VoiceChatPatches.RegisterKeybindHandlers();
#if STARLIGHT
        Log.LogInfo("[PC-BOOT] Starlight startup: applying Harmony patches");
#endif
        ApplyHarmonyPatchesResiliently();
#if STARLIGHT
        Log.LogInfo("[PC-BOOT] Starlight startup: Harmony patch pass returned");
#endif
        IL2CPPChainloader.Instance.Finished += () =>
        {
#if STARLIGHT
            Log.LogInfo("[PC-BOOT] Starlight startup: registering join guard");
#endif
            VoiceJoinGuard.Initialize(Harmony, IL2CPPChainloader.Instance.Plugins.ContainsKey("gg.reactor.api"));
#if STARLIGHT
            Log.LogInfo("[PC-BOOT] Starlight startup: registering optional Reactor credits");
#endif
            VoiceReactorCredits.Register(Harmony);
#if STARLIGHT
            Log.LogInfo("[PC-BOOT] Starlight startup: chainloader callbacks complete");
#endif
        };
        VanillaLobbyPatchDiagnostics.LogPatchState(Harmony);
        VoiceDiagnostics.DebugInfo("[VC] Perfect Comms loaded.");
    }

    // Patch classes one-by-one: PatchAll aborts the whole pass on a single incompatible
    // patch (game-version skew), silently disabling every later patch. Skip and log instead.
    private void ApplyHarmonyPatchesResiliently()
    {
        int skipped = 0;
        foreach (var type in AccessTools.GetTypesFromAssembly(Assembly.GetExecutingAssembly()))
        {
            try
            {
#if STARLIGHT
                if (type.IsDefined(typeof(HarmonyPatch), inherit: false))
                    Log.LogInfo($"[PC-BOOT] Starlight startup: applying patch class {type.FullName}");
#endif
                Harmony.CreateClassProcessor(type).Patch();
            }
            catch (Exception ex)
            {
                skipped++;
                Log.LogWarning($"Skipped Harmony patch class {type.FullName}: {ex}");
            }
        }

        if (skipped > 0)
            VoiceDiagnostics.DebugWarning($"[VC] {skipped} Harmony patch class(es) were skipped (incompatible with this game version); the rest applied.");
    }
}
