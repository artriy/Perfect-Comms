#if ANDROID
using System;
#if STARLIGHT
using Il2CppInterop.Runtime;
using UnityEngine;
using Jni = UnityEngine.AndroidJNI;
#endif

namespace VoiceChatPlugin.VoiceChat;

internal readonly record struct AndroidCaptureEffects(bool Echo, bool Noise, bool Gain)
{
    internal bool PreferSoftwareNoise { get; init; }
    internal bool RequestDeviceNoise => Noise && !PreferSoftwareNoise;

    internal AndroidCaptureEffects ForDevice(bool strongerNoiseSuppression)
        => this with { PreferSoftwareNoise = Noise && strongerNoiseSuppression };

    internal AndroidCaptureEffects Software(AndroidCaptureEffects active)
        => new(Echo && !active.Echo, Noise && !active.Noise, Gain && !active.Gain);
}

#if STARLIGHT
internal sealed unsafe class AndroidDeviceMicrophone : IDisposable
{
    private const int VoiceCommunication = 7;
    private const int Mono = 16;
    private const int Pcm16 = 2;
    private const int NonBlocking = 1;
    private const int Inputs = 1;
    private const int Outputs = 2;
    private nint _thread;
    private bool _attached;
    private bool _localFrame;
    private nint _record, _read, _stop, _release, _routedDevice, _deviceId, _deviceType;
    private nint _echo, _noise, _gain, _releaseEffect, _getEnabled;
    private nint _audioManager, _endCommunication;
    private static volatile int _requestedOutput;
    private static (int Id, long Deadline) _releasingOutput;
    internal static int RequestedOutput => _requestedOutput;
    private nint _buffer;
    private short* _samples;
    private bool _started;
    private int _preferredInputId;
    private int _lastKnownRouteId;
    private long _nextRoutePoll;

    internal int SampleRate { get; private set; }
    internal int RouteId { get; private set; }
    internal int RouteType { get; private set; }
    internal bool RouteChanged { get; private set; }
    internal bool BluetoothRouteAccepted { get; private set; }
    internal AndroidCaptureEffects ActiveEffects { get; private set; }

    internal void Start(AndroidCaptureEffects requested, AndroidMicInputs.Route preferred)
    {
        _preferredInputId = preferred.Id;
        _thread = Require(IL2CPP.il2cpp_thread_attach(IL2CPP.il2cpp_domain_get()), checkJava: false);
        _attached = Jni.AttachCurrentThread() == 0;
        if (!_attached) throw new InvalidOperationException("JVM attach failed");
        _localFrame = Jni.PushLocalFrame(48) == 0;
        CheckJava();
        if (!_localFrame) throw new InvalidOperationException("No JNI local frame");

        nint recorder = Require(Jni.FindClass("android/media/AudioRecord"));
        nint minimum = Require(Jni.GetStaticMethodID(recorder, "getMinBufferSize", "(III)I"));
        nint constructor = Method(recorder, "<init>", "(IIIII)V");
        _release = Method(recorder, "release", "()V");
        _stop = Method(recorder, "stop", "()V");
        _read = Method(recorder, "read", "(Ljava/nio/ByteBuffer;II)I");
        _routedDevice = Method(recorder, "getRoutedDevice", "()Landroid/media/AudioDeviceInfo;");
        nint device = Require(Jni.FindClass("android/media/AudioDeviceInfo"));
        _deviceId = Method(device, "getId", "()I");
        _deviceType = Method(device, "getType", "()I");
        jvalue* args = stackalloc jvalue[5];
        bool legacySco = preferred.Bluetooth && SdkVersion() < 31;
        ReadOnlySpan<int> rates = legacySco ? [8_000] : [48_000, 44_100, 32_000, 16_000];
        foreach (int rate in rates)
        {
            args[0].i = rate;
            args[1].i = Mono;
            args[2].i = Pcm16;
            int bytes = Jni.CallStaticIntMethodUnsafe(recorder, minimum, args);
            CheckJava();
            if (bytes <= 0) continue;
            args[0].i = VoiceCommunication;
            args[1].i = rate;
            args[2].i = Mono;
            args[3].i = Pcm16;
            args[4].i = Math.Max(bytes, rate / 4);
            _record = Require(Jni.NewObjectA(recorder, constructor, args));
            if (Int(_record, Method(recorder, "getState", "()I")) == 1) break;
            Release(ref _record, _release);
        }
        if (_record == 0) throw new InvalidOperationException("AudioRecord unavailable");
        if (preferred.Id > 0) PreferInput(recorder, preferred, legacySco);
        SampleRate = Int(_record, Method(recorder, "getSampleRate", "()I"));
        if (SampleRate is < 8_000 or > 96_000) throw new InvalidOperationException("Invalid input rate");
        int session = Int(_record, Method(recorder, "getAudioSessionId", "()I"));
        if (session <= 0) throw new InvalidOperationException("Invalid capture session");
        nint effect = Require(Jni.FindClass("android/media/audiofx/AudioEffect"));
        _releaseEffect = Method(effect, "release", "()V");
        _getEnabled = Method(effect, "getEnabled", "()Z");
        nint enable = Method(effect, "setEnabled", "(Z)I");
        ActiveEffects = new(
            Configure(ref _echo, "AcousticEchoCanceler", session, enable, requested.Echo),
            Configure(ref _noise, "NoiseSuppressor", session, enable, requested.RequestDeviceNoise, requested.PreferSoftwareNoise),
            Configure(ref _gain, "AutomaticGainControl", session, enable, requested.Gain));

        nint buffer = Require(Jni.FindClass("java/nio/ByteBuffer"));
        nint allocate = Require(Jni.GetStaticMethodID(buffer, "allocateDirect", "(I)Ljava/nio/ByteBuffer;"));
        args[0].i = (SampleRate + 99) / 100 * sizeof(short);
        _buffer = Require(Jni.CallStaticObjectMethodUnsafe(buffer, allocate, args));
        _samples = (short*)Require((nint)Jni.GetDirectBufferAddress(_buffer));
        Jni.CallVoidMethodUnsafe(_record, Method(recorder, "startRecording", "()V"), null);
        CheckJava();
        _started = true;
        if (Int(_record, Method(recorder, "getRecordingState", "()I")) != 3)
            throw new InvalidOperationException("AudioRecord did not start");
    }

