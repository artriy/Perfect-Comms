#if STARLIGHT
using System;
using System.Collections.Generic;
using System.Text;

namespace VoiceChatPlugin.VoiceChat;

internal readonly record struct AndroidMicInput(int Id, int Type, string Product);

internal sealed class AndroidMicInputs
{
    private const int BuiltIn = 15;
    internal const int BluetoothTimeoutMs = 30_000;

    internal readonly record struct Route(int Id, int Type)
    {
        internal bool Available => Id >= 0;
        internal bool Bluetooth => Type is 7 or 26;
        internal bool Accepts(int id, int type) =>
            Id == 0 || (Id > 0 && id > 0 && Type == type && (Type == BuiltIn || Id == id));
    }

    internal struct BluetoothOutputs(int type, string address)
    {
        private int _strength;
        internal int Index { get; private set; } = -1;

        internal void Add(int outputType, string outputAddress, int index)
        {
            if (type != outputType) return;
            bool hidden = address is "" or "02:00:00:00:00:00" || outputAddress is "" or "02:00:00:00:00:00";
            if (!hidden && !address.Equals(outputAddress, StringComparison.OrdinalIgnoreCase)) return;
            int strength = hidden ? 1 : 2;
            if (strength < _strength) return;
            Index = strength == _strength ? -1 : index;
            _strength = strength;
        }
    }

    private readonly record struct Choice(Route Route, VoiceDeviceInfo Device, string Status);
    private readonly List<Choice> _choices = new();
    private readonly AndroidMicInput[] _inputs;

    internal AndroidMicInputs(AndroidMicInput[] inputs)
    {
        _inputs = inputs;
        foreach (var input in inputs)
        {
            string? kind = Kind(input.Type);
            if (input.Id <= 0 || kind == null) continue;
            bool builtIn = input.Type == BuiltIn;
            if (builtIn && _choices.Exists(c => c.Device.Id == "android:built-in")) continue;
            string product = builtIn ? string.Empty : input.Product;
            string id = builtIn ? "android:built-in" :
                $"android:{input.Type}:{Convert.ToBase64String(Encoding.UTF8.GetBytes(product))}";
            string name = kind;
            if (product.Length != 0 && !string.Equals(kind, product, StringComparison.OrdinalIgnoreCase))
                name = $"{kind}: {product}";
            if (!builtIn && Array.Exists(inputs, other => other.Id != input.Id &&
                other.Type == input.Type && other.Product == product))
            {
                id += $":{input.Id}";
                name = $"{kind} #{input.Id}: {product}".TrimEnd(' ', ':');
            }
            _choices.Add(new Choice(new Route(input.Id, input.Type), new VoiceDeviceInfo(id, name, false), "Using " + name));
        }
        _choices.Sort(static (a, b) => a.Device.Id == b.Device.Id ? 0 :
            a.Device.Id == "android:built-in" ? -1 : b.Device.Id == "android:built-in" ? 1 :
            string.CompareOrdinal(a.Device.Id, b.Device.Id));
    }

    internal bool Matches(AndroidMicInput[] inputs) => _inputs.AsSpan().SequenceEqual(inputs);

    internal bool ShowPicker(string savedId) => _choices.Count > 1 || savedId.Length != 0;

    internal void AddDevices(List<VoiceDeviceInfo> devices)
    {
        foreach (var choice in _choices) devices.Add(choice.Device);
    }

    internal Route Resolve(string preference)
    {
        if (preference.Length == 0) return default;
        foreach (var choice in _choices)
            if (choice.Device.Id == preference) return choice.Route;
        return new Route(-1, 0);
    }

    internal string Using(int routeId, int type)
    {
        foreach (var choice in _choices)
            if (choice.Route.Accepts(routeId, type)) return choice.Status;
        return type == BuiltIn ? "Using Built-in mic" : "Android default (mic unknown)";
    }

    internal static string Rejection(int type) => Kind(type) is { } kind
        ? $"Mic paused: Android chose {kind}. Try Default."
        : "Mic paused: select Default or reconnect.";

    private static string? Kind(int type) => type switch
    {
        BuiltIn => "Built-in mic",
        3 => "Wired headset",
        7 or 26 => "Bluetooth mic",
        11 or 12 or 22 => "USB mic",
        5 => "Line input",
        _ => null
    };
}

internal struct AndroidOutputRoute
{
    private int _rate, _devices, _endpoints, _communication;
    private int _restoreRate, _restoreCommunication;
    private long _restoreDeadline;
    private bool _bluetooth;

    internal bool Update(int rate, int devices, int endpoints, int communication, int requested)
    {
        bool expected = false;
        if (requested != 0)
        {
            if (!_bluetooth)
            {
                _restoreRate = _rate;
                _restoreCommunication = _communication;
            }
            _bluetooth = true;
            _restoreDeadline = 0;
            expected = communication == requested || communication == _communication;
        }
        else if (_bluetooth)
        {
            long now = Environment.TickCount64;
            if (_restoreDeadline == 0) _restoreDeadline = now + AndroidMicInputs.BluetoothTimeoutMs;
            expected = now < _restoreDeadline && (rate == _rate || rate == _restoreRate) &&
                (communication == _communication || communication == _restoreCommunication);
            if (!expected || (rate == _restoreRate && communication == _restoreCommunication))
                _bluetooth = false;
        }
        bool changed = _rate != 0 && (devices != _devices || endpoints != _endpoints ||
            (!expected && (rate != _rate || communication != _communication)));
        if (changed) _bluetooth = false;
        _rate = rate;
        _devices = devices;
        _endpoints = endpoints;
        _communication = communication;
        return changed;
    }
}
#endif
