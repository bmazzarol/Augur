using Microsoft.CodeAnalysis;

namespace Augur;

/// <summary>
/// Every diagnostic Augur can report, so a broken declaration points at the
/// code that caused it instead of crashing the compiler with AD0001.
/// </summary>
internal static class Descriptors
{
    private const string Category = "Augur";

    /// <summary>
    /// Generic [CompileTime] methods are not supported in the first release because
    /// the frozen result has to be one concrete value per argument set.
    /// </summary>
    public static readonly DiagnosticDescriptor GenericMethodsNotSupported =
        new DiagnosticDescriptor(
            "AUGUR002",
            "Generic methods are not supported",
            "[CompileTime] method '{0}' is generic; Augur supports only non-generic methods in this release",
            Category,
            DiagnosticSeverity.Error,
            isEnabledByDefault: true,
            description: "Augur freezes the result of each call into a static field. Generic methods would need a frozen value per type argument, which Tier 1 does not support."
        );

    /// <summary>
    /// The return value of a [CompileTime] method must be serializable back into C#
    /// source, otherwise there is nothing to intercept the call with.
    /// </summary>
    public static readonly DiagnosticDescriptor UnsupportedReturnType = new DiagnosticDescriptor(
        "AUGUR003",
        "Unsupported return type",
        "[CompileTime] method '{0}' returns '{1}' which cannot be serialized to C# source{2}. Supported types are the primitives, string, char, enums, the date and time types, types that round-trip through a well-known parse shape - a static Parse(string) or TryParse, IParsable<TSelf> or IUtf8SpanParsable<TSelf> - tuples, structs, classes and collections of them.",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Augur embeds the result of the method in the generated source. Primitives, strings, chars, enums, the date and time types, types that round-trip through the well-known parse shape, tuples, structs and classes whose state is all serializable, and collections of those can be written back as literals."
    );

    /// <summary>
    /// A frozen value is written into the generated file as a literal. A value
    /// that is too big to inline stops being a win, so Augur refuses it instead
    /// of emitting a source file nobody can read.
    /// </summary>
    public static readonly DiagnosticDescriptor FrozenValueTooLarge = new DiagnosticDescriptor(
        "AUGUR004",
        "Frozen value is too large to emit",
        "[CompileTime] method '{0}' produces a value that serializes to {1} characters. Augur writes frozen values as literals, and the limit is {2} characters.",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Augur inlines the frozen value at every call site. A value larger than the limit makes the generated file unreadable and the build slower for no gain."
    );

    /// <summary>
    /// Arguments must be constant expressions, because Augur has to be able to
    /// evaluate them in the compiler process. A call site that reads a runtime
    /// value is not frozen; the original method answers it instead.
    /// </summary>
    public static readonly DiagnosticDescriptor ArgumentNotConstant = new DiagnosticDescriptor(
        "AUGUR005",
        "Argument must be a constant expression",
        "Argument '{0}' of [CompileTime] method '{1}' is not a constant expression, so this call runs at runtime instead. Augur can only evaluate literals and expressions of literals, consts and enum members.",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Augur executes the method at compile time, so every argument must be evaluable without any runtime state. A call site whose argument cannot be evaluated is left alone and the original method runs there."
    );

    /// <summary>
    /// The temporary compilation used to run the method did not emit.
    /// </summary>
    public static readonly DiagnosticDescriptor ExecutionEmitFailed = new DiagnosticDescriptor(
        "AUGUR006",
        "Compile-time execution failed to compile",
        "Augur could not compile the host project to execute [CompileTime] method '{0}': {1}",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Augur emits the compilation in memory to run the annotated method. If the project does not compile, the method cannot run."
    );

    /// <summary>
    /// The method ran but threw.
    /// </summary>
    public static readonly DiagnosticDescriptor ExecutionFailed = new DiagnosticDescriptor(
        "AUGUR007",
        "Compile-time execution threw",
        "[CompileTime] method '{0}' threw during compile-time execution: {1}",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "A [CompileTime] method should be a pure function of its arguments. Exceptions during execution are reported as diagnostics."
    );

    /// <summary>
    /// The method returned a value Augur could not write back as source.
    /// </summary>
    public static readonly DiagnosticDescriptor SerializationFailed = new DiagnosticDescriptor(
        "AUGUR008",
        "Result serialization failed",
        "Augur could not serialize the result of [CompileTime] method '{0}': {1}",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "The method ran at compile time, but the returned value could not be turned into a C# literal."
    );