    private void PreferInput(nint recorder, AndroidMicInputs.Route preferred, bool legacySco)
    {
        var inputs = GetDevices(Inputs);
        for (int i = 0; i < inputs.Count; i++)
        {
            nint device = Require(Jni.GetObjectArrayElement(inputs.Array, i));
            if (Int(device, _deviceId) == preferred.Id && Int(device, _deviceType) == preferred.Type)
            {
                nint prefer = Method(recorder, "setPreferredDevice", "(Landroid/media/AudioDeviceInfo;)Z");
                jvalue arg = new() { l = device };
                Jni.CallBooleanMethodUnsafe(_record, prefer, &arg);
                CheckJava();
                if (preferred.Bluetooth)
                    BluetoothRouteAccepted = RequestBluetooth(inputs.Manager, inputs.ManagerType, device, preferred.Type, legacySco);
                return;
            }
            Jni.DeleteLocalRef(device);
        }
        throw new InvalidOperationException("Selected microphone disconnected");
    }

    private bool RequestBluetooth(nint manager, nint managerType, nint input, int type, bool legacySco)
    {
        if (legacySco)
        {
            _endCommunication = Method(managerType, "stopBluetoothSco", "()V");
            _requestedOutput = -1;
            Jni.CallVoidMethodUnsafe(manager, Method(managerType, "startBluetoothSco", "()V"), null);
            CheckJava();
            _audioManager = manager;
            return true;
        }

        nint available = Method(managerType, "getAvailableCommunicationDevices", "()Ljava/util/List;");
        nint list = Require(Jni.CallObjectMethodUnsafe(manager, available, null));
        nint toArray = Method(Require(Jni.GetObjectClass(list)), "toArray", "()[Ljava/lang/Object;");
        nint outputs = Require(Jni.CallObjectMethodUnsafe(list, toArray, null));
        int count = Jni.GetArrayLength(outputs);
        CheckJava();
        nint address = Method(Require(Jni.GetObjectClass(input)), "getAddress", "()Ljava/lang/String;");
        var match = new AndroidMicInputs.BluetoothOutputs(type, Address(input, address));
        for (int i = 0; i < count; i++)
        {
            nint output = Require(Jni.GetObjectArrayElement(outputs, i));
            int outputType = Int(output, _deviceType);
            if (outputType == type) match.Add(outputType, Address(output, address), i);
            Jni.DeleteLocalRef(output);
        }
        if (match.Index < 0) return false;
        nint selected = Require(Jni.GetObjectArrayElement(outputs, match.Index));
        int id = Int(selected, _deviceId);
        bool releasing = _releasingOutput.Id == id && Environment.TickCount64 < _releasingOutput.Deadline;
        if (!releasing && CommunicationDevice(manager, managerType, _deviceId) == id) return true;
        _endCommunication = Method(managerType, "clearCommunicationDevice", "()V");
        nint select = Method(managerType, "setCommunicationDevice", "(Landroid/media/AudioDeviceInfo;)Z");
        jvalue arg = new() { l = selected };
        _requestedOutput = id;
        bool accepted = Jni.CallBooleanMethodUnsafe(manager, select, &arg);
        CheckJava();
        if (accepted) _audioManager = manager;
        else _requestedOutput = 0;
        return accepted;
    }

