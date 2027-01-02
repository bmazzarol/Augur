using System.Collections;
using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using Firebreak;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Augur;

/// <summary>
/// The annotated methods run inside the compiler and their results are
/// frozen as literals here.
/// </summary>
public sealed partial class SourceGenerator
{
    private static Result<ImmutableArray<ComputedValue>> Execute(
        Target target,
        Compilation compilation,
        ImmutableArray<Invocation> invocations,
        int targetIndex
    )
    {
        var groups = target.HasDomain
            ? new List<ArgumentGroup> { new ArgumentGroup("domain", invocations[0], invocations) }
            : GroupByArguments(invocations);
        var attributeNode = target.AttributeNode;

        // The wrapper is executed inside the compiler process, so its referenced
        // assemblies have to resolve while the frozen values are computed. The
        // handler is process wide, so it is registered for the whole freeze and
        // removed in the finally to keep the compiler clean.
        var assemblyPaths = ReferencePaths(compilation);
        var resolver = new ResolveEventHandler(
            (_, args) => ResolveAssembly(args.Name, assemblyPaths)
        );

        try
        {
            AppDomain.CurrentDomain.AssemblyResolve += resolver;

            // CompileWrapper compiles and loads the wrapper, and the FlatMap
            // stage freezes the values from it. The stage carries AUGUR007:
            // freezing the wrapper values is the compile-time execution, so a
            // throw inside the stage reports that instead of the generic
            // FB0001.
            return CompileWrapper(target, compilation, groups, targetIndex, attributeNode)
                .FlatMap(
                    wrapperType => FreezeValues(wrapperType, target, groups, attributeNode),
                    Descriptors.ExecutionFailed
                );
        }
        finally
        {
            AppDomain.CurrentDomain.AssemblyResolve -= resolver;
        }
    }

    private static Result<Type> CompileWrapper(
        Target target,
        Compilation compilation,
        List<ArgumentGroup> groups,
        int targetIndex,
        SyntaxNode attributeNode
    )
    {
        var wrapper = BuildWrapper(target, groups, targetIndex);
        return CompileAndLoadWrapper(
            compilation,
            wrapper,
            WrapperNamespace + ".Wrapper_" + targetIndex.ToString(CultureInfo.InvariantCulture),
            attributeNode,
            target.MethodName,
            Descriptors.ExecutionEmitFailed
        );
    }

    // The wrapper compile-and-load shared by the frozen-value path and the
    // rewrite path: the source goes into the host compilation, emits in memory,
    // and the loaded wrapper type comes back for invocation. The descriptor is
    // the stage's own failure id, so a rewrite evaluation reports AUGUR031 and
    // a freeze reports AUGUR006 from the same machinery.
    private static Result<Type> CompileAndLoadWrapper(
        Compilation compilation,
        string wrapper,
        string wrapperTypeName,
        SyntaxNode attributeNode,
        string methodName,
        DiagnosticDescriptor emitFailed
    )
    {
        var parseOptions = (CSharpParseOptions)compilation.SyntaxTrees.First().Options;
        var wrapperTree = CSharpSyntaxTree.ParseText(wrapper, parseOptions);

        // The wrapper is added to the host compilation with its own options.
        // Forcing a library output kind is not safe: a project that uses
        // top-level statements only gets its implicit Main when the compilation
        // is an executable, so the throwaway emit fails with CS8805.
        var executionCompilation = compilation.AddSyntaxTrees(wrapperTree);

        using var peStream = new MemoryStream();
        var emitResult = executionCompilation.Emit(peStream);

        if (!emitResult.Success)
        {
            return Result.Err<Type>(
                EmitFailure(emitResult.Diagnostics, attributeNode, emitFailed, methodName)
            );
        }

        return LoadWrapper(
            compilation,
            peStream,
            wrapperTypeName,
            attributeNode,
            methodName,
            emitFailed
        );
    }

    private static GenerationError EmitFailure(
        ImmutableArray<Diagnostic> diagnostics,
        SyntaxNode attributeNode,
        DiagnosticDescriptor emitFailed,
        string methodName
    )
    {
        var messages = diagnostics
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .Take(5)
            .Select(diagnostic => diagnostic.ToString());

        return GenerationError.AtFormat(
            emitFailed,
            attributeNode,
            methodName,
            Concatenate(messages, "; ")
        );
    }