    /// <summary>
    /// Interceptors are a C# 12 feature; without them the frozen value has no
    /// way to replace the call.
    /// </summary>
    public static readonly DiagnosticDescriptor InterceptorsRequireCSharp12 =
        new DiagnosticDescriptor(
            "AUGUR009",
            "Interceptors require C# 12 or later",
            "Augur replaces calls to [CompileTime] method '{0}' with an interceptor, which requires LangVersion 12 or later",
            Category,
            DiagnosticSeverity.Error,
            isEnabledByDefault: true,
            description: "Augur uses interceptors to substitute the frozen result at each call site. Interceptors are available from C# 12."
        );

    /// <summary>
    /// A [CompileTime] method declared with a domain is turned into a table the
    /// interceptor indexes instead of a single frozen value.
    /// </summary>
    public static readonly DiagnosticDescriptor FrozenDomainInvalid = new DiagnosticDescriptor(
        "AUGUR011",
        "Frozen domain is not usable",
        "[CompileTime] method '{0}' declares a domain {1} that is not usable: a domain needs one integral parameter with no ref or default, constant integer bounds the parameter type can represent, min not greater than max, and no more than {2} values",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "A domain turns a [CompileTime] method into a lookup table. The interceptor indexes that table with the argument, so the method must take exactly one integral argument, the bounds must be constants the argument type can hold, and the table must fit in the build."
    );

    /// <summary>
    /// Roslyn could not turn a call site into an interceptable location.
    /// </summary>
    public static readonly DiagnosticDescriptor CallNotInterceptable = new DiagnosticDescriptor(
        "AUGUR010",
        "Call site could not be intercepted",
        "Augur could not intercept this call to [CompileTime] method '{0}', so it will run at runtime instead",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Some calls cannot be intercepted by Roslyn. The frozen value is not used for that call site."
    );

    /// <summary>
    /// The interceptor is emitted inside the receiver's own type, so the target
    /// is always reachable from it. The compile-time wrapper is not: it names the
    /// method from 'Augur.Internal.Execution', so whatever the wrapper has to
    /// name has to be public or internal.
    /// </summary>
    public static readonly DiagnosticDescriptor TargetNotAccessible = new DiagnosticDescriptor(
        "AUGUR015",
        "The target is not accessible from the generated code",
        "[CompileTime] method '{0}' cannot be frozen because {1}. Augur executes the method from namespace 'Augur.Internal.Execution', so the method, every type that contains it, and - for a domain - its return type must be public or internal.",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Augur runs the method from namespace 'Augur.Internal.Execution'. Private, protected and file scoped declarations are invisible to that namespace, so they cannot be executed at compile time. The interceptor itself is a part of the receiver's type and sees everything; it is the execution that needs the target nameable from outside."
    );

    /// <summary>
    /// An async target hands back a state machine that nobody awaits inside the
    /// compiler, so there is no result to freeze - and whatever the body does
    /// would run in the compiler process before the refusal lands.
    /// </summary>
    public static readonly DiagnosticDescriptor AsyncTargetNotSupported = new DiagnosticDescriptor(
        "AUGUR018",
        "An async method cannot be frozen",
        "[CompileTime] method '{0}' is async, and a frozen method cannot be async: nothing awaits the task, so the value Augur would freeze is the state machine, not the result. Keep the method synchronous, or drop the attribute and let it run at runtime.",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Augur executes the method in the compiler and writes the result back as a literal. An async method returns a state machine that nobody awaits inside the compiler, so there is no result to freeze, and the body would have run in the compiler process."
    );

    /// <summary>
    /// A frozen dictionary result is written as an ImmutableDictionary literal,
    /// and that type lives in System.Collections.Immutable. A compilation that
    /// does not reference it cannot compile the literal, so the target is
    /// reported instead of emitting generated source that fails to build. A
    /// frozen list is a collection expression the compiler types by the
    /// declaration, so it needs no reference of its own.
    /// </summary>
    public static readonly DiagnosticDescriptor FrozenDictionaryNeedsImmutable =
        new DiagnosticDescriptor(
            "AUGUR023",
            "Frozen dictionaries need System.Collections.Immutable",
            "[CompileTime] method '{0}' returns a frozen dictionary, which Augur writes as an ImmutableDictionary literal, but the compilation does not reference System.Collections.Immutable",
            Category,
            DiagnosticSeverity.Error,
            isEnabledByDefault: true,
            description: "A frozen IReadOnlyDictionary or ImmutableDictionary result is written as an ImmutableDictionary literal so a caller cannot mutate it. ImmutableDictionary lives in System.Collections.Immutable, which a compilation targeting netstandard2.0, netstandard2.1 or .NET Framework may not reference."
        );