    private static string Address(nint device, nint address)
    {
        string value = Jni.CallStringMethodUnsafe(device, address, null) ?? string.Empty;
        CheckJava();
        return value;
    }

    private bool Configure(ref nint effect, string name, int session, nint enable, bool requested, bool allowForced = false)
    {
        try
        {
            string path = "android/media/audiofx/" + name;
            nint type = Require(Jni.FindClass(path));
            nint available = Require(Jni.GetStaticMethodID(type, "isAvailable", "()Z"));
            bool supported = Jni.CallStaticBooleanMethodUnsafe(type, available, null);
            CheckJava();
            if (!supported) return false;
            nint create = Require(Jni.GetStaticMethodID(type, "create", "(I)L" + path + ";"));
            jvalue arg = new() { i = session };
            effect = Jni.CallStaticObjectMethodUnsafe(type, create, &arg);
            CheckJava();
            if (effect == 0) return false;
            arg.z = requested;
            Jni.CallIntMethodUnsafe(effect, enable, &arg);
            Jni.ExceptionClear();
            bool active = Enabled(effect);
            if (active && !requested && !allowForced) throw new NotSupportedException(name);
            return active;
        }
        catch (InvalidOperationException) when (requested || allowForced)
        {
            Release(ref effect, _releaseEffect);
            return false;
        }
    }

    private bool Enabled(nint effect)
    {
        if (effect == 0) return false;
        bool enabled = Jni.CallBooleanMethodUnsafe(effect, _getEnabled, null);
        CheckJava();
        return enabled;
    }

    internal int Read(Span<float> destination)
    {
        long now = Environment.TickCount64;
        if (now >= _nextRoutePoll)
        {
            _nextRoutePoll = now + 250;
            if (_preferredInputId == 0)
            {
                UpdateRoute();
                if (RouteChanged) return 0;
            }
            if (ActiveEffects != new AndroidCaptureEffects(Enabled(_echo), Enabled(_noise), Enabled(_gain)))
                throw new InvalidOperationException("Capture effects changed");
        }
        jvalue* args = stackalloc jvalue[3];
        args[0].l = _buffer;
        args[1].i = destination.Length * sizeof(short);
        args[2].i = NonBlocking;
        int bytes = Jni.CallIntMethodUnsafe(_record, _read, args);
        CheckJava();
        if ((uint)bytes > args[1].i || (bytes & 1) != 0) throw new InvalidOperationException("AudioRecord read failed");
        int count = bytes / sizeof(short);
        if (count > 0 && _preferredInputId > 0)
        {
            UpdateRoute();
            if (RouteChanged) return 0;
        }
        for (int i = 0; i < count; i++) destination[i] = _samples[i] * (1f / 32768);
        return count;
    }

    private void UpdateRoute()
    {
        nint device = Jni.CallObjectMethodUnsafe(_record, _routedDevice, null);
        CheckJava();
        int id = 0, type = 0;
        if (device != 0)
        {
            try
            {
                id = Int(device, _deviceId);
                type = id == RouteId ? RouteType : Int(device, _deviceType);
            }
            finally { Jni.DeleteLocalRef(device); }
        }
        RouteChanged = _preferredInputId > 0
            ? RouteId == _preferredInputId && id != RouteId
            : id != 0 && _lastKnownRouteId != 0 && id != _lastKnownRouteId;
        if (id != 0) _lastKnownRouteId = id;
        RouteId = id;
        RouteType = type;
    }

