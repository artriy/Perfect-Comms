#if STARLIGHT
using System;
using System.Collections.Generic;
using System.Text;

namespace VoiceChatPlugin.VoiceChat;

internal readonly record struct AndroidMicInput(int Id, int Type, string Product);

internal sealed class AndroidMicInputs
{
    private const int BuiltIn = 15;

    internal readonly record struct Route(int Id, int Type)
    {
        internal bool Available => Id >= 0;
        internal bool Accepts(int id, int type) =>
            Id == 0 || (Id > 0 && id > 0 && Type == type && (Type == BuiltIn || Id == id));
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
#endif
