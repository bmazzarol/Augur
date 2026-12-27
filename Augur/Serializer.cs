using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using Firebreak;
using Microsoft.CodeAnalysis.CSharp;

namespace Augur;

/// <summary>
/// Turns the result of a compile-time method call back into C# source that
/// recreates the same value at runtime.
/// </summary>
internal static partial class Serializer
{
    /// <summary>
    /// Whether a frozen value of <paramref name="type" /> can be changed by the
    /// code that receives it, and so must not be shared between call sites.
    /// </summary>
    /// <param name="type">The type of the frozen value.</param>
    /// <returns>True when the value must not be shared between call sites.</returns>
    public static bool IsMutable(Type type)
    {
        if (type.IsArray)
        {
            return true;
        }

        // The top type carries no state a literal could honour, and an enum is
        // a value: neither is ever shared as a mutable instance.
        if (type == typeof(object) || type.IsEnum)
        {
            return false;
        }

        if (type.IsGenericType)
        {
            var definition = type.GetGenericTypeDefinition();
            var arguments = type.GetGenericArguments();

            if (definition == typeof(Nullable<>))
            {
                return IsMutable(arguments[0]);
            }

            if (IsTuple(type))
            {
                return arguments.Any(IsMutable);
            }

            if (
                definition == typeof(List<>)
                || definition == typeof(IList<>)
                || definition == typeof(IReadOnlyList<>)
                || definition == typeof(IEnumerable<>)
                || definition == typeof(ICollection<>)
                || definition == typeof(IReadOnlyCollection<>)
                || definition == typeof(Dictionary<,>)
                || definition == typeof(IDictionary<,>)
                || definition == typeof(IReadOnlyDictionary<,>)
            )
            {
                return true;
            }

            if (FrozenCollectionName(definition) is not null)
            {
                // A frozen container is shared only when everything inside it is
                // immutable; a dictionary's key can be immutable while its value
                // is mutable, so any mutable argument makes it mutable.
                return arguments.Any(IsMutable);
            }
        }

        if (!type.IsValueType)
        {
            // A class is a reference: each call site freezes its own instance.
            // The immutable string is the exception, and a class Augur cannot
            // freeze at all is never shared either.
            return type != typeof(string) && CanSerialize(type);
        }

        // A struct is shared only when no member can change after construction.
        return HasMutableState(type);
    }

