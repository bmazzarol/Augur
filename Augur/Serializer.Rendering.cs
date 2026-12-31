using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text;
using Microsoft.CodeAnalysis.CSharp;

namespace Augur;

/// <summary>
/// The literal forms of a frozen value: tuples, structs, classes, collections
/// and the primitives inside them.
/// </summary>
internal static partial class Serializer
{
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

        // A type of the parse contracts freezes through its parse form: the
        // literal is the consumer parsing the value's own text back, which the
        // probe just confirmed round-trips. The date and time types are checked
        // first because their bespoke literals win over the contract form.
        if (RenderParsable(builder, value, type))
        {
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

    // A class freezes as an object initializer over its settable state; with
    // no parameterless constructor, a constructor covering the head of the
    // state reproduces it and the initializer writes any remaining settable
    // members.
    private static void RenderClass(StringBuilder builder, object value, Type type, string path)
    {
        var members = StateMembers(type);
        var placement = Place(type, members);

        if (placement.Unplaced is { } unplaced)
        {
            throw new NotSupportedException(PlacementReason(path, unplaced));
        }

        if (placement.Constructor is not { } ctor)
        {
            throw new NotSupportedException(
                "'"
                    + TypeName(type)
                    + "' has no parameterless constructor, so Augur cannot write it as an object initializer"
            );
        }

        var covered = members.Take(placement.Covered).ToArray();
        var remaining = members.Skip(placement.Covered).ToArray();

        if (covered.Length == 0)
        {
            RenderInitializer(builder, type, remaining, value, path);
            return;
        }

        RenderConstructorCall(builder, ctor, value, type, covered, path);

        if (remaining.Length > 0)
        {
            builder.Append(" { ");
            RenderInitializerMembers(builder, remaining, value, path);
            builder.Append(" }");
        }
    }

    private static void RenderInitializer(
        StringBuilder builder,
        Type type,
        StateMember[] members,
        object value,
        string path
    )
    {
        builder.Append("new ").Append(TypeName(type));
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
            builder.Append(member.Name).Append(" = ");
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

        RenderConstructorCall(builder, ctor, value, type, members, path);
    }

    // A class passes the constructor its placement chose, so the literal
    // writes the overload the gate matched; the struct paths re-derive one by
    // name alone.
    private static void RenderConstructorCall(
        StringBuilder builder,
        ConstructorInfo ctor,
        object value,
        Type type,
        StateMember[] members,
        string path
    )
    {
        builder.Append("new ").Append(TypeName(type)).Append('(');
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

        // A set with a comparer cannot be written as a collection expression -
        // the expression names no type and carries no comparer - so the
        // literal is the named form instead.
        if (SetComparer(value) is { } set)
        {
            builder.RenderSetLiteral(
                ContainerFamilies.ImmutableHashSetName,
                TypeName(set.ElementType),
                set.Expression,
                enumerable
            );
            return;
        }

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

        switch (ContainerFamilies.KindOf(definition))
        {
            case ContainerFamilies.Kind.List:
                builder.RenderEnumerableLiteral(TypeName(arguments[0]), (IEnumerable)value);
                return;

            case ContainerFamilies.Kind.Dictionary:
                builder.RenderDictionaryLiteral(
                    TypeName(arguments[0]),
                    TypeName(arguments[1]),
                    DictionaryComparerArgument(value, arguments[0]),
                    (IDictionary)value
                );
                return;

            case ContainerFamilies.Kind.FrozenList:
            case ContainerFamilies.Kind.FrozenDictionary:
                RenderFrozenCollection(builder, value, type, definition, path);
                return;
        }

        // A generic struct or class is a plain object, not a collection: its
        // state is the literal's state.
        RenderStructOrClass(builder, value, type, path);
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
        "new global::System.Collections.Generic.Dictionary<{{ keyType }}, {{ valueType }}>{{ comparer }} "
        + "{ {% call RenderDictionaryEntries(entries) %} }";

    private const string ImmutableDictionaryLiteralTemplate =
        "{{ immutableDictionaryName }}<{{ keyType }}, {{ valueType }}>.Empty{{ comparers }}"
        + "{% call RenderImmutableEntries(entries) %}";

    // A set with a comparer has no collection-expression form: the named
    // literal is an Empty.WithComparer chain with one Add per element.
    private const string SetLiteralTemplate =
        "{{ immutableHashSetName }}<{{ elementType }}>.Empty"
        + ".WithComparer({{ comparer }})"
        + "{% call RenderSetAdditions(items) %}";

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
        string comparer,
        IDictionary entries
    );

    [Cutout.Template(ImmutableDictionaryLiteralTemplate)]
    private static partial void RenderImmutableDictionaryLiteral(
        this StringBuilder builder,
        string immutableDictionaryName,
        string keyType,
        string valueType,
        string comparers,
        IDictionary entries
    );

    [Cutout.Template(SetLiteralTemplate)]
    private static partial void RenderSetLiteral(
        this StringBuilder builder,
        string immutableHashSetName,
        string elementType,
        string comparer,
        IEnumerable items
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
                builder.Append('(').Append(elementType).Append(")null");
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

    // A set with a comparer is an Empty.WithComparer chain, so its entries
    // are Add links over the compared empty instance.
    private static void RenderSetAdditions(StringBuilder builder, IEnumerable items)
    {
        foreach (var item in items)
        {
            builder.Append(".Add(");
            RenderValue(builder, item, FrozenSurface.Runtime);
            builder.Append(')');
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
            ContainerFamilies.ImmutableDictionaryName,
            TypeName(arguments[0]),
            TypeName(arguments[1]),
            ComparersSegment(arguments[0], arguments[1], value),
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
        var name = ContainerFamilies.LiteralOf(definition);
        if (name is null)
        {
            // A generic struct or class is a plain object, not a collection:
            // its state is the literal's state.
            RenderStructOrClass(builder, value, type, path);
            return;
        }

        if (ContainerFamilies.KindOf(definition) == ContainerFamilies.Kind.FrozenDictionary)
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

        // A set with a comparer has no Create form that takes one, so the
        // literal is the named form instead.
        if (SetComparer(value) is { } set)
        {
            builder.RenderSetLiteral(
                ContainerFamilies.ImmutableHashSetName,
                TypeName(set.ElementType),
                set.Expression,
                enumerable
            );
            return;
        }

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

    // One renderer per primitive type: a lookup, not a chain, so adding a
    // primitive is an entry here. The string literal form is the fallback the
    // chain this replaced ended with.
    private static readonly Dictionary<Type, Action<StringBuilder, object>> PrimitiveRenderers =
        new()
        {
            [typeof(bool)] = (builder, value) => builder.Append((bool)value ? "true" : "false"),
            [typeof(byte)] = (builder, value) =>
                builder
                    .Append("(byte)")
                    .Append(((byte)value).ToString(CultureInfo.InvariantCulture)),
            [typeof(sbyte)] = (builder, value) =>
                builder
                    .Append("(sbyte)")
                    .Append(((sbyte)value).ToString(CultureInfo.InvariantCulture)),
            [typeof(short)] = (builder, value) =>
                builder
                    .Append("(short)")
                    .Append(((short)value).ToString(CultureInfo.InvariantCulture)),
            [typeof(ushort)] = (builder, value) =>
                builder
                    .Append("(ushort)")
                    .Append(((ushort)value).ToString(CultureInfo.InvariantCulture)),
            [typeof(int)] = (builder, value) =>
                builder.Append(((int)value).ToString(CultureInfo.InvariantCulture)),
            [typeof(uint)] = (builder, value) =>
                builder.Append(((uint)value).ToString(CultureInfo.InvariantCulture)).Append('u'),
            [typeof(long)] = (builder, value) =>
                builder.Append(((long)value).ToString(CultureInfo.InvariantCulture)).Append('L'),
            [typeof(ulong)] = (builder, value) =>
                builder.Append(((ulong)value).ToString(CultureInfo.InvariantCulture)).Append("UL"),
            [typeof(float)] = RenderFloat,
            [typeof(double)] = RenderDouble,
            [typeof(decimal)] = (builder, value) =>
                builder.Append(((decimal)value).ToString(CultureInfo.InvariantCulture)).Append('m'),
            [typeof(char)] = (builder, value) =>
                builder.Append(SyntaxFactory.Literal((char)value).ToString()),
        };

    private static void RenderPrimitive(StringBuilder builder, object value, Type type)
    {
        if (PrimitiveRenderers.TryGetValue(type, out var render))
        {
            render(builder, value);
            return;
        }

        builder.Append(SyntaxFactory.Literal((string)value).ToString());
    }

    private static void RenderFloat(StringBuilder builder, object value)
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
        builder.Append(number.ToString("G9", CultureInfo.InvariantCulture)).Append('f');
    }

    private static void RenderDouble(StringBuilder builder, object value)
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
        builder.Append(number.ToString("R", CultureInfo.InvariantCulture)).Append('d');
    }

    private static void RenderEnum(StringBuilder builder, object value, Type type)
    {
        var name = Enum.GetName(type, value);
        if (name is not null)
        {
            builder.Append(TypeName(type)).Append('.').Append(EscapeIdentifier(name));
            return;
        }

        // A value that names no member - a cast, or a combination of flags -
        // is written as a cast of its underlying value instead of being refused.
        var underlying = Convert.ChangeType(
            value,
            Enum.GetUnderlyingType(type),
            CultureInfo.InvariantCulture
        );
        builder.Append('(').Append(TypeName(type)).Append(')');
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
                builder
                    .Append("new global::System.DateTime(")
                    .Append(moment.Ticks.ToString(CultureInfo.InvariantCulture))
                    .Append("L, global::System.DateTimeKind.")
                    .Append(moment.Kind.ToString())
                    .Append(')');
                break;

            case "System.TimeSpan":
                builder
                    .Append("new global::System.TimeSpan(")
                    .Append(((TimeSpan)value).Ticks.ToString(CultureInfo.InvariantCulture))
                    .Append("L)");
                break;

            case "System.DateTimeOffset":
                var offsetMoment = (DateTimeOffset)value;
                builder
                    .Append("new global::System.DateTimeOffset(")
                    .Append(offsetMoment.Ticks.ToString(CultureInfo.InvariantCulture))
                    .Append("L, new global::System.TimeSpan(")
                    .Append(offsetMoment.Offset.Ticks.ToString(CultureInfo.InvariantCulture))
                    .Append("L))");
                break;

            case "System.DateOnly":
                builder
                    .Append("new global::System.DateOnly(")
                    .Append(ReadLong(value, "Year").ToString(CultureInfo.InvariantCulture))
                    .Append(", ")
                    .Append(ReadLong(value, "Month").ToString(CultureInfo.InvariantCulture))
                    .Append(", ")
                    .Append(ReadLong(value, "Day").ToString(CultureInfo.InvariantCulture))
                    .Append(')');
                break;

            case "System.TimeOnly":
                builder
                    .Append("new global::System.TimeOnly(")
                    .Append(ReadLong(value, "Ticks").ToString(CultureInfo.InvariantCulture))
                    .Append("L)");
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

    // One C# keyword name per primitive type: a lookup, not a chain, so the
    // name table and the renderer table above sit beside each other.
    private static readonly Dictionary<Type, string> PrimitiveNames = new()
    {
        [typeof(bool)] = "bool",
        [typeof(byte)] = "byte",
        [typeof(sbyte)] = "sbyte",
        [typeof(short)] = "short",
        [typeof(ushort)] = "ushort",
        [typeof(int)] = "int",
        [typeof(uint)] = "uint",
        [typeof(long)] = "long",
        [typeof(ulong)] = "ulong",
        [typeof(float)] = "float",
        [typeof(double)] = "double",
        [typeof(decimal)] = "decimal",
        [typeof(char)] = "char",
        [typeof(string)] = "string",
        [typeof(object)] = "object",
    };

    private static string TypeName(Type type)
    {
        if (PrimitiveNames.TryGetValue(type, out var name))
        {
            return name;
        }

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