    // The wrapper bytes are loaded back into the compiler process to get the
    // frozen values. AssemblyResolve handlers are process wide, so the resolver
    // is removed in the finally block to keep the compiler clean.
    // The file paths of the host's loadable references. A reference the
    // domain lives in - another library - is not on the generator's probe
    // path; loading it into the default context is what lets the wrapper's
    // references bind by name. The host's reference set carries the binding
    // surface - a reference assembly for a project reference, not its
    // executable payload - so the payload's path is derived beside it: the
    // ref path's obj/ref counterpart under bin. A candidate with no file on
    // disk is skipped; a reference the loader cannot bind fails the stage,
    // and the wrapper reports what it actually needed.
    private static IEnumerable<string> HostReferencePaths(Compilation compilation) =>
        compilation
            .References.OfType<PortableExecutableReference>()
            .Select(static reference => reference.FilePath)
            .Where(static path => path is not null)
            .SelectMany(
                static path => CandidatePaths(path!).Where(static candidate =>
                    File.Exists(candidate)
                )
            );

    private static IEnumerable<string> CandidatePaths(string referencePath)
    {
        // The implementation first: it is the payload the wrapper executes,
        // and the reference assembly that follows then loses the name.
        var implPath = ImplPathFor(referencePath);
        if (implPath is not null)
        {
            yield return implPath;
        }

        yield return referencePath;
    }

    // The executable counterpart of a reference assembly's path:
    // <root>/obj/<cfg>/<tfm>/ref/<name>.dll becomes
    // <root>/bin/<cfg>/<tfm>/<name>.dll. Null when the path does not follow
    // the convention - a package reference's payload loads where it lies.
    private static string? ImplPathFor(string referencePath)
    {
        var fileName = Path.GetFileName(referencePath);
        var segments = (Path.GetDirectoryName(referencePath) ?? string.Empty)
            .Split(Path.DirectorySeparatorChar);

        var refIndex = Array.FindIndex(
            segments,
            static segment => string.Equals(segment, "ref", StringComparison.Ordinal)
        );
        var objIndex = Array.FindIndex(
            segments,
            static segment => string.Equals(segment, "obj", StringComparison.Ordinal)
        );
        if (refIndex < 0 || objIndex < 0 || objIndex >= refIndex)
        {
            return null;
        }

        var implSegments = segments
            .Take(refIndex)
            .Select((segment, index) => index == objIndex ? "bin" : segment)
            .Append(fileName);
        return string.Join(Path.DirectorySeparatorChar.ToString(), implSegments);
    }

    private static Result<Type> LoadWrapper(
        Compilation compilation,
        MemoryStream peStream,
        string wrapperTypeName,
        SyntaxNode attributeNode,
        string methodName,
        DiagnosticDescriptor emitFailed
    )
    {
        // The wrapper loads into the generator's process, off the host's probe
        // path: a reference the domain lives in - another library - is bound
        // by name at invoke time. Loading the host's file references first
        // puts them in the default load context, where the wrapper's
        // references resolve. The host's reference set carries reference
        // assemblies for binding; they cannot load for execution, and the
        // implementation assembly beside them carries the real payload.
        foreach (var path in HostReferencePaths(compilation))
        {
            try
            {
                Assembly.LoadFrom(path);
            }
            catch (BadImageFormatException)
            {
                // A reference assembly: binding metadata, not executable
                // payload.
            }
            catch (FileLoadException)
            {
                // A second copy of an assembly the load context already
                // holds - the reference assembly after its implementation.
            }
            catch (FileNotFoundException)
            {
                // A framework reference the host provides under a path this
                // process cannot see; the context already holds what the
                // wrapper executes against.
            }
        }

        var assembly = Assembly.Load(peStream.ToArray());
        var wrapperType = assembly.GetType(wrapperTypeName);

        return Result.From(
            wrapperType,
            GenerationError.AtFormat(emitFailed, attributeNode, methodName)
        );
    }

    private static Result<ImmutableArray<ComputedValue>> FreezeValues(
        Type wrapperType,
        Target target,
        List<ArgumentGroup> groups,
        SyntaxNode attributeNode
    )
    {
        // Every group freezes independently, and one bad group fails the whole
        // freeze: a partial frozen set is not a value the renderer can write.
        // Collect keeps every failure and drops the values with it.
        return Result.Collect(
            groups.Select(
                (group, index) => Freeze(wrapperType, target, group, index, attributeNode)
            )
        );
    }

