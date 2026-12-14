using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace VoiceChatPlugin.VoiceChat;

// Vendored from Reactor (NuclearPowered/Reactor, LGPL) so we can patch IL2CPP
// compiler-generated coroutine state machines (e.g. InnerNetClient.HandleGameDataInner)
// the same way Reactor does, WITHOUT a Reactor dependency. Only used when Reactor is
// absent; when Reactor is loaded, VoiceJoinGuard stands down and Reactor drives this.
internal sealed class Il2CppStateMachineWrapper<T, TParameter>
{
    private readonly PropertyInfo _instance;
    private readonly PropertyInfo _state;
    private readonly PropertyInfo _parameter;

    internal MethodInfo MoveNext { get; }

    internal Il2CppStateMachineWrapper(string methodName, string parameterName)
    {
        var machine = typeof(T).GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)
            .Single(type => type.Name.Contains(methodName, StringComparison.Ordinal));
        MoveNext = AccessTools.Method(machine, "MoveNext", Type.EmptyTypes);
        _instance = AccessTools.Property(machine, "__4__this");
        _state = AccessTools.Property(machine, "__1__state");
        _parameter = AccessTools.Property(machine, parameterName);
        if (MoveNext?.ReturnType != typeof(bool) || MoveNext.IsStatic
            || _instance?.PropertyType != typeof(T) || !_instance.CanRead
            || _state?.PropertyType != typeof(int) || !_state.CanRead || !_state.CanWrite
            || _parameter?.PropertyType != typeof(TParameter) || !_parameter.CanRead)
            throw new MissingMemberException($"Unexpected coroutine layout for {machine}.");
    }

    internal bool IsInitial(object machine) => (int)_state.GetValue(machine)! == 0;
    internal T Instance(object machine) => (T)_instance.GetValue(machine)!;
    internal TParameter Parameter(object machine) => (TParameter)_parameter.GetValue(machine)!;
    internal void Complete(object machine) => _state.SetValue(machine, -1);
}