    /// <summary>
    /// A local function carries the attribute, but Roslyn cannot intercept a
    /// call to it, so the attribute does nothing and the author is left guessing.
    /// </summary>
    public static readonly DiagnosticDescriptor LocalFunctionNotSupported =
        new DiagnosticDescriptor(
            "AUGUR021",
            "The target is a local function",
            "[CompileTime] local function '{0}' cannot be frozen. Roslyn intercepts calls to methods declared on a type, and a function declared inside a statement has no call site a generator can rewrite. Declare it on a type instead.",
            Category,
            DiagnosticSeverity.Error,
            isEnabledByDefault: true,
            description: "Augur freezes a value by replacing a call with an interceptor. A local function is not a member of a type, so there is no interceptor to generate and the attribute has no effect."
        );

    /// <summary>
    /// C# forbids an interceptor in the global namespace (CS9206), and a partial
    /// part has to sit in the receiver's own namespace, so a receiver in the
    /// global namespace can never carry one.
    /// </summary>
    public static readonly DiagnosticDescriptor ReceiverInGlobalNamespace =
        new DiagnosticDescriptor(
            "AUGUR024",
            "The receiver is in the global namespace",
            "[CompileTime] method '{0}' cannot be frozen because its containing type is in the global namespace. An interceptor cannot be declared in the global namespace, so move the type into a namespace and add that namespace to InterceptorsNamespaces.",
            Category,
            DiagnosticSeverity.Error,
            isEnabledByDefault: true,
            description: "The interceptor is emitted as a partial part of the receiver's containing type, in that type's namespace. C# refuses an interceptor in the global namespace, so the receiver has to live in a namespace the consumer has opted into."
        );

    /// <summary>
    /// The interceptor is a partial part of the receiver's containing type, so
    /// every level of the containing chain has to be declared partial, or the
    /// compiler reports CS0260 on the generated part.
    /// </summary>
    public static readonly DiagnosticDescriptor ContainingTypeNotPartial = new DiagnosticDescriptor(
        "AUGUR025",
        "The containing type must be partial",
        "[CompileTime] method '{0}' cannot be frozen because '{1}' is not declared partial. Augur emits the interceptor as a part of the containing type, and a part without a matching partial declaration is an error.",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Augur emits the interceptor as a partial part of the receiver's containing type. Every level of the containing chain must carry the partial modifier, or the generated part has nothing to merge with."
    );

    /// <summary>
    /// An instance target is executed on a fresh receiver the compiler
    /// constructs, so the receiver needs a parameterless constructor the
    /// wrapper can call from outside the type.
    /// </summary>
    public static readonly DiagnosticDescriptor InstanceTargetNotConstructible =
        new DiagnosticDescriptor(
            "AUGUR026",
            "The instance target has no accessible parameterless constructor",
            "[CompileTime] instance method '{0}' cannot be frozen because '{1}' has no accessible parameterless constructor. Augur constructs the receiver in the compiler to run the method, so the constructor must be callable from outside the type.",
            Category,
            DiagnosticSeverity.Error,
            isEnabledByDefault: true,
            description: "Augur executes an instance method on a fresh receiver it constructs in the compiler process. The construction happens from namespace 'Augur.Internal.Execution', so a public or internal parameterless constructor is required - a struct always has one."
        );

    /// <summary>
    /// A target with no call site has nothing to freeze, and the attribute is
    /// doing nothing without saying so.
    /// </summary>
    public static readonly DiagnosticDescriptor TargetHasNoCallSite = new DiagnosticDescriptor(
        "AUGUR022",
        "The target has no call site Augur can intercept",
        "[CompileTime] method '{0}' has no call site Augur can intercept, so nothing is frozen from it. Either the method is never called, or no call matched the declaration Augur collected, as with a method declared inside a generic type.",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Augur freezes a value by replacing a call with an interceptor. With no call to replace, the attribute has no effect and the method runs at runtime."
    );
}