    private static Result<ComputedValue> Freeze(
        Type wrapperType,
        Target target,
        ArgumentGroup group,
        int index,
        SyntaxNode attributeNode
    )
    {
        var call = wrapperType.GetMethod("Call" + index.ToString(CultureInfo.InvariantCulture));

        // The chain reads as stages: invoke, freeze, size-check, assemble.
        // Every stage carries the descriptor its own failures report, so an
        // exception that escapes a stage lands on that stage's diagnostic id
        // instead of the generic FB0001. From carries the one check that
        // happens before the chain: a wrapper with no call for this argument
        // set fails at the attribute instead of invoking a null method.
        return Result
            .From(
                call,
                GenerationError.AtFormat(
                    Descriptors.ExecutionEmitFailed,
                    attributeNode,
                    target.MethodName,
                    "the wrapper has no call for this argument set"
                )
            )
            // InvokeCall catches its own invocation failures, so the
            // descriptor only guards the lookup before the try: a throw
            // there is still the execution stage failing, AUGUR007.
            .FlatMap(c => InvokeCall(c, target, group), Descriptors.ExecutionFailed)
            // FreezeValue refuses types and serializes the value; a throw
            // there is the serialization stage failing, AUGUR008.
            .FlatMap(
                value => FreezeValue(target, value, attributeNode),
                Descriptors.SerializationFailed
            )
            // WithinLimit only measures the frozen text against the budget.
            // A throw there is the sizing stage failing, AUGUR004.
            .FlatMap(
                frozen => WithinLimit(frozen, target, attributeNode),
                Descriptors.FrozenValueTooLarge
            )
            // Assembling the ComputedValue is the last step of the
            // compile-time execution, so a throw there reports AUGUR007.
            .Map(frozen => Assemble(target, frozen, group), Descriptors.ExecutionFailed);
    }

    // The final stage of the Freeze chain: the shape decision and the frozen
    // text become the value the renderer writes.
    private static ComputedValue Assemble(Target target, FrozenResult frozen, ArgumentGroup group)
    {
        var intercepts = group
            .Invocations.SelectMany(invocation => invocation.InterceptsAttributes)
            .ToImmutableArray();

        // A frozen declaration always gets a per call site literal, even when
        // its contents are already immutable: the literal is immutable, but its
        // elements may be mutable collections, and a caller who casts past the
        // interface should not reach into a value another caller shares. The
        // choice is deliberate for immutable contents too - Case92 and Case100
        // pin it - so a frozen call never hands out a shared instance.
        // Everything else follows the value's own type.
        var mutable =
            target.Surface != FrozenSurface.Runtime
            || (frozen.FrozenType is not null && Serializer.IsMutable(frozen.FrozenType));
        var shape = (target.HasDomain, mutable) switch
        {
            (true, true) => ValueShape.MutableTable,
            (true, false) => ValueShape.Table,
            (false, true) => ValueShape.Mutable,
            _ => ValueShape.Plain,
        };

        return new ComputedValue(frozen.Text, intercepts, shape, frozen.Entries);
    }

    // A frozen value has to fit in the generated file. A domain gets a larger
    // budget than a single value because the whole range is written out.
    private static Result<FrozenResult> WithinLimit(
        FrozenResult frozen,
        Target target,
        SyntaxNode attributeNode
    )
    {
        var limit = target.HasDomain ? MaxDomainSerializedLength : MaxSerializedLength;
        if (frozen.Text.Length <= limit)
        {
            return Result.Ok(frozen);
        }

        return Result.Err<FrozenResult>(
            GenerationError.AtFormat(
                Descriptors.FrozenValueTooLarge,
                attributeNode,
                target.MethodName,
                frozen.Text.Length.ToString(CultureInfo.InvariantCulture),
                limit.ToString(CultureInfo.InvariantCulture)
            )
        );
    }

    // The frozen result is written back as a literal. A domain freezes the whole
    // range into one array literal; everything else is serialized on its own.
    private static Result<FrozenResult> FreezeValue(
        Target target,
        object? value,
        SyntaxNode attributeNode
    )
    {
        var frozenType = value?.GetType();
        if (frozenType is not null && !Serializer.CanSerialize(frozenType))
        {
            return Result.Err<FrozenResult>(
                GenerationError.AtFormat(
                    Descriptors.UnsupportedReturnType,
                    attributeNode,
                    target.MethodName,
                    frozenType.FullName ?? frozenType.Name,
                    DescribeReason(frozenType)
                )
            );
        }

        if (target.HasDomain && value is IEnumerable table)
        {
            return FreezeDomain(target, table, frozenType!, attributeNode);
        }

        // The serializer locates the failure at the call site, naming the
        // method and the reason, so the FlatMap stage only has to wrap the
        // text into the frozen result.
        return Serializer
            .Serialize(value, target.Surface, attributeNode, target.MethodName)
            .FlatMap(
                text => Result.Ok(new FrozenResult(text, ImmutableArray<string>.Empty, frozenType)),
                Descriptors.SerializationFailed
            );
    }

