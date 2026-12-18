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
    private nint _thread;
    private bool _attached;
    private bool _localFrame;
    private nint _record, _read, _stop, _release, _routedDevice, _deviceId, _deviceType;
    private nint _echo, _noise, _gain, _releaseEffect, _getEnabled;
    private nint _buffer;
    private short* _samples;
    private bool _started;
    private int _route;
    private long _nextRoutePoll;
    private AndroidCaptureEffects _requested;

    internal int SampleRate { get; private set; }
    internal int RouteType { get; private set; }
    internal bool RouteChanged { get; private set; }

    internal void Start(AndroidCaptureEffects requested)
    {
        _requested = requested;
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
        ReadOnlySpan<int> rates = [48_000, 44_100, 32_000, 16_000];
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
        SampleRate = Int(_record, Method(recorder, "getSampleRate", "()I"));
        if (SampleRate is < 8_000 or > 96_000) throw new InvalidOperationException("Invalid input rate");
        int session = Int(_record, Method(recorder, "getAudioSessionId", "()I"));
        if (session <= 0) throw new InvalidOperationException("Invalid capture session");
        nint effect = Require(Jni.FindClass("android/media/audiofx/AudioEffect"));
        _releaseEffect = Method(effect, "release", "()V");
        _getEnabled = Method(effect, "getEnabled", "()Z");
        nint enable = Method(effect, "setEnabled", "(Z)I");
        Configure(ref _echo, "AcousticEchoCanceler", session, enable, requested.Echo);
        Configure(ref _noise, "NoiseSuppressor", session, enable, requested.Noise);
        Configure(ref _gain, "AutomaticGainControl", session, enable, requested.Gain);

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

    private void Configure(ref nint effect, string name, int session, nint enable, bool requested)
    {
        string path = "android/media/audiofx/" + name;
        nint type = Require(Jni.FindClass(path));
        nint available = Require(Jni.GetStaticMethodID(type, "isAvailable", "()Z"));
        bool supported = Jni.CallStaticBooleanMethodUnsafe(type, available, null);
        CheckJava();
        if (!supported && !requested) return;
        if (!supported) throw new NotSupportedException(name);
        nint create = Require(Jni.GetStaticMethodID(type, "create", "(I)L" + path + ";"));
        jvalue arg = new() { i = session };
        effect = Require(Jni.CallStaticObjectMethodUnsafe(type, create, &arg));
        arg.z = requested;
        int status = Jni.CallIntMethodUnsafe(effect, enable, &arg);
        CheckJava();
        if (status != 0 || Enabled(effect) != requested) throw new NotSupportedException(name);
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
            nint device = Jni.CallObjectMethodUnsafe(_record, _routedDevice, null);
            CheckJava();
            if (device != 0)
            {
                int id = Int(device, _deviceId);
                RouteType = Int(device, _deviceType);
                Jni.DeleteLocalRef(device);
                RouteChanged = _route != 0 && id != _route;
                _route = id;
                if (RouteChanged) return 0;
            }
            if (_requested != new AndroidCaptureEffects(Enabled(_echo), Enabled(_noise), Enabled(_gain)))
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
        for (int i = 0; i < count; i++) destination[i] = _samples[i] * (1f / 32768);
        return count;
    }

    internal static int OutputRoute(out int route)
    {
        route = 0;
        if (Jni.PushLocalFrame(16) != 0)
        {
            Jni.ExceptionClear();
            return 0;
        }
        try
        {
            nint player = Require(Jni.FindClass("com/unity3d/player/UnityPlayer"));
            nint field = Require(Jni.GetStaticFieldID(player, "currentActivity", "Landroid/app/Activity;"));
            nint activity = Require(Jni.GetStaticObjectField(player, field));
            nint context = Require(Jni.GetObjectClass(activity));
            nint service = Method(context, "getSystemService", "(Ljava/lang/String;)Ljava/lang/Object;");
            jvalue arg = new() { l = Require(Jni.NewStringUTF("audio")) };
            nint manager = Require(Jni.CallObjectMethodUnsafe(activity, service, &arg));
            nint type = Require(Jni.GetObjectClass(manager));
            nint devices = Method(type, "getDevices", "(I)[Landroid/media/AudioDeviceInfo;");
            arg.i = 2;
            nint outputs = Require(Jni.CallObjectMethodUnsafe(manager, devices, &arg));
            nint info = Require(Jni.FindClass("android/media/AudioDeviceInfo"));
            nint getType = Method(info, "getType", "()I");
            nint getId = Method(info, "getId", "()I");
            int mask = 0;
            int endpoints = 0;
            int length = Jni.GetArrayLength(outputs);
            CheckJava();
            for (int i = 0; i < length; i++)
            {
                nint device = Require(Jni.GetObjectArrayElement(outputs, i));
                mask |= 1 << Math.Min(30, Int(device, getType));
                endpoints = unchecked(endpoints * 31 + Int(device, getId));
                Jni.DeleteLocalRef(device);
            }
            nint version = Require(Jni.FindClass("android/os/Build$VERSION"));
            nint sdkField = Require(Jni.GetStaticFieldID(version, "SDK_INT", "I"));
            int sdk = Jni.GetStaticIntField(version, sdkField);
            CheckJava();
            if (sdk >= 31)
            {
                nint current = Method(type, "getCommunicationDevice", "()Landroid/media/AudioDeviceInfo;");
                nint device = Jni.CallObjectMethodUnsafe(manager, current, null);
                CheckJava();
                if (device != 0) endpoints = unchecked(endpoints * 31 + Int(device, getId));
            }
            route = endpoints;
            return mask;
        }
        catch (InvalidOperationException) { return 0; }
        finally { Jni.PopLocalFrame(0); }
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
