using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Mono.Cecil;
using TypeName = System.Reflection.Metadata.TypeName;

namespace PerfectComms.DependencySanitizer;

internal static class HarmonyHookAudit
{
    private const string HarmonyPatch = "HarmonyLib.HarmonyPatch";
    private const string NativeAddress = "Cpp2ILInjected.AddressAttribute";
    private const string CallAnalysis = "Cpp2ILInjected.CallAnalysis.";
    private const string CallerCount = CallAnalysis + "CallerCountAttribute";
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    internal static void Run(string assemblyPath, string gameStubs)
    {
        using var assembly = AssemblyDefinition.ReadAssembly(assemblyPath);
        var hooks = ReadHooks(assembly.MainModule).ToArray();
        var stubPaths = Directory.GetFiles(gameStubs, "*.dll");
        if (stubPaths.Length == 0)
            throw new InvalidOperationException("No Cpp2IL stub assemblies were found in --game-stubs.");

        var stubs = new List<AssemblyDefinition>();
        try
        {
            var scopes = hooks.Select(static hook => hook.Declaration.AssemblyName)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var searchAll = hooks.Any(static hook => hook.Declaration is { TypeName: not null, AssemblyName: null });
            foreach (var path in stubPaths)
            {
                if (searchAll || scopes.Contains(Path.GetFileNameWithoutExtension(path)))
                    stubs.Add(AssemblyDefinition.ReadAssembly(path));
            }

            Console.WriteLine($"starlight.hook-audit assembly={Path.GetFullPath(assemblyPath)} game-stubs={Path.GetFullPath(gameStubs)}");
            foreach (var group in hooks.GroupBy(hook => Resolve(hook.Declaration, stubs))
                         .OrderBy(static group => group.Key.Target, StringComparer.Ordinal)
                         .ThenBy(static group => group.Key.Assembly, StringComparer.Ordinal)
                         .ThenBy(static group => group.Key.Status, StringComparer.Ordinal))
            {
                var finding = group.Key;
                var patches = string.Join(';', group.Select(static hook => hook.Source)
                    .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
                var forbidden = finding.Forbidden ? "yes" : "no";
                Console.WriteLine($"starlight.hook-audit.target target={finding.Target} assembly={finding.Assembly} " +
                    $"status={finding.Status} forbidden={forbidden} {finding.Evidence} patches={patches}");
            }

            Console.WriteLine("starlight.hook-audit.coverage Declarative HarmonyPatch metadata only. Runtime reflection, manual patches, and TargetMethod/TargetMethods are not evaluated.");
            Console.WriteLine("starlight.hook-audit.call-coverage Direct caller counts are observed native call sites, not unique callers. Zero does not prove inlining or exclude indirect or engine calls.");
        }
        finally
        {
            foreach (var stub in stubs)
                stub.Dispose();
        }
    }

    internal static void RejectForbiddenHooks(ModuleDefinition module)
    {
        foreach (var hook in ReadHooks(module))
        {
            if (IsForbidden(hook.Declaration))
            {
                throw new InvalidOperationException(
                    $"Forbidden Starlight Harmony hook {FormatDeclaration(hook.Declaration)} in {hook.Source}.");
            }
        }
    }

    internal static void RunForbiddenHookSelfTest()
    {
        using var module = ModuleDefinition.CreateModule("HookAuditFixture", ModuleKind.Dll);
        var harmony = new AssemblyNameReference("0Harmony", new Version(1, 0));
        var game = new AssemblyNameReference("Assembly-CSharp", new Version(1, 0));
        var annotation = new TypeReference("HarmonyLib", "HarmonyPatch", module, harmony);
        var menu = new TypeReference("", "MainMenuManager", module, game);
        var typeArgument = new CustomAttributeArgument(module.ImportReference(typeof(Type)), menu);
        var patch = new TypeDefinition("Fixtures", "MenuPatch", TypeAttributes.NotPublic, module.TypeSystem.Object);
        var postfix = new MethodDefinition("Postfix", MethodAttributes.Static | MethodAttributes.Private, module.TypeSystem.Void);
        postfix.Body.GetILProcessor().Emit(Mono.Cecil.Cil.OpCodes.Ret);
        patch.Methods.Add(postfix);
        module.Types.Add(patch);

        patch.CustomAttributes.Add(Annotation(typeArgument, Member("Start")));
        ExpectForbidden("MainMenuManager::Start");
        patch.CustomAttributes.Clear();
        patch.CustomAttributes.Add(Annotation(typeArgument));
        postfix.CustomAttributes.Add(Annotation(Member("LateUpdate")));
        ExpectForbidden("MainMenuManager::LateUpdate");
        postfix.CustomAttributes.Clear();
        postfix.CustomAttributes.Add(Annotation(Member("Update")));
        Check(null);

        CustomAttributeArgument Member(string name) => new(module.TypeSystem.String, name);

        CustomAttribute Annotation(params CustomAttributeArgument[] arguments)
        {
            var constructor = new MethodReference(".ctor", module.TypeSystem.Void, annotation) { HasThis = true };
            var attribute = new CustomAttribute(constructor);
            foreach (var argument in arguments)
            {
                constructor.Parameters.Add(new ParameterDefinition(argument.Type));
                attribute.ConstructorArguments.Add(argument);
            }

            return attribute;
        }

        void ExpectForbidden(string target) => Check($"Forbidden Starlight Harmony hook {target}");

        void Check(string? forbiddenMessage)
        {
            using var stream = new MemoryStream();
            module.Write(stream);
            stream.Position = 0;
            using var compiled = ModuleDefinition.ReadModule(stream);
            try
            {
                RejectForbiddenHooks(compiled);
            }
            catch (InvalidOperationException exception) when (forbiddenMessage is not null &&
                exception.Message.StartsWith(forbiddenMessage, StringComparison.Ordinal))
            {
                return;
            }

            if (forbiddenMessage is not null)
                throw new InvalidOperationException($"Starlight validator self-test failed: expected {forbiddenMessage}.");
        }
    }

    private static IEnumerable<Hook> ReadHooks(ModuleDefinition module)
    {
        foreach (var type in module.GetTypes())
        {
            var classPatch = ReadDeclaration(type, module.Assembly.Name.Name, default, out var hasClassPatch);
            var completeClassPatch = hasClassPatch && classPatch.TypeName is not null && MemberName(classPatch) is not null;
            if (completeClassPatch)
                yield return new(classPatch, type.FullName);

            var hasMethodPatch = false;
            foreach (var method in type.Methods)
            {
                var methodPatch = ReadDeclaration(method, module.Assembly.Name.Name, classPatch, out var hasOwnPatch);
                if (!hasOwnPatch && (!hasClassPatch || completeClassPatch || !IsPatchMethod(method)))
                    continue;

                hasMethodPatch = true;
                yield return new(methodPatch, $"{type.FullName}::{method.Name}");
            }

            if (hasClassPatch && !completeClassPatch && !hasMethodPatch)
                yield return new(classPatch, type.FullName);
        }
    }

    private static bool IsPatchMethod(MethodDefinition method) =>
        method.Name is "Prefix" or "Postfix" or "Transpiler" or "Finalizer" or "ReversePatch" ||
        method.CustomAttributes.Any(static attribute => attribute.AttributeType.FullName is
            "HarmonyLib.HarmonyPrefix" or "HarmonyLib.HarmonyPostfix" or "HarmonyLib.HarmonyTranspiler" or
            "HarmonyLib.HarmonyFinalizer" or "HarmonyLib.HarmonyReversePatch");

    private static Declaration ReadDeclaration(ICustomAttributeProvider provider, string pluginAssembly,
        Declaration declaration, out bool hasPatch)
    {
        hasPatch = false;
        foreach (var attribute in provider.CustomAttributes)
        {
            if (attribute.AttributeType.FullName != HarmonyPatch)
                continue;

            hasPatch = true;
            try
            {
                declaration = ReadPatch(attribute, pluginAssembly, declaration);
            }
            catch (Exception exception) when (exception is FormatException or DecoderFallbackException)
            {
                declaration = declaration with { Undecoded = true };
            }
        }

        return declaration;
    }

    private static Declaration ReadPatch(CustomAttribute attribute, string pluginAssembly, Declaration declaration)
    {
        var blob = new PatchBlob(attribute.GetBlob());
        if (blob.ReadUInt16() != 1)
            return declaration with { Undecoded = true };

        var signature = attribute.Constructor.Parameters;
        var typeNameString = signature.Count == 3 && signature[0].ParameterType.FullName == "System.String" &&
            signature[1].ParameterType.FullName == "System.String";
        for (var index = 0; index < signature.Count; index++)
        {
            switch (signature[index].ParameterType.FullName)
            {
                case "System.Type":
                case "System.String" when typeNameString && index == 0:
                    if (blob.ReadString() is { } name)
                    {
                        if (!TypeName.TryParse(name, out var type) || !type.IsSimple)
                            return declaration with { Undecoded = true };

                        declaration = declaration with
                        {
                            TypeName = type.FullName.Replace('+', '/'),
                            AssemblyName = type.AssemblyName?.Name ?? (typeNameString ? null : pluginAssembly)
                        };
                    }
                    break;
                case "System.String":
                    if (blob.ReadString() is { } member)
                        declaration = declaration with { Member = member };
                    break;
                case "HarmonyLib.MethodType":
                    declaration = declaration with { MethodKind = blob.ReadInt32() };
                    break;
                case "System.Type[]":
                    var length = blob.ReadArrayLength(1);
                    if (length >= 0)
                    {
                        var parameters = new TypeName[length];
                        for (var parameter = 0; parameter < length; parameter++)
                        {
                            if (!TypeName.TryParse(blob.ReadString(), out var parameterType))
                                return declaration with { Undecoded = true };

                            parameters[parameter] = parameterType;
                        }
                        declaration = declaration with { Parameters = parameters, Variations = null };
                    }
                    break;
                case "HarmonyLib.ArgumentType[]":
                    var count = blob.ReadArrayLength(sizeof(int));
                    if (count > 0)
                    {
                        var variations = new int[count];
                        for (var parameter = 0; parameter < count; parameter++)
                            variations[parameter] = blob.ReadInt32();
                        if (count != declaration.Parameters?.Length || variations.Any(static kind => kind is < 0 or > 3))
                            return declaration with { Undecoded = true };

                        declaration = declaration with { Variations = variations };
                    }
                    break;
                default:
                    return declaration with { Undecoded = true };
            }
        }

        return blob.ReadUInt16() == 0 && blob.IsEmpty ? declaration : declaration with { Undecoded = true };
    }

    private ref struct PatchBlob(ReadOnlySpan<byte> bytes)
    {
        private ReadOnlySpan<byte> _bytes = bytes;

        internal readonly bool IsEmpty => _bytes.IsEmpty;

        internal ushort ReadUInt16() => BinaryPrimitives.ReadUInt16LittleEndian(Take(sizeof(ushort)));

        internal int ReadInt32() => BinaryPrimitives.ReadInt32LittleEndian(Take(sizeof(int)));

        internal int ReadArrayLength(int elementSize)
        {
            var count = ReadInt32();
            if (count < -1 || count > _bytes.Length / elementSize)
                throw new FormatException("Invalid custom attribute array length.");

            return count;
        }

        internal string? ReadString()
        {
            var first = Take(1)[0];
            if (first == 0xff)
                return null;

            var length = first switch
            {
                < 0x80 => first,
                < 0xc0 => ((first & 0x3f) << 8) | Take(1)[0],
                < 0xe0 => ((first & 0x1f) << 24) | (Take(1)[0] << 16) | (Take(1)[0] << 8) | Take(1)[0],
                _ => throw new FormatException("Invalid custom attribute string length.")
            };
            return StrictUtf8.GetString(Take(length));
        }

        private ReadOnlySpan<byte> Take(int length)
        {
            if (length > _bytes.Length)
                throw new FormatException("Truncated custom attribute.");

            var consumed = _bytes[..length];
            _bytes = _bytes[length..];
            return consumed;
        }
    }

    private static string? MemberName(Declaration declaration) => declaration.MethodKind.GetValueOrDefault() switch
    {
        0 when !string.IsNullOrEmpty(declaration.Member) => declaration.Member,
        1 when !string.IsNullOrEmpty(declaration.Member) => "get_" + declaration.Member,
        2 when !string.IsNullOrEmpty(declaration.Member) => "set_" + declaration.Member,
        3 => ".ctor",
        4 => ".cctor",
        7 => "Finalize",
        8 when !string.IsNullOrEmpty(declaration.Member) => "add_" + declaration.Member,
        9 when !string.IsNullOrEmpty(declaration.Member) => "remove_" + declaration.Member,
        _ => null
    };

    private static bool IsForbidden(Declaration declaration) =>
        declaration.TypeName == "MainMenuManager" && declaration.MethodKind.GetValueOrDefault() == 0 &&
        declaration.Member is "Start" or "LateUpdate";

    private static string FormatDeclaration(Declaration declaration) =>
        $"{declaration.TypeName ?? "?"}::{MemberName(declaration) ?? declaration.Member ?? "?"}" +
        $"({(declaration.Parameters is null ? "*" : string.Join(',', declaration.Parameters.Select((type, index) =>
            type.FullName + (declaration.Variations?[index] switch { 1 or 2 => "&", 3 => "*", _ => "" }))))})";

    private static Finding Resolve(Declaration declaration, List<AssemblyDefinition> stubs)
    {
        var forbidden = IsForbidden(declaration);
        var member = MemberName(declaration);
        var assembly = declaration.AssemblyName ?? "?";
        var target = FormatDeclaration(declaration);
        if (declaration.Undecoded || declaration.TypeName is null || member is null)
            return new(target, assembly, "incomplete", forbidden, "detail=missing-or-unsupported-annotation");

        var types = stubs.Where(stub => declaration.AssemblyName is null ||
                StringComparer.OrdinalIgnoreCase.Equals(stub.Name.Name, declaration.AssemblyName))
            .Select(stub => stub.MainModule.GetType(declaration.TypeName)).OfType<TypeDefinition>().ToArray();
        if (types.Length == 0)
            return new(target, assembly, "no-target", forbidden, "detail=type-not-in-stubs");
        if (types.Length > 1)
            return new(target, assembly, "ambiguous", forbidden, $"candidate-types={types.Length}");

        var candidates = types[0].Methods.Where(method => method.Name == member && MatchesParameters(method, declaration)).ToArray();
        if (candidates.Length != 1)
            return new(target, assembly, candidates.Length == 0 ? "no-target" : "ambiguous", forbidden,
                $"candidate-methods={candidates.Length}");

        var match = candidates[0];
        var parameters = string.Join(',', match.Parameters.Select(static parameter => parameter.ParameterType.FullName));
        var arity = match.HasGenericParameters ? $"`{match.GenericParameters.Count}" : "";
        return new($"{match.DeclaringType.FullName}::{match.Name}{arity}({parameters})", match.Module.Assembly.Name.Name,
            "matched", forbidden, ReadNativeEvidence(match));
    }

    private static bool MatchesParameters(MethodDefinition method, Declaration declaration)
    {
        if (declaration.Parameters is not { } parameters)
            return true;
        if (parameters.Length != method.Parameters.Count)
            return false;

        for (var index = 0; index < parameters.Length; index++)
        {
            var actual = method.Parameters[index].ParameterType;
            var element = (declaration.Variations?[index] ?? 0) switch
            {
                0 => actual,
                1 or 2 => (actual as ByReferenceType)?.ElementType,
                3 => (actual as PointerType)?.ElementType,
                _ => null
            };
            if (element is null || !MatchesType(element, parameters[index]))
                return false;
        }

        return true;
    }

    private static bool MatchesType(TypeReference actual, TypeName expected)
    {
        if (actual is OptionalModifierType or RequiredModifierType)
            return MatchesType(((TypeSpecification)actual).ElementType, expected);
        if (expected.IsArray)
            return actual is ArrayType array && array.Rank == expected.GetArrayRank() &&
                array.IsVector == expected.IsSZArray && MatchesType(array.ElementType, expected.GetElementType());
        if (expected.IsByRef)
            return actual is ByReferenceType byRef && MatchesType(byRef.ElementType, expected.GetElementType());
        if (expected.IsPointer)
            return actual is PointerType pointer && MatchesType(pointer.ElementType, expected.GetElementType());

        var scope = actual.Scope is ModuleDefinition module ? module.Assembly.Name.Name : actual.Scope.Name;
        var wantedScope = expected.AssemblyName?.Name;
        if (wantedScope is not null && !StringComparer.OrdinalIgnoreCase.Equals(scope, wantedScope) &&
            !(expected.FullName.StartsWith("System.", StringComparison.Ordinal) &&
              IsCoreLibrary(scope) && IsCoreLibrary(wantedScope)))
            return false;

        if (!expected.IsConstructedGenericType)
            return actual.FullName == expected.FullName.Replace('+', '/');
        if (actual is not GenericInstanceType generic || !MatchesType(generic.ElementType, expected.GetGenericTypeDefinition()))
            return false;

        var arguments = expected.GetGenericArguments();
        if (arguments.Length != generic.GenericArguments.Count)
            return false;
        for (var index = 0; index < arguments.Length; index++)
        {
            if (!MatchesType(generic.GenericArguments[index], arguments[index]))
                return false;
        }
        return true;
    }

    private static bool IsCoreLibrary(string scope) => scope is "mscorlib" or "System.Private.CoreLib" or "System.Runtime" or "netstandard";

    private static string ReadNativeEvidence(MethodDefinition method)
    {
        var attributes = method.CustomAttributes;
        var address = attributes.FirstOrDefault(static attribute => attribute.AttributeType.FullName == NativeAddress);
        var length = ReadAttributeField(address, "Length") as string;
        var rva = ReadAttributeField(address, "RVA") as string;
        var offset = ReadAttributeField(address, "Offset") as string;
        var deduplicated = attributes.Any(static attribute => attribute.AttributeType.FullName == CallAnalysis + "DeduplicatedMethodAttribute");
        var unsupported = attributes.Any(static attribute => attribute.AttributeType.FullName == CallAnalysis + "CallAnalysisNotSupportedAttribute");
        var count = attributes.FirstOrDefault(static attribute => attribute.AttributeType.FullName == CallerCount);
        var directCalls = ReadAttributeField(count, "Count") ?? (count?.ConstructorArguments.Count == 1
            ? count.ConstructorArguments[0].Value : null);
        var native = length is not null && length.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
            ulong.TryParse(length.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var bytes)
                ? bytes == 0 ? "no-native-body" : "present"
                : address is null && method.Module.GetType(NativeAddress) is not null ? "no-native-body" : "unavailable";
        var countAvailable = native == "present" && !deduplicated && !unsupported && directCalls is int and >= 0;
        var calls = countAvailable ? ((int)directCalls!).ToString(CultureInfo.InvariantCulture) : "unavailable";
        var analysis = deduplicated ? unsupported ? "deduplicated,unsupported" : "deduplicated" :
            unsupported ? "unsupported" : countAvailable ? "observed" : "unavailable";
        return $"native={native} rva={rva ?? "unavailable"} offset={offset ?? "unavailable"} length={length ?? "unavailable"} " +
            $"direct-callers={calls} analysis={analysis}";
    }

    private static object? ReadAttributeField(CustomAttribute? attribute, string name) =>
        attribute?.Fields.FirstOrDefault(field => field.Name == name).Argument.Value;

    private readonly record struct Declaration(string? TypeName, string? AssemblyName, string? Member, int? MethodKind,
        TypeName[]? Parameters, int[]? Variations, bool Undecoded);

    private readonly record struct Hook(Declaration Declaration, string Source);

    private readonly record struct Finding(string Target, string Assembly, string Status, bool Forbidden, string Evidence);
}