    internal static AndroidMicInput[]? EnumerateInputs()
    {
        if (!PushDeviceFrame()) return null;
        try
        {
            nint recorder = Require(Jni.FindClass("android/media/AudioRecord"));
            Method(recorder, "setPreferredDevice", "(Landroid/media/AudioDeviceInfo;)Z");
            Method(recorder, "getRoutedDevice", "()Landroid/media/AudioDeviceInfo;");
            var inputs = GetDevices(Inputs);
            nint info = Require(Jni.FindClass("android/media/AudioDeviceInfo"));
            nint getId = Method(info, "getId", "()I");
            nint getType = Method(info, "getType", "()I");
            nint getProduct = Method(info, "getProductName", "()Ljava/lang/CharSequence;");
            nint toString = Method(Require(Jni.FindClass("java/lang/Object")), "toString", "()Ljava/lang/String;");
            var microphones = new AndroidMicInput[inputs.Count];
            for (int i = 0; i < inputs.Count; i++)
            {
                nint device = Require(Jni.GetObjectArrayElement(inputs.Array, i));
                microphones[i] = new(Int(device, getId), Int(device, getType), ProductName(device, getProduct, toString));
                Jni.DeleteLocalRef(device);
            }
            return microphones;
        }
        catch (InvalidOperationException) { return null; }
        finally { Jni.PopLocalFrame(0); }
    }

    private static string ProductName(nint device, nint getProduct, nint toString)
    {
        nint name = Jni.CallObjectMethodUnsafe(device, getProduct, null);
        CheckJava();
        if (name == 0) return string.Empty;
        string product = Jni.CallStringMethodUnsafe(name, toString, null) ?? string.Empty;
        CheckJava();
        Jni.DeleteLocalRef(name);
        char[]? sanitized = null;
        for (int i = 0; i < product.Length; i++)
        {
            char c = product[i];
            if (char.IsControl(c) || c is '<' or '>' or >= '\u2028' and <= '\u202e' or >= '\u2066' and <= '\u2069')
                (sanitized ??= product.ToCharArray())[i] = ' ';
        }
        return (sanitized == null ? product : new string(sanitized)).Trim();
    }

    private static int SdkVersion()
    {
        nint version = Require(Jni.FindClass("android/os/Build$VERSION"));
        nint sdkField = Require(Jni.GetStaticFieldID(version, "SDK_INT", "I"));
        int sdk = Jni.GetStaticIntField(version, sdkField);
        CheckJava();
        return sdk;
    }

    private static int CommunicationDevice(nint manager, nint managerType, nint getId)
    {
        nint current = Method(managerType, "getCommunicationDevice", "()Landroid/media/AudioDeviceInfo;");
        nint device = Jni.CallObjectMethodUnsafe(manager, current, null);
        CheckJava();
        return device == 0 ? 0 : Int(device, getId);
    }

    internal static int OutputRoute(out int route, out int communication)
    {
        route = communication = 0;
        if (!PushDeviceFrame()) return 0;
        try
        {
            var outputs = GetDevices(Outputs);
            nint info = Require(Jni.FindClass("android/media/AudioDeviceInfo"));
            nint getType = Method(info, "getType", "()I");
            nint getId = Method(info, "getId", "()I");
            int mask = 0;
            int endpoints = 0;
            for (int i = 0; i < outputs.Count; i++)
            {
                nint device = Require(Jni.GetObjectArrayElement(outputs.Array, i));
                mask |= 1 << Math.Min(30, Int(device, getType));
                endpoints = unchecked(endpoints * 31 + Int(device, getId));
                Jni.DeleteLocalRef(device);
            }
            if (SdkVersion() >= 31)
                communication = CommunicationDevice(outputs.Manager, outputs.ManagerType, getId);
            route = endpoints;
            return mask;
        }
        catch (InvalidOperationException) { return 0; }
        finally { Jni.PopLocalFrame(0); }
    }

    private static bool PushDeviceFrame()
    {
        if (Jni.PushLocalFrame(24) == 0) return true;
        Jni.ExceptionClear();
        return false;
    }