    // A struct with a mutable field can be changed by the code that receives
    // it. A record struct's mutability lives in its backing fields: a plain
    // record struct's are writable, a readonly record struct's are not. The
    // generated properties cannot tell an init accessor from a set one on
    // netstandard2.0, so only non-record structs consult them.
    private static bool HasMutableState(Type type)
    {
        foreach (var field in type.GetFields(DeclaredStateBindingFlags))
        {
            if (!field.IsInitOnly)
            {
                return true;
            }
        }

        if (IsRecord(type))
        {
            return false;
        }

        foreach (var property in type.GetProperties(DeclaredStateBindingFlags))
        {
            if (property.GetSetMethod() is { } setter && !setter.IsPrivate)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether a value of <paramref name="type" /> can be written as a C#
    /// literal. Primitives, strings, chars, enums, the date and time types,
    /// tuples, structs and classes whose state is all serializable, and lists,
    /// dictionaries and arrays of those types are supported; anything else is
    /// not.
    /// </summary>
    /// <param name="type">The type to check.</param>
    /// <returns>True when <see cref="Serialize" /> can handle the type.</returns>
    public static bool CanSerialize(Type type)
    {
        if (IsPrimitive(type) || IsDateAndTime(type))
        {
            return true;
        }

        // The top type carries no state of its own: a frozen value is typed by
        // the instance, so there is nothing a literal can honour.
        if (type == typeof(object))
        {
            return false;
        }

        if (type.IsEnum)
        {
            return true;
        }

        if (type.IsArray)
        {
            // A rank 2 or higher array has no literal form.
            if (type.GetArrayRank() > 1)
            {
                return false;
            }

            return CanSerialize(type.GetElementType()!);
        }

        // A tuple is a struct whose state is its items: every item must be
        // serializable, and the literal form is the tuple literal.
        if (IsTuple(type))
        {
            return type.GetGenericArguments().All(CanSerialize);
        }

        if (!type.IsGenericType)
        {
            return CanSerializeObject(type);
        }

        var definition = type.GetGenericTypeDefinition();
        var arguments = type.GetGenericArguments();

        // A boxed nullable holds its underlying value, so the path is the same.
        if (definition == typeof(Nullable<>))
        {
            return CanSerialize(arguments[0]);
        }

        if (
            definition == typeof(List<>)
            || definition == typeof(IList<>)
            || definition == typeof(IReadOnlyList<>)
            || definition == typeof(IEnumerable<>)
            || definition == typeof(ICollection<>)
            || definition == typeof(IReadOnlyCollection<>)
        )
        {
            return CanSerialize(arguments[0]);
        }

        if (
            definition == typeof(Dictionary<,>)
            || definition == typeof(IDictionary<,>)
            || definition == typeof(IReadOnlyDictionary<,>)
        )
        {
            return CanSerialize(arguments[0]) && CanSerialize(arguments[1]);
        }

        if (CanSerializeFrozenCollection(definition, arguments))
        {
            return true;
        }

        // A generic struct or class is a plain object: its members are its state.
        return CanSerializeObject(type);
    }

    // A struct or a class freezes when its state members are all serializable
    // and no declared state a literal cannot reproduce exists.
    private static bool CanSerializeObject(Type type)
    {
        return (
            HiddenMembers(type).Length == 0
            && StateMembers(type).All(member => CanSerialize(member.Type))
        );
    }

    // The same four families FrozenCollectionName maps and the generator's
    // SurfaceFor maps to a FrozenSurface; keep the three in step.
    private static bool CanSerializeFrozenCollection(Type definition, Type[] arguments)
    {
        return definition.FullName switch
        {
            "System.Collections.Immutable.ImmutableArray`1"
            or "System.Collections.Immutable.ImmutableList`1"
            or "System.Collections.Immutable.ImmutableHashSet`1" => CanSerialize(arguments[0]),
            "System.Collections.Immutable.ImmutableDictionary`2" => CanSerialize(arguments[0])
                && CanSerialize(arguments[1]),
            _ => false,
        };
    }

    // The declared instance state of a type, whatever its visibility.
    private static readonly BindingFlags DeclaredStateBindingFlags =
        BindingFlags.Instance
        | BindingFlags.Public
        | BindingFlags.NonPublic
        | BindingFlags.DeclaredOnly;

    /// <summary>
    /// The reason <paramref name="type" /> cannot be written as a literal, or
    /// null when it can. For a struct or class the reason names the offending
    /// member, so the build output points at the field instead of the type.
    /// </summary>
    /// <param name="type">The type to describe.</param>
    /// <returns>The reason, or null when the type serializes.</returns>
    public static string? DescribeFailure(Type type)
    {
        if (CanSerialize(type))
        {
            return null;
        }

        return DescribeMemberFailure(type, string.Empty);
    }

    // Names the first member a literal cannot reproduce, deepest first: a
    // nested struct reports the full member path, and a type with no state a
    // literal could write - IntPtr, Guid, a rank 2 array - leaves the naming
    // to its caller.
    private static string? DescribeMemberFailure(Type type, string path)
    {
        if (CanSerialize(type))
        {
            return null;
        }

        var members = StateMembers(type);
        if (members.Length == 0)
        {
            return null;
        }

        var hidden = HiddenMembers(type);
        if (hidden.Length > 0)
        {
            return MemberReason(path, hidden[0]);
        }

        foreach (var member in members)
        {
            if (CanSerialize(member.Type))
            {
                continue;
            }

            return (
                DescribeMemberFailure(member.Type, JoinPath(path, member.Name))
                ?? MemberReason(path, member)
            );
        }

        return null;
    }

    private static string MemberReason(string path, StateMember member) =>
        $"Member '{JoinPath(path, member.Name)}' of type '{TypeName(member.Type)}' has no literal form";

    // One piece of state a literal has to reproduce, with the member that
    // reads it. A record's state is its compiler-generated backing fields,
    // while any other type's state is its public fields and public settable
    // properties.
    private readonly record struct StateMember(
        string Name,
        Type Type,
        bool Settable,
        MemberInfo Member
    );

    private static StateMember[] StateMembers(Type type)
    {
        if (IsRecord(type))
        {
            return type.GetFields(DeclaredStateBindingFlags)
                .Where(IsBackingField)
                .Select(field => new StateMember(
                    Unmangle(field.Name),
                    field.FieldType,
                    Settable: false,
                    field
                ))
                .ToArray();
        }

        var members = new List<StateMember>();
        foreach (var field in type.GetFields(DeclaredStateBindingFlags).Where(f => f.IsPublic))
        {
            members.Add(new StateMember(field.Name, field.FieldType, !field.IsInitOnly, field));
        }

        foreach (
            var property in type.GetProperties(DeclaredStateBindingFlags)
                .Where(HasPublicAccessorPair)
        )
        {
            if (IsRecordScaffolding(property))
            {
                continue;
            }

            members.Add(
                new StateMember(property.Name, property.PropertyType, Settable: true, property)
            );
        }

        return members.ToArray();
    }

    // Declared state a literal cannot reproduce: private fields, get-only or
    // privately-set properties, and a class's readonly fields. A struct's
    // readonly fields are not hidden - a constructor reproduces them.
    private static StateMember[] HiddenMembers(Type type)
    {
        if (IsRecord(type))
        {
            return Array.Empty<StateMember>();
        }

        var hidden = new List<StateMember>();
        foreach (var field in type.GetFields(DeclaredStateBindingFlags))
        {
            if (IsBackingField(field))
            {
                continue;
            }

            if (!field.IsPublic || (!type.IsValueType && field.IsInitOnly))
            {
                hidden.Add(new StateMember(field.Name, field.FieldType, Settable: false, field));
            }
        }

        hidden.AddRange(
            type.GetProperties(DeclaredStateBindingFlags)
                .Where(property =>
                    !HasPublicAccessorPair(property) && !IsRecordScaffolding(property)
                )
                .Select(property => new StateMember(
                    property.Name,
                    property.PropertyType,
                    Settable: false,
                    property
                ))
        );

        return hidden.ToArray();
    }

    // A record struct: its state lives in compiler-generated backing fields.
    private static bool IsRecord(Type type) =>
        type.IsValueType && type.GetFields(DeclaredStateBindingFlags).Any(IsBackingField);

    // The eight ValueTuple generic definitions, one per arity: an eighth
    // element nests inside the seventh slot, so these cover every tuple.
    private static readonly Type[] TupleDefinitions =
    {
        typeof(ValueTuple<>),
        typeof(ValueTuple<,>),
        typeof(ValueTuple<,,>),
        typeof(ValueTuple<,,,>),
        typeof(ValueTuple<,,,,>),
        typeof(ValueTuple<,,,,,>),
        typeof(ValueTuple<,,,,,,>),
        typeof(ValueTuple<,,,,,,,>),
    };

    private static bool IsTuple(Type type) =>
        type.IsGenericType && TupleDefinitions.Contains(type.GetGenericTypeDefinition());

    private static bool IsBackingField(FieldInfo field) =>
        field.Name.EndsWith("k__BackingField", StringComparison.Ordinal);

    private static string Unmangle(string name) => name.Substring(1, name.IndexOf('>') - 1);

    private static bool HasPublicAccessorPair(PropertyInfo property) =>
        property.GetIndexParameters().Length == 0
        && property.GetGetMethod() is { IsPublic: true }
        && property.GetSetMethod() is { IsPublic: true };

    // A record's compiler-generated scaffolding: EqualityContract carries the
    // runtime type for record equality, not the author's state.
    private static bool IsRecordScaffolding(PropertyInfo property) =>
        string.Equals(property.Name, "EqualityContract", StringComparison.Ordinal);

    private static string JoinPath(string path, string name) =>
        path.Length > 0 ? path + "." + name : name;

    private static object? ReadState(StateMember member, object value) =>
        member.Member is FieldInfo field
            ? field.GetValue(value)
            : ((PropertyInfo)member.Member).GetValue(value);

    /// <summary>
    /// Serializes <paramref name="value" /> into a C# expression. A failure is
    /// a Firebreak error so the generator can report it against the method
    /// instead of throwing.
    /// </summary>
    /// <param name="value">The value produced at compile time.</param>
    /// <param name="surface">
    /// The literal form the declared return type asks for; <see cref="FrozenSurface.Runtime" />
    /// renders by the value's own type.
    /// </param>
    /// <returns>The C# expression, or a located failure.</returns>
    public static Result<string> Serialize(
        object? value,
        FrozenSurface surface = FrozenSurface.Runtime
    )
    {
        try
        {
            // One builder for the whole literal: RenderValue and the {% call %}
            // helpers thread it through nested items.
            var builder = new StringBuilder();
            RenderValue(builder, value, surface);
            return FirebreakPipeline.Ok(builder.ToString());
        }
        catch (NotSupportedException ex)
        {
            return FirebreakPipeline.Err<string>(
                GenerationError.Unlocated(Descriptors.SerializationFailed, ex.Message)
            );
        }
    }

    private static void RenderValue(
        StringBuilder builder,
        object? value,
        FrozenSurface surface = FrozenSurface.Runtime,
        string path = ""
    )
    {
        if (value is null)
        {
            builder.Append("null");
            return;
        }

        // The declared surface wins: a read-only or frozen declaration freezes a
        // literal the compiler types by the declaration, even when the body built
        // a mutable collection. A runtime surface renders by the value's own type.
        if (RenderSurface(builder, value, surface))
        {
            return;
        }

        var type = value.GetType();

        if (IsPrimitive(type))
        {
            RenderPrimitive(builder, value, type);
            return;
        }

        if (type.IsEnum)
        {
            RenderEnum(builder, value, type);
            return;
        }

        if (type.IsArray)
        {
            RenderArrayValue(builder, value, type);
            return;
        }

        if (IsDateAndTime(type))
        {
            RenderDateAndTime(builder, value, type);
            return;
        }

        if (IsTuple(type))
        {
            RenderTuple(builder, value, type, path);
            return;
        }

        if (type.IsGenericType)
        {
            RenderGenericCollection(builder, value, type, path);
            return;
        }

        // A struct or a class: the literal reproduces its state members.
        RenderStructOrClass(builder, value, type, path);
    }

    // A tuple is written as the tuple literal the compiler types by the
    // declaration; ValueTuple's Item fields hold the same state, in order.
    private static void RenderTuple(StringBuilder builder, object value, Type type, string path)
    {
        builder.Append('(');
        var first = true;
        foreach (var field in type.GetFields())
        {
            if (!first)
            {
                builder.Append(", ");
            }

            first = false;
            RenderValue(
                builder,
                field.GetValue(value),
                FrozenSurface.Runtime,
                JoinPath(path, field.Name)
            );
        }

        builder.Append(')');
    }

    private static void RenderStructOrClass(
        StringBuilder builder,
        object value,
        Type type,
        string path
    )
    {
        var hidden = HiddenMembers(type);
        if (hidden.Length > 0)
        {
            throw new NotSupportedException(MemberReason(path, hidden[0]));
        }

        // The top type carries no state of its own; the value's own type does.
        if (type == typeof(object))
        {
            throw new NotSupportedException(
                "Cannot serialize a value of type 'object' into C# source"
            );
        }

        if (type.IsValueType)
        {
            if (IsRecord(type))
            {
                // A record's state is its backing fields, and its primary
                // constructor takes them in declaration order: a constructor
                // expression is the faithful form.
                RenderConstructorCall(builder, value, type, StateMembers(type), path);
                return;
            }

            RenderStruct(builder, value, type, path);
            return;
        }

        RenderClass(builder, value, type, path);
    }

    // A struct's readonly fields have no initializer form, so a constructor
    // that takes them reproduces the state; any remaining settable members go
    // through an object initializer.
    private static void RenderStruct(StringBuilder builder, object value, Type type, string path)
    {
        var members = StateMembers(type);
        var settable = members.Where(member => member.Settable).ToArray();
        var readonlyMembers = members.Where(member => !member.Settable).ToArray();

        if (readonlyMembers.Length == 0)
        {
            RenderInitializer(builder, type, settable, value, path);
            return;
        }

        // A constructor that takes every member is the cleanest form; one that
        // takes only the readonly members reproduces them, and any remaining
        // settable members go through an object initializer.
        var all = FindMatchingConstructor(type, members);
        if (all is not null)
        {
            RenderConstructorCall(builder, value, type, members, path);
            return;
        }

        RenderConstructorCall(builder, value, type, readonlyMembers, path);

        if (settable.Length > 0)
        {
            builder.Append(" { ");
            RenderInitializerMembers(builder, settable, value, path);
            builder.Append(" }");
        }
    }

    // A class freezes as an object initializer over its settable state; a
    // constructor-only class waits for a later release.
    private static void RenderClass(StringBuilder builder, object value, Type type, string path)
    {
        if (type.GetConstructor(Type.EmptyTypes) is null)
        {
            throw new NotSupportedException(
                "'"
                    + TypeName(type)
                    + "' has no parameterless constructor, so Augur cannot write it as an object initializer"
            );
        }

        RenderInitializer(builder, type, StateMembers(type), value, path);
    }

    private static void RenderInitializer(
        StringBuilder builder,
        Type type,
        StateMember[] members,
        object value,
        string path
    )
    {
        builder.Append("new " + TypeName(type));
        if (members.Length == 0)
        {
            builder.Append("()");
            return;
        }

        builder.Append(" { ");
        RenderInitializerMembers(builder, members, value, path);
        builder.Append(" }");
    }

    private static void RenderInitializerMembers(
        StringBuilder builder,
        StateMember[] members,
        object value,
        string path
    )
    {
        var first = true;
        foreach (var member in members)
        {
            if (!first)
            {
                builder.Append(", ");
            }

            first = false;
            builder.Append(member.Name + " = ");
            RenderValue(
                builder,
                ReadState(member, value),
                FrozenSurface.Runtime,
                JoinPath(path, member.Name)
            );
        }
    }

    // A constructor whose parameters match the members by name, in order.
    // The probe on a real compiler confirmed CoreCLR's reflection field order
    // is declaration order, so a record struct's primary constructor maps one
    // to one; a struct's readonly fields match a constructor the same way.
    private static void RenderConstructorCall(
        StringBuilder builder,
        object value,
        Type type,
        StateMember[] members,
        string path
    )
    {
        var ctor = FindMatchingConstructor(type, members);
        if (ctor is null)
        {
            throw new NotSupportedException(
                "'" + TypeName(type) + "' has members no constructor takes"
            );
        }

        builder.Append("new " + TypeName(type) + "(");
        var parameters = ctor.GetParameters();
        for (var i = 0; i < parameters.Length; i++)
        {
            if (i > 0)
            {
                builder.Append(", ");
            }

            var member = members.Single(candidate =>
                string.Equals(
                    candidate.Name,
                    parameters[i].Name,
                    StringComparison.OrdinalIgnoreCase
                )
            );
            RenderValue(
                builder,
                ReadState(member, value),
                FrozenSurface.Runtime,
                JoinPath(path, member.Name)
            );
        }

        builder.Append(')');
    }

    private static ConstructorInfo? FindMatchingConstructor(Type type, StateMember[] members)
    {
        foreach (var ctor in type.GetConstructors())
        {
            var parameters = ctor.GetParameters();
            if (parameters.Length != members.Length)
            {
                continue;
            }

            if (
                parameters
                    .Select(parameter => parameter.Name)
                    .SequenceEqual(
                        members.Select(member => member.Name),
                        StringComparer.OrdinalIgnoreCase
                    )
            )
            {
                return ctor;
            }
        }

        return null;
    }

    private static bool RenderSurface(StringBuilder builder, object value, FrozenSurface surface)
    {
        switch (surface)
        {
            case FrozenSurface.FrozenList:
                RenderCollectionValue(builder, value);
                return true;
            case FrozenSurface.FrozenDictionary:
                RenderImmutableDictionaryValue(builder, value);
                return true;
            default:
                return false;
        }
    }

    private static void RenderCollectionValue(StringBuilder builder, object value)
    {
        if (value is IDictionary)
        {
            throw new NotSupportedException(
                "a collection result of type '" + TypeName(value.GetType()) + "' is a dictionary"
            );
        }

        if (value is not IEnumerable enumerable)
        {
            throw new NotSupportedException(
                "a collection result of type '" + TypeName(value.GetType()) + "' does not enumerate"
            );
        }

        RequireNotDefaultImmutableArray(value);

        builder.RenderCollectionLiteral(enumerable);
    }

    private static void RenderArrayValue(StringBuilder builder, object value, Type type)
    {
        if (type.GetArrayRank() > 1)
        {
            throw new NotSupportedException(
                "a rank "
                    + type.GetArrayRank().ToString(CultureInfo.InvariantCulture)
                    + " array has no literal form"
            );
        }

        builder.RenderArrayLiteral(TypeName(type.GetElementType()!), (Array)value);
    }

    // A frozen declaration's surface is decided before the runtime type, so a
    // frozen value never reaches here; a runtime value keeps its own type's literal.
    private static void RenderGenericCollection(
        StringBuilder builder,
        object value,
        Type type,
        string path
    )
    {
        var definition = type.GetGenericTypeDefinition();
        var arguments = type.GetGenericArguments();

        if (
            definition == typeof(List<>)
            || definition == typeof(IList<>)
            || definition == typeof(IReadOnlyList<>)
            || definition == typeof(IEnumerable<>)
            || definition == typeof(ICollection<>)
            || definition == typeof(IReadOnlyCollection<>)
        )
        {
            builder.RenderEnumerableLiteral(TypeName(arguments[0]), (IEnumerable)value);
            return;
        }

        if (
            definition == typeof(Dictionary<,>)
            || definition == typeof(IDictionary<,>)
            || definition == typeof(IReadOnlyDictionary<,>)
        )
        {
            builder.RenderDictionaryLiteral(
                TypeName(arguments[0]),
                TypeName(arguments[1]),
                (IDictionary)value
            );
            return;
        }

        RenderFrozenCollection(builder, value, type, definition, path);
    }

    // The generator targets netstandard2.0, where the immutable types are
    // absent, so the names are strings; AUGUR023 reports a consumer lacking them.
    private const string ImmutableArrayName = "global::System.Collections.Immutable.ImmutableArray";

    private const string ImmutableListName = "global::System.Collections.Immutable.ImmutableList";

    private const string ImmutableHashSetName =
        "global::System.Collections.Immutable.ImmutableHashSet";

    private const string ImmutableDictionaryName =
        "global::System.Collections.Immutable.ImmutableDictionary";

    // FrozenCollectionName, CanSerializeFrozenCollection and the generator's
    // SurfaceFor map the same four families; keep them in step.
    private static string? FrozenCollectionName(Type definition)
    {
        return definition.FullName switch
        {
            "System.Collections.Immutable.ImmutableArray`1" => ImmutableArrayName,
            "System.Collections.Immutable.ImmutableList`1" => ImmutableListName,
            "System.Collections.Immutable.ImmutableHashSet`1" => ImmutableHashSetName,
            "System.Collections.Immutable.ImmutableDictionary`2" => ImmutableDictionaryName,
            _ => null,
        };
    }

    // Cutout templates hold the wrapping; {% call %} helpers append items into
    // the builder, so no intermediate string is allocated per render.

    // A collection expression names no type - the compiler selects it from the
    // declaration.
    private const string CollectionLiteralTemplate = "[{% call RenderCollectionItems(items) %}]";

    // A runtime-surface literal names its own type, so it converts to any
    // declaration the value converts to.
    private const string ArrayLiteralTemplate =
        "new {{ elementType }}[] { {% call RenderCollectionItems(items) %} }";

    private const string EnumerableLiteralTemplate =
        "new global::System.Collections.Generic.List<{{ elementType }}> "
        + "{ {% call RenderCollectionItems(items) %} }";

    private const string CreateLiteralTemplate =
        "{{ collectionName }}.Create<{{ elementType }}>"
        + "({% call RenderCreateItems(items, elementType) %})";

    private const string DictionaryLiteralTemplate =
        "new global::System.Collections.Generic.Dictionary<{{ keyType }}, {{ valueType }}> "
        + "{ {% call RenderDictionaryEntries(entries) %} }";

    private const string ImmutableDictionaryLiteralTemplate =
        "{{ immutableDictionaryName }}<{{ keyType }}, {{ valueType }}>.Empty"
        + "{% call RenderImmutableEntries(entries) %}";

    [Cutout.Template(CollectionLiteralTemplate)]
    private static partial void RenderCollectionLiteral(
        this StringBuilder builder,
        IEnumerable items
    );

    [Cutout.Template(ArrayLiteralTemplate)]
    private static partial void RenderArrayLiteral(
        this StringBuilder builder,
        string elementType,
        IEnumerable items
    );

    [Cutout.Template(EnumerableLiteralTemplate)]
    private static partial void RenderEnumerableLiteral(
        this StringBuilder builder,
        string elementType,
        IEnumerable items
    );

    [Cutout.Template(CreateLiteralTemplate)]
    private static partial void RenderCreateLiteral(
        this StringBuilder builder,
        string collectionName,
        string elementType,
        IEnumerable items
    );

    [Cutout.Template(DictionaryLiteralTemplate)]
    private static partial void RenderDictionaryLiteral(
        this StringBuilder builder,
        string keyType,
        string valueType,
        IDictionary entries
    );

    [Cutout.Template(ImmutableDictionaryLiteralTemplate)]
    private static partial void RenderImmutableDictionaryLiteral(
        this StringBuilder builder,
        string immutableDictionaryName,
        string keyType,
        string valueType,
        IDictionary entries
    );

    // A {% call %} helper writes into the builder. A bare null is fine here: the
    // compiler converts it to the declared element type.
    private static void RenderCollectionItems(StringBuilder builder, IEnumerable items)
    {
        var first = true;
        foreach (var item in items)
        {
            if (!first)
            {
                builder.Append(", ");
            }

            first = false;
            RenderValue(builder, item, FrozenSurface.Runtime);
        }
    }

    // A bare null is ambiguous between Create<T>(T) and Create<T>(params T[]),
    // so cast it to the element type to bind the single-item overload.
    private static void RenderCreateItems(
        StringBuilder builder,
        IEnumerable items,
        string elementType
    )
    {
        var first = true;
        foreach (var item in items)
        {
            if (!first)
            {
                builder.Append(", ");
            }

            first = false;
            if (item is null)
            {
                builder.Append("(" + elementType + ")null");
            }
            else
            {
                RenderValue(builder, item, FrozenSurface.Runtime);
            }
        }
    }

    private static void RenderDictionaryEntries(StringBuilder builder, IDictionary entries)
    {
        var first = true;
        foreach (DictionaryEntry entry in entries)
        {
            if (!first)
            {
                builder.Append(", ");
            }

            first = false;
            builder.Append("{ ");
            RenderValue(builder, entry.Key, FrozenSurface.Runtime);
            builder.Append(", ");
            RenderValue(builder, entry.Value, FrozenSurface.Runtime);
            builder.Append(" }");
        }
    }

    // ImmutableDictionary has no public constructor, so entries are Add links
    // over the shared empty instance.
    private static void RenderImmutableEntries(StringBuilder builder, IDictionary entries)
    {
        foreach (DictionaryEntry entry in entries)
        {
            builder.Append(".Add(");
            RenderValue(builder, entry.Key, FrozenSurface.Runtime);
            builder.Append(", ");
            RenderValue(builder, entry.Value, FrozenSurface.Runtime);
            builder.Append(')');
        }
    }

    private static void RenderImmutableDictionaryValue(StringBuilder builder, object value)
    {
        if (value is not IDictionary dictionary)
        {
            throw new NotSupportedException(
                "a collection result of type '"
                    + TypeName(value.GetType())
                    + "' is not a dictionary"
            );
        }

        var type = value.GetType();
        var arguments = type.GetGenericArguments();

        // A non-generic IDictionary implementer carries its key and value types
        // on the interface, not on itself.
        if (arguments.Length != 2)
        {
            arguments = DictionaryInterfaceArguments(type) ?? Array.Empty<Type>();
        }

        if (arguments.Length != 2)
        {
            throw new NotSupportedException(
                "a dictionary result of type '" + TypeName(type) + "' has no key and value types"
            );
        }

        builder.RenderImmutableDictionaryLiteral(
            ImmutableDictionaryName,
            TypeName(arguments[0]),
            TypeName(arguments[1]),
            dictionary
        );
    }

    // The key and value types of the generic IDictionary a type implements, or
    // null when it implements none.
    private static Type[]? DictionaryInterfaceArguments(Type type)
    {
        foreach (var iface in type.GetInterfaces())
        {
            if (iface.IsGenericType && iface.GetGenericTypeDefinition() == typeof(IDictionary<,>))
            {
                return iface.GetGenericArguments();
            }
        }

        return null;
    }

    // A weak declaration (an IEnumerable-returning method, say) renders the
    // frozen value as its own type's literal.
    private static void RenderFrozenCollection(
        StringBuilder builder,
        object value,
        Type type,
        Type definition,
        string path
    )
    {
        var name = FrozenCollectionName(definition);
        if (name is null)
        {
            // A generic struct or class is a plain object, not a collection:
            // its state is the literal's state.
            RenderStructOrClass(builder, value, type, path);
            return;
        }

        if (definition.FullName is "System.Collections.Immutable.ImmutableDictionary`2")
        {
            RenderImmutableDictionaryValue(builder, value);
            return;
        }

        if (value is IDictionary)
        {
            throw new NotSupportedException(
                "a frozen collection result of type '" + TypeName(type) + "' is a dictionary"
            );
        }

        if (value is not IEnumerable enumerable)
        {
            throw new NotSupportedException(
                "a frozen collection result of type '" + TypeName(type) + "' does not enumerate"
            );
        }

        RequireNotDefaultImmutableArray(value);

        builder.RenderCreateLiteral(name, TypeName(type.GetGenericArguments()[0]), enumerable);
    }

    // A default ImmutableArray has no backing array; refusing keeps IsDefault
    // true, which an empty literal would quietly flip.
    private static void RequireNotDefaultImmutableArray(object value)
    {
        // Only ImmutableArray has IsDefault; the others are classes whose default is null.
        var isDefault = value.GetType().GetProperty("IsDefault");
        if (isDefault is not null && (bool)isDefault.GetValue(value)!)
        {
            throw new NotSupportedException("a default ImmutableArray has no elements to write");
        }
    }

    private static void RenderPrimitive(StringBuilder builder, object value, Type type)
    {
        if (type == typeof(bool))
        {
            builder.Append((bool)value ? "true" : "false");
            return;
        }

        if (type == typeof(byte))
        {
            builder.Append("(byte)" + ((byte)value).ToString(CultureInfo.InvariantCulture));
            return;
        }

        if (type == typeof(sbyte))
        {
            builder.Append("(sbyte)" + ((sbyte)value).ToString(CultureInfo.InvariantCulture));
            return;
        }

        if (type == typeof(short))
        {
            builder.Append("(short)" + ((short)value).ToString(CultureInfo.InvariantCulture));
            return;
        }

        if (type == typeof(ushort))
        {
            builder.Append("(ushort)" + ((ushort)value).ToString(CultureInfo.InvariantCulture));
            return;
        }

        if (type == typeof(int))
        {
            builder.Append(((int)value).ToString(CultureInfo.InvariantCulture));
            return;
        }

        if (type == typeof(uint))
        {
            builder.Append(((uint)value).ToString(CultureInfo.InvariantCulture) + "u");
            return;
        }

        if (type == typeof(long))
        {
            builder.Append(((long)value).ToString(CultureInfo.InvariantCulture) + "L");
            return;
        }

        if (type == typeof(ulong))
        {
            builder.Append(((ulong)value).ToString(CultureInfo.InvariantCulture) + "UL");
            return;
        }

        if (type == typeof(float))
        {
            var number = (float)value;
            if (float.IsNaN(number))
            {
                builder.Append("float.NaN");
                return;
            }

            if (float.IsPositiveInfinity(number))
            {
                builder.Append("float.PositiveInfinity");
                return;
            }

            if (float.IsNegativeInfinity(number))
            {
                builder.Append("float.NegativeInfinity");
                return;
            }

            // G9 round-trips every single exactly.
            builder.Append(number.ToString("G9", CultureInfo.InvariantCulture) + "f");
            return;
        }

        if (type == typeof(double))
        {
            var number = (double)value;
            if (double.IsNaN(number))
            {
                builder.Append("double.NaN");
                return;
            }

            if (double.IsPositiveInfinity(number))
            {
                builder.Append("double.PositiveInfinity");
                return;
            }

            if (double.IsNegativeInfinity(number))
            {
                builder.Append("double.NegativeInfinity");
                return;
            }

            // R is the shortest round-trippable representation.
            builder.Append(number.ToString("R", CultureInfo.InvariantCulture) + "d");
            return;
        }

        if (type == typeof(decimal))
        {
            builder.Append(((decimal)value).ToString(CultureInfo.InvariantCulture) + "m");
            return;
        }

        if (type == typeof(char))
        {
            builder.Append(SyntaxFactory.Literal((char)value).ToString());
            return;
        }

        builder.Append(SyntaxFactory.Literal((string)value).ToString());
    }

    private static void RenderEnum(StringBuilder builder, object value, Type type)
    {
        var name = Enum.GetName(type, value);
        if (name is not null)
        {
            builder.Append(TypeName(type) + "." + EscapeIdentifier(name));
            return;
        }

        // A value that names no member - a cast, or a combination of flags -
        // is written as a cast of its underlying value instead of being refused.
        var underlying = Convert.ChangeType(
            value,
            Enum.GetUnderlyingType(type),
            CultureInfo.InvariantCulture
        );
        builder.Append("(" + TypeName(type) + ")");
        RenderPrimitive(builder, underlying, underlying.GetType());
    }

    // Enum.GetName drops the @ escape; re-add it for reserved keywords - a
    // contextual keyword (value, record) parses as an identifier and needs none.
    private static string EscapeIdentifier(string name)
    {
        var token = SyntaxFactory.ParseToken(name);
        return SyntaxFacts.IsReservedKeyword(token.Kind()) ? "@" + name : name;
    }

    private static bool IsPrimitive(Type type)
    {
        return type == typeof(bool)
            || type == typeof(byte)
            || type == typeof(sbyte)
            || type == typeof(short)
            || type == typeof(ushort)
            || type == typeof(int)
            || type == typeof(uint)
            || type == typeof(long)
            || type == typeof(ulong)
            || type == typeof(float)
            || type == typeof(double)
            || type == typeof(decimal)
            || type == typeof(char)
            || type == typeof(string);
    }

    // Dispatch date and time types by name - netstandard2.0 lacks DateOnly and
    // TimeOnly - and match the assembly, since a custom type can share a name.
    private static bool IsDateAndTime(Type type)
    {
        return (
            type.FullName
                is "System.DateTime"
                    or "System.TimeSpan"
                    or "System.DateTimeOffset"
                    or "System.DateOnly"
                    or "System.TimeOnly"
            && type.Assembly == typeof(DateTime).Assembly
        );
    }

    private static void RenderDateAndTime(StringBuilder builder, object value, Type type)
    {
        switch (type.FullName)
        {
            case "System.DateTime":
                var moment = (DateTime)value;
                builder.Append(
                    "new global::System.DateTime("
                        + moment.Ticks.ToString(CultureInfo.InvariantCulture)
                        + "L, global::System.DateTimeKind."
                        + moment.Kind.ToString()
                        + ")"
                );
                break;

            case "System.TimeSpan":
                builder.Append(
                    "new global::System.TimeSpan("
                        + ((TimeSpan)value).Ticks.ToString(CultureInfo.InvariantCulture)
                        + "L)"
                );
                break;

            case "System.DateTimeOffset":
                var offsetMoment = (DateTimeOffset)value;
                builder.Append(
                    "new global::System.DateTimeOffset("
                        + offsetMoment.Ticks.ToString(CultureInfo.InvariantCulture)
                        + "L, new global::System.TimeSpan("
                        + offsetMoment.Offset.Ticks.ToString(CultureInfo.InvariantCulture)
                        + "L))"
                );
                break;

            case "System.DateOnly":
                builder.Append(
                    "new global::System.DateOnly("
                        + ReadLong(value, "Year").ToString(CultureInfo.InvariantCulture)
                        + ", "
                        + ReadLong(value, "Month").ToString(CultureInfo.InvariantCulture)
                        + ", "
                        + ReadLong(value, "Day").ToString(CultureInfo.InvariantCulture)
                        + ")"
                );
                break;

            case "System.TimeOnly":
                builder.Append(
                    "new global::System.TimeOnly("
                        + ReadLong(value, "Ticks").ToString(CultureInfo.InvariantCulture)
                        + "L)"
                );
                break;
        }
    }

    private static long ReadLong(object value, string propertyName)
    {
        // The properties differ by type (DateOnly parts are int, TimeOnly ticks
        // are long), so convert rather than unbox.
        return Convert.ToInt64(
            value.GetType().GetProperty(propertyName)!.GetValue(value),
            CultureInfo.InvariantCulture
        );
    }

    private static string TypeName(Type type)
    {
        if (type == typeof(bool))
            return "bool";
        if (type == typeof(byte))
            return "byte";
        if (type == typeof(sbyte))
            return "sbyte";
        if (type == typeof(short))
            return "short";
        if (type == typeof(ushort))
            return "ushort";
        if (type == typeof(int))
            return "int";
        if (type == typeof(uint))
            return "uint";
        if (type == typeof(long))
            return "long";
        if (type == typeof(ulong))
            return "ulong";
        if (type == typeof(float))
            return "float";
        if (type == typeof(double))
            return "double";
        if (type == typeof(decimal))
            return "decimal";
        if (type == typeof(char))
            return "char";
        if (type == typeof(string))
            return "string";
        if (type == typeof(object))
            return "object";

        if (type.IsArray)
        {
            return TypeName(type.GetElementType()!) + "[]";
        }

        if (type.IsGenericType)
        {
            var definition = type.GetGenericTypeDefinition();
            var arguments = type.GetGenericArguments();
            var names = new string[arguments.Length];
            for (var i = 0; i < arguments.Length; i++)
            {
                names[i] = TypeName(arguments[i]);
            }

            return "global::" + FlattenFullName(definition) + "<" + string.Join(", ", names) + ">";
        }

        return "global::" + FlattenFullName(type);
    }

    private static string FlattenFullName(Type type)
    {
        // FullName uses '+' for nested types and a `arity marker; C# source uses '.' and none.
        var fullName = (type.FullName ?? type.Name).Replace('+', '.');
        var tick = fullName.IndexOf('`');
        return tick > 0 ? fullName.Substring(0, tick) : fullName;
    }
}
