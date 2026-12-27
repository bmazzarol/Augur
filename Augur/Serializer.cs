using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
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
    /// code that receives it. Arrays, lists and dictionaries can; primitives,
    /// strings and chars cannot. Mutable values are written into the interceptor
    /// body so that every call gets its own instance instead of one static shared
    /// by every call site.
    /// </summary>
    /// <param name="type">The type of the frozen value.</param>
    /// <returns>True when the value must not be shared between call sites.</returns>
    public static bool IsMutable(Type type)
    {
        if (type.IsArray)
        {
            return true;
        }

        if (!type.IsGenericType)
        {
            return false;
        }

        var definition = type.GetGenericTypeDefinition();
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

        if (FrozenCollectionName(definition) is null)
        {
            return false;
        }

        // A frozen container is shared only when everything inside it is
        // immutable: one mutable element or value makes the whole container
        // mutable, or a caller mutating an inner value would reach the next
        // caller's view. A dictionary's key is often immutable while its value
        // is not, so any mutable argument makes it mutable.
        return type.GetGenericArguments().Any(IsMutable);
    }

    /// <summary>
    /// Whether a value of <paramref name="type" /> can be written as a C#
    /// literal. Primitives, strings, chars, enums, the date and time types, and
    /// lists, dictionaries and arrays of those types are supported; anything
    /// else is not.
    /// </summary>
    /// <param name="type">The type to check.</param>
    /// <returns>True when <see cref="Serialize" /> can handle the type.</returns>
    public static bool CanSerialize(Type type)
    {
        if (IsPrimitive(type) || IsDateAndTime(type))
        {
            return true;
        }

        // An enum is written back as its member name, or as a cast of its
        // underlying value when the value names no member.
        if (type.IsEnum)
        {
            return true;
        }

        // Arrays are mutable, so a frozen one is emitted as a literal at each
        // call site rather than as a shared static. See Renderer.
        if (type.IsArray)
        {
            // A rank 2 or higher array has no literal form: there is nothing to
            // write back that recreates the same shape, so the generator refuses
            // it here instead of throwing while serializing.
            if (type.GetArrayRank() > 1)
            {
                return false;
            }

            return CanSerialize(type.GetElementType()!);
        }

        if (!type.IsGenericType)
        {
            return false;
        }

        var definition = type.GetGenericTypeDefinition();
        var arguments = type.GetGenericArguments();

        // A boxed nullable holds its underlying value, so the serialization
        // path is the same; only the declared return type differs.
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

        // A frozen collection type is frozen by the declaration it reaches the
        // caller through, so its element and value types have to be
        // serializable too.
        return CanSerializeFrozenCollection(definition, arguments);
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

    /// <summary>
    /// Serializes <paramref name="value" /> into a C# expression. A failure is
    /// a Firebreak error so the generator can report it against the method
    /// instead of throwing.
    /// </summary>
    /// <param name="value">The value produced at compile time.</param>
    /// <param name="surface">
    /// The literal form the declared return type asks for. A read-only surface
    /// freezes the value as an immutable literal even when the value itself is
    /// a mutable collection; <see cref="FrozenSurface.Runtime" /> serializes by
    /// the value's own type.
    /// </param>
    /// <returns>The C# expression, or a located failure.</returns>
    public static Result<string> Serialize(
        object? value,
        FrozenSurface surface = FrozenSurface.Runtime
    )
    {
        try
        {
            return FirebreakPipeline.Ok(SerializeValue(value, surface));
        }
        catch (NotSupportedException ex)
        {
            return FirebreakPipeline.Err<string>(
                GenerationError.Unlocated(Descriptors.SerializationFailed, ex.Message)
            );
        }
    }

    private static string SerializeValue(
        object? value,
        FrozenSurface surface = FrozenSurface.Runtime
    )
    {
        if (value is null)
        {
            return "null";
        }

        // The declared surface wins over the value's own type: a method that
        // returns a read-only collection or a frozen collection type freezes a
        // literal the compiler types by the declaration, even when the body
        // built a List<T> or an array, so a caller gets what the declaration
        // promises. A runtime surface returns null, and the value is serialized
        // by its own type.
        var surfaced = SerializeSurface(value, surface);
        if (surfaced is not null)
        {
            return surfaced;
        }

        var type = value.GetType();

        if (IsPrimitive(type))
        {
            return SerializePrimitive(value, type);
        }

        if (type.IsEnum)
        {
            return SerializeEnum(value, type);
        }

        if (type.IsArray)
        {
            return SerializeArrayValue(value, type);
        }

        // The date and time types have no literal form, but DateTime, TimeSpan
        // and TimeOnly recreate exactly from their tick count, and DateOnly and
        // DateTimeOffset from their parts, so the constructor forms keep every
        // digit and DateTimeKind and the offset survive a round trip. The
        // calendar constructors would silently drop sub-millisecond ticks.
        var serializedDateAndTime = SerializeDateAndTime(value, type);
        if (serializedDateAndTime is not null)
        {
            return serializedDateAndTime;
        }

        if (type.IsGenericType)
        {
            return SerializeGenericCollection(value, type);
        }

        throw new NotSupportedException(
            $"Cannot serialize a value of type '{TypeName(type)}' into C# source"
        );
    }

    // A rank 2 or higher array has no literal form: there is nothing to write
    // back that recreates the same shape, so the generator refuses it here
    // instead of throwing while serializing.
    private static string SerializeArrayValue(object value, Type type)
    {
        if (type.GetArrayRank() > 1)
        {
            throw new NotSupportedException(
                "a rank "
                    + type.GetArrayRank().ToString(CultureInfo.InvariantCulture)
                    + " array has no literal form"
            );
        }

        return SerializeArray((Array)value, type.GetElementType()!);
    }

    private static string? SerializeSurface(object value, FrozenSurface surface)
    {
        return surface switch
        {
            FrozenSurface.FrozenList => SerializeCollectionLiteral(value),
            FrozenSurface.FrozenDictionary => SerializeImmutableDictionary(value),
            _ => null,
        };
    }

    // A frozen list is a collection expression: the compiler selects the type
    // from the declared return type, so the literal names no type of its own.
    // A dictionary does not enumerate as a list, and the value has to enumerate
    // for the expression to have elements, so both are refused here.
    private static string SerializeCollectionLiteral(object value)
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

        // A default ImmutableArray has no backing array to enumerate, so it is
        // refused here and reported as a located AUGUR008 rather than thrown
        // from inside the render.
        RequireNotDefaultImmutableArray(value);

        return Render(builder => builder.RenderCollectionLiteral(enumerable));
    }

    // A generic collection is written as the literal of the value's own type,
    // so the runtime surface hands the caller back what the body built: a
    // List reaches a caller declared as IEnumerable as a List, and a frozen
    // collection as its own Create or Empty form. A frozen declaration has its
    // surface decided before the runtime type is consulted, so it never
    // reaches here.
    private static string SerializeGenericCollection(object value, Type type)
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
            return SerializeEnumerable((IEnumerable)value, arguments[0]);
        }

        if (
            definition == typeof(Dictionary<,>)
            || definition == typeof(IDictionary<,>)
            || definition == typeof(IReadOnlyDictionary<,>)
        )
        {
            return SerializeDictionary((IDictionary)value, arguments[0], arguments[1]);
        }

        return SerializeFrozenCollection(value, type, definition);
    }

    // The generator compiles against netstandard2.0, where the immutable
    // collection types are not part of the surface either, so the names are
    // written as strings and the families are dispatched by full name. The
    // consumer that compiles the generated file has them: the generator
    // reports AUGUR023 before freezing when it does not.
    private const string ImmutableArrayName = "global::System.Collections.Immutable.ImmutableArray";

    private const string ImmutableListName = "global::System.Collections.Immutable.ImmutableList";

    private const string ImmutableHashSetName =
        "global::System.Collections.Immutable.ImmutableHashSet";

    private const string ImmutableDictionaryName =
        "global::System.Collections.Immutable.ImmutableDictionary";

    // The literal name of a frozen collection family, or null when the
    // definition is not one. The full name carries the arity marker, so the
    // element and value counts follow from the family. CanSerializeFrozenCollection
    // and the generator's SurfaceFor map the same four families; keep them in step.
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

    // The literal shapes are Cutout templates: the template holds the wrapping,
    // the separators and the entries, and the items and entries are appended by
    // plain C# helpers that {% call %} invokes, each writing straight into the
    // builder the template renders into, so no intermediate string is allocated
    // per render.

    // A frozen list is a collection expression: the compiler selects the type
    // from the declared return type, so the literal names no type of its own.
    private const string CollectionLiteralTemplate = "[{% call RenderCollectionItems(items) %}]";

    // A runtime-surface value keeps the literal of its own type, so the type
    // names the template: an array literal converts to every declaration the
    // element type converts to, and a frozen collection keeps its own Create
    // form.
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

    // A plain C# helper, not a template: {% call %} invokes it with the builder
    // the template writes into. A null element is written as null: the compiler
    // converts the element to the declared element type, and a collection
    // expression does so without the overload ambiguity Create has.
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
            builder.Append(SerializeValue(item));
        }
    }

    // The items of a Create literal: a bare null is ambiguous between
    // Create<T>(T) and Create<T>(params T[]), and the array overload would
    // drop the element, so a null element is cast to the emitted element
    // type, which binds the single-item overload and keeps the null.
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
            builder.Append(item is null ? "(" + elementType + ")null" : SerializeValue(item));
        }
    }

    // The entries of a runtime dictionary, each written as a { key, value }
    // literal.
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
            builder.Append(SerializeValue(entry.Key));
            builder.Append(", ");
            builder.Append(SerializeValue(entry.Value));
            builder.Append(" }");
        }
    }

    // The entries of an immutable dictionary: ImmutableDictionary has no public
    // constructor, so each entry is a link of Add calls over the shared empty
    // instance, and the empty dictionary is the chain with no links.
    private static void RenderImmutableEntries(StringBuilder builder, IDictionary entries)
    {
        foreach (DictionaryEntry entry in entries)
        {
            builder.Append(".Add(");
            builder.Append(SerializeValue(entry.Key));
            builder.Append(", ");
            builder.Append(SerializeValue(entry.Value));
            builder.Append(')');
        }
    }

    private static string SerializeImmutableDictionary(object value)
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

        // A non-generic type implementing IDictionary - a subclass of
        // Dictionary<K,V>, or a custom table - carries its key and value types
        // on the interface rather than on itself, so read them off the generic
        // IDictionary it implements instead of empty generic arguments.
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

        return Render(builder =>
            builder.RenderImmutableDictionaryLiteral(
                ImmutableDictionaryName,
                TypeName(arguments[0]),
                TypeName(arguments[1]),
                dictionary
            )
        );
    }

    // The key and value types of the generic IDictionary a type implements, or
    // null when it implements none. A frozen dictionary literal names its key
    // and value types, so a value whose runtime type is non-generic still has
    // to yield them - through the interface - rather than crashing on empty
    // generic arguments.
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

    private static string SerializeArray(Array array, Type elementType)
    {
        return Render(builder => builder.RenderArrayLiteral(TypeName(elementType), array));
    }

    private static string SerializeEnumerable(IEnumerable enumerable, Type elementType)
    {
        return Render(builder =>
            builder.RenderEnumerableLiteral(TypeName(elementType), enumerable)
        );
    }

    // A frozen collection value reaches the runtime surface when its
    // declaration is weak - a method declared as IEnumerable returning an
    // ImmutableArray, for example - so the value is written as the literal of
    // its own type: a frozen list as a Create call over its element type, and
    // a frozen dictionary as a chain of Add calls over the shared empty
    // instance. The element type comes from the value's type arguments, which
    // is what the elements serialize as.
    private static string SerializeFrozenCollection(object value, Type type, Type definition)
    {
        var name = FrozenCollectionName(definition);
        if (name is null)
        {
            throw new NotSupportedException(
                $"Cannot serialize a value of type '{TypeName(type)}' into C# source"
            );
        }

        if (definition.FullName is "System.Collections.Immutable.ImmutableDictionary`2")
        {
            return SerializeImmutableDictionary(value);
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

        return Render(builder =>
            builder.RenderCreateLiteral(name, TypeName(type.GetGenericArguments()[0]), enumerable)
        );
    }

    // A default ImmutableArray<T> has no backing array, so enumerating it
    // throws; Serialize reports a located AUGUR008 for NotSupportedException,
    // which an unhandled throw would not. The check happens before rendering:
    // substituting an empty literal would quietly turn IsDefault false.
    private static void RequireNotDefaultImmutableArray(object value)
    {
        // IsDefault belongs to ImmutableArray alone; every other frozen
        // collection is a class whose default form is null, which Serialize
        // handles upstream.
        var isDefault = value.GetType().GetProperty("IsDefault");
        if (isDefault is not null && (bool)isDefault.GetValue(value)!)
        {
            throw new NotSupportedException("a default ImmutableArray has no elements to write");
        }
    }

    private static string SerializePrimitive(object value, Type type)
    {
        if (type == typeof(bool))
        {
            return (bool)value ? "true" : "false";
        }

        if (type == typeof(byte))
        {
            return "(byte)" + ((byte)value).ToString(CultureInfo.InvariantCulture);
        }

        if (type == typeof(sbyte))
        {
            return "(sbyte)" + ((sbyte)value).ToString(CultureInfo.InvariantCulture);
        }

        if (type == typeof(short))
        {
            return "(short)" + ((short)value).ToString(CultureInfo.InvariantCulture);
        }

        if (type == typeof(ushort))
        {
            return "(ushort)" + ((ushort)value).ToString(CultureInfo.InvariantCulture);
        }

        if (type == typeof(int))
        {
            return ((int)value).ToString(CultureInfo.InvariantCulture);
        }

        if (type == typeof(uint))
        {
            return ((uint)value).ToString(CultureInfo.InvariantCulture) + "u";
        }

        if (type == typeof(long))
        {
            return ((long)value).ToString(CultureInfo.InvariantCulture) + "L";
        }

        if (type == typeof(ulong))
        {
            return ((ulong)value).ToString(CultureInfo.InvariantCulture) + "UL";
        }

        if (type == typeof(float))
        {
            var number = (float)value;
            if (float.IsNaN(number))
            {
                return "float.NaN";
            }

            if (float.IsPositiveInfinity(number))
            {
                return "float.PositiveInfinity";
            }

            if (float.IsNegativeInfinity(number))
            {
                return "float.NegativeInfinity";
            }

            // G9 round-trips every single exactly.
            return number.ToString("G9", CultureInfo.InvariantCulture) + "f";
        }

        if (type == typeof(double))
        {
            var number = (double)value;
            if (double.IsNaN(number))
            {
                return "double.NaN";
            }

            if (double.IsPositiveInfinity(number))
            {
                return "double.PositiveInfinity";
            }

            if (double.IsNegativeInfinity(number))
            {
                return "double.NegativeInfinity";
            }

            // R is the shortest round-trippable representation.
            return number.ToString("R", CultureInfo.InvariantCulture) + "d";
        }

        if (type == typeof(decimal))
        {
            return ((decimal)value).ToString(CultureInfo.InvariantCulture) + "m";
        }

        if (type == typeof(char))
        {
            return SyntaxFactory.Literal((char)value).ToString();
        }

        return SyntaxFactory.Literal((string)value).ToString();
    }

    private static string SerializeEnum(object value, Type type)
    {
        var name = Enum.GetName(type, value);
        if (name is not null)
        {
            return TypeName(type) + "." + EscapeIdentifier(name);
        }

        // A value that names no member - a cast, or a combination of flags -
        // is still a value the runtime can reproduce, so it is written as a
        // cast of its underlying value instead of being refused.
        var underlying = Convert.ChangeType(
            value,
            Enum.GetUnderlyingType(type),
            CultureInfo.InvariantCulture
        );
        return "(" + TypeName(type) + ")" + SerializeValue(underlying);
    }

    // A member declared with a keyword name and an @ escape comes back from
    // Enum.GetName without the escape, and the unescaped form is not C# in a
    // member access. A reserved keyword is written back with the escape; a
    // contextual keyword such as value or record parses as an identifier in
    // member position and needs none.
    private static string EscapeIdentifier(string name)
    {
        var token = SyntaxFactory.ParseToken(name);
        return SyntaxFacts.IsReservedKeyword(token.Kind()) ? "@" + name : name;
    }

    private static string SerializeDictionary(IDictionary dictionary, Type keyType, Type valueType)
    {
        return Render(builder =>
            builder.RenderDictionaryLiteral(TypeName(keyType), TypeName(valueType), dictionary)
        );
    }

    // Every Cutout template renders into a StringBuilder - the generator's own
    // InterceptorFile template works the same way - so producing a literal means
    // allocating a builder, rendering into it, and reading it back. This is the
    // one place that allocates a builder, so each render site reads as "render X
    // into a string" instead of repeating the allocate-render-return dance.
    private static string Render(Action<StringBuilder> render)
    {
        var builder = new StringBuilder();
        render(builder);
        return builder.ToString();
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

    // The generator compiles against netstandard2.0, where DateOnly and
    // TimeOnly are not part of the surface, so the date and time types are
    // dispatched by name and the two that cannot be named in source are read
    // through reflection. The runtime that produced the frozen value has them.
    // A name alone is not identity: a custom type can share a framework type's
    // full name, and its parts would not be the ones the literal assumes, so
    // the assembly the nameable members come from has to match too.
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

    private static string? SerializeDateAndTime(object value, Type type)
    {
        switch (type.FullName)
        {
            case "System.DateTime":
                var moment = (DateTime)value;
                return (
                    "new global::System.DateTime("
                    + moment.Ticks.ToString(CultureInfo.InvariantCulture)
                    + "L, global::System.DateTimeKind."
                    + moment.Kind.ToString()
                    + ")"
                );

            case "System.TimeSpan":
                return (
                    "new global::System.TimeSpan("
                    + ((TimeSpan)value).Ticks.ToString(CultureInfo.InvariantCulture)
                    + "L)"
                );

            case "System.DateTimeOffset":
                var offsetMoment = (DateTimeOffset)value;
                return (
                    "new global::System.DateTimeOffset("
                    + offsetMoment.Ticks.ToString(CultureInfo.InvariantCulture)
                    + "L, new global::System.TimeSpan("
                    + offsetMoment.Offset.Ticks.ToString(CultureInfo.InvariantCulture)
                    + "L))"
                );

            case "System.DateOnly":
                return (
                    "new global::System.DateOnly("
                    + ReadLong(value, "Year").ToString(CultureInfo.InvariantCulture)
                    + ", "
                    + ReadLong(value, "Month").ToString(CultureInfo.InvariantCulture)
                    + ", "
                    + ReadLong(value, "Day").ToString(CultureInfo.InvariantCulture)
                    + ")"
                );

            case "System.TimeOnly":
                return (
                    "new global::System.TimeOnly("
                    + ReadLong(value, "Ticks").ToString(CultureInfo.InvariantCulture)
                    + "L)"
                );

            default:
                return null;
        }
    }

    private static long ReadLong(object value, string propertyName)
    {
        // Unboxing casts only to the exact type, and the properties differ
        // (DateOnly parts are int, TimeOnly ticks are long), so convert.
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
        // Nested types use '+' in FullName but '.' in C# source, and generic
        // definitions carry a arity marker like List`1 that C# source does not.
        var fullName = (type.FullName ?? type.Name).Replace('+', '.');
        var tick = fullName.IndexOf('`');
        return tick > 0 ? fullName.Substring(0, tick) : fullName;
    }
}