    private static (nint Array, int Count, nint Manager, nint ManagerType) GetDevices(int direction)
    {
        nint player = UnityPlayerClass();
        nint field = Require(Jni.GetStaticFieldID(player, "currentActivity", "Landroid/app/Activity;"));
        nint activity = Require(Jni.GetStaticObjectField(player, field));
        nint context = Require(Jni.GetObjectClass(activity));
        nint service = Method(context, "getSystemService", "(Ljava/lang/String;)Ljava/lang/Object;");
        jvalue arg = new() { l = Require(Jni.NewStringUTF("audio")) };
        nint manager = Require(Jni.CallObjectMethodUnsafe(activity, service, &arg));
        nint type = Require(Jni.GetObjectClass(manager));
        nint devices = Method(type, "getDevices", "(I)[Landroid/media/AudioDeviceInfo;");
        arg.i = direction;
        nint array = Require(Jni.CallObjectMethodUnsafe(manager, devices, &arg));
        int count = Jni.GetArrayLength(array);
        CheckJava();
        return (array, count, manager, type);
    }

    private static nint UnityPlayerClass()
    {
        nint player = Jni.FindClass("com/unity3d/player/UnityPlayer");
        if (player != 0) return player;
        Jni.ExceptionClear();
        nint looper = Require(Jni.FindClass("android/os/Looper"));
        nint getMain = Require(Jni.GetStaticMethodID(looper, "getMainLooper", "()Landroid/os/Looper;"));
        nint main = Require(Jni.CallStaticObjectMethodUnsafe(looper, getMain, null));
        nint getThread = Method(looper, "getThread", "()Ljava/lang/Thread;");
        nint thread = Require(Jni.CallObjectMethodUnsafe(main, getThread, null));
        nint getLoader = Method(Require(Jni.GetObjectClass(thread)), "getContextClassLoader", "()Ljava/lang/ClassLoader;");
        nint loader = Require(Jni.CallObjectMethodUnsafe(thread, getLoader, null));
        nint loadClass = Method(Require(Jni.GetObjectClass(loader)), "loadClass", "(Ljava/lang/String;)Ljava/lang/Class;");
        jvalue arg = new() { l = Require(Jni.NewStringUTF("com.unity3d.player.UnityPlayer")) };
        return Require(Jni.CallObjectMethodUnsafe(loader, loadClass, &arg));
    }

    private static nint Method(nint type, string name, string signature)
        => Require(Jni.GetMethodID(type, name, signature));

    private static int Int(nint target, nint method)
    {
        int value = Jni.CallIntMethodUnsafe(target, method, null);
        CheckJava();
        return value;
    }

    private static nint Require(nint value, bool checkJava = true)
    {
        if (checkJava) CheckJava();
        return value != 0 ? value : throw new InvalidOperationException("Missing Android audio binding");
    }

    private static void CheckJava()
    {
        nint error = Jni.ExceptionOccurred();
        if (error == 0) return;
        Jni.ExceptionClear();
        Jni.DeleteLocalRef(error);
        throw new InvalidOperationException("Android audio call failed");
    }

    private static void Release(ref nint target, nint release)
    {
        if (target == 0) return;
        Jni.CallVoidMethodUnsafe(target, release, null);
        Jni.ExceptionClear();
        Jni.DeleteLocalRef(target);
        target = 0;
    }

    public void Dispose()
    {
        try
        {
            if (_started)
            {
                Jni.CallVoidMethodUnsafe(_record, _stop, null);
                Jni.ExceptionClear();
            }
            Release(ref _gain, _releaseEffect);
            Release(ref _noise, _releaseEffect);
            Release(ref _echo, _releaseEffect);
            Release(ref _record, _release);
        }
        finally
        {
            try
            {
                int output = _requestedOutput;
                _requestedOutput = 0;
                if (_audioManager != 0)
                {
                    if (output > 0)
                        _releasingOutput = (output, Environment.TickCount64 + AndroidMicInputs.BluetoothTimeoutMs);
                    Release(ref _audioManager, _endCommunication);
                }
                if (_localFrame) Jni.PopLocalFrame(0);
                if (_attached) Jni.DetachCurrentThread();
            }
            finally
            {
                if (_thread != 0) IL2CPP.il2cpp_thread_detach(_thread);
            }
        }
    }
}
#endif
#endif