    // The reason AUGUR003 appends to the refusal: the offending member of a
    // struct or class, or nothing when the type itself has no literal form.
    private static string DescribeReason(Type type) =>
        Serializer.DescribeFailure(type) is string reason ? ". " + reason : string.Empty;

    private static Result<FrozenResult> FreezeDomain(
        Target target,
        IEnumerable table,
        Type frozenType,
        SyntaxNode attributeNode
    )
    {
        var entries = new List<string>();
        foreach (var element in table)
        {
            // The declared surface applies to domain entries too: a method
            // declared IReadOnlyList<T> or IReadOnlyDictionary<K, V> freezes
            // every entry of its table as an immutable literal, exactly as a
            // single frozen value does.
            if (Serializer.Serialize(element, target.Surface).Try(out var entry))
            {
                entries.Add(entry);
            }
        }

        // A domain table is shared by every call site, so a mutable element type
        // cannot live in the table: handing the same array to two callers means
        // one caller's edit shows up in the other. Those domains are emitted as a
        // switch instead, which builds a fresh value per call.
        if (entries.Count != target.DomainMax - target.DomainMin + 1)
        {
            var elementType = frozenType.GetGenericArguments()[0];
            return Result.Err<FrozenResult>(
                GenerationError.AtFormat(
                    Descriptors.UnsupportedReturnType,
                    attributeNode,
                    target.MethodName,
                    elementType.FullName ?? elementType.Name,
                    DescribeReason(elementType)
                )
            );
        }

        var text = "new " + target.ReturnTypeDisplay + "[] { " + Concatenate(entries, ", ") + " }";

        return Result.Ok(
            new FrozenResult(text, entries.ToImmutableArray(), frozenType.GetGenericArguments()[0])
        );
    }

    private static Result<object> InvokeCall(MethodInfo call, Target target, ArgumentGroup group)
    {
        // The method ran inside the compiler, so a throw is reported at the call
        // site rather than crashing the generator.
        var callSite = group.First.Tree.GetRoot().FindNode(group.First.Span);

        try
        {
            return Result.Ok(call.Invoke(null, Array.Empty<object>()));
        }
        catch (TargetInvocationException ex)
        {
            return Result.Err<object>(
                GenerationError.AtFormat(
                    Descriptors.ExecutionFailed,
                    callSite,
                    target.MethodName,
                    ex.InnerException?.Message ?? ex.Message
                )
            );
        }
        catch (Exception ex)
        {
            return Result.Err<object>(
                GenerationError.AtFormat(
                    Descriptors.ExecutionFailed,
                    callSite,
                    target.MethodName,
                    ex.Message
                )
            );
        }
    }

    private static List<ArgumentGroup> GroupByArguments(ImmutableArray<Invocation> invocations)
    {
        var order = new List<string>();
        var groups = new Dictionary<string, List<Invocation>>(StringComparer.Ordinal);

        foreach (var invocation in invocations)
        {
            // The length prefix records every argument boundary: "|" is a valid
            // C# operator, so argument text can contain the delimiter, and
            // M(1|2, 3) and M(1, 2|3) must not share one key - the group would
            // freeze the first call site's arguments for both.
            var key = Concatenate(
                invocation.ArgumentExpressions.Select(argument => argument.Length + ":" + argument),
                "|"
            );
            if (!groups.TryGetValue(key, out var list))
            {
                list = new List<Invocation>();
                groups[key] = list;
                order.Add(key);
            }

            list.Add(invocation);
        }

        var result = order
            .Select(key =>
            {
                var list = groups[key];
                return new ArgumentGroup(key, list[0], list.ToImmutableArray());
            })
            .ToList();

        return result;
    }

    private static Dictionary<string, string> ReferencePaths(Compilation compilation)
    {
        var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (
            var path in compilation
                .References.Where(r => r is PortableExecutableReference)
                .Cast<PortableExecutableReference>()
                .Select(peReference => peReference.FilePath)
                .Where(path => path is not null)
        )
        {
            var name = Path.GetFileNameWithoutExtension(path);
            if (!paths.ContainsKey(name))
            {
                paths[name] = path!;
            }
        }

        return paths;
    }

    private static Assembly? ResolveAssembly(string assemblyName, Dictionary<string, string> paths)
    {
        var name = new AssemblyName(assemblyName).Name;
        if (name is null)
        {
            return null;
        }

        if (paths.TryGetValue(name, out var path) && File.Exists(path))
        {
            try
            {
                return Assembly.Load(File.ReadAllBytes(path));
            }
            catch (Exception)
            {
                return null;
            }
        }

        return null;
    }
}
