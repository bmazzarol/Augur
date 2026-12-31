using System.Text;
using Firebreak;
using Microsoft.CodeAnalysis;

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

            switch (ContainerFamilies.KindOf(definition))
            {
                case ContainerFamilies.Kind.List:
                case ContainerFamilies.Kind.Dictionary:
                    return true;

                case ContainerFamilies.Kind.FrozenList:
                case ContainerFamilies.Kind.FrozenDictionary:
                    // A frozen container is shared only when everything inside it
                    // is immutable; a dictionary's key can be immutable while its
                    // value is mutable, so any mutable argument makes it mutable.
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

    /// <summary>
    /// Whether a value of <paramref name="type" /> can be written as a C#
    /// literal. Primitives, strings, chars, enums, the date and time types,
    /// types that round-trip through a parse contract, tuples, structs and
    /// classes whose state is all serializable, and lists, dictionaries and
    /// arrays of those types are supported; anything else is not.
    /// </summary>
    /// <param name="type">The type to check.</param>
    /// <returns>True when <see cref="Serialize" /> can handle the type.</returns>
    public static bool CanSerialize(Type type)
    {
        // The parse contracts are a value surface of their own: a type that
        // round-trips through its string or UTF-8 form has a literal form
        // without any state a literal could reproduce.
        if (IsPrimitive(type) || IsDateAndTime(type) || HasParseLiteralForm(type))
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

        switch (ContainerFamilies.KindOf(definition))
        {
            case ContainerFamilies.Kind.List:
            case ContainerFamilies.Kind.FrozenList:
                return CanSerialize(arguments[0]);

            case ContainerFamilies.Kind.Dictionary:
            case ContainerFamilies.Kind.FrozenDictionary:
                return CanSerialize(arguments[0]) && CanSerialize(arguments[1]);
        }

        // A generic struct or class is a plain object: its members are its state.
        return CanSerializeObject(type);
    }

    // A struct or a class freezes when its state members are all serializable
    // and no declared state a literal cannot reproduce exists. A class must
    // also be placeable: a constructor has to cover its readonly members.
    private static bool CanSerializeObject(Type type)
    {
        if (HiddenMembers(type).Length > 0)
        {
            return false;
        }

        var members = StateMembers(type);
        if (!members.All(member => CanSerialize(member.Type)))
        {
            return false;
        }

        // A struct's literal form is decided by its own renderer, so only a
        // class consults placement here.
        return type.IsValueType || Place(type, members).Unplaced is null;
    }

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

        // Every member has a literal form, but a class can still fail
        // placement when no constructor covers its readonly members.
        if (!type.IsValueType)
        {
            var placement = Place(type, members);
            if (placement.Unplaced is { } unplaced)
            {
                return PlacementReason(path, unplaced);
            }
        }

        return null;
    }

    private static string MemberReason(string path, StateMember member) =>
        $"Member '{JoinPath(path, member.Name)}' of type '{TypeName(member.Type)}' has no literal form";

    private static string PlacementReason(string path, StateMember member) =>
        $"Member '{JoinPath(path, member.Name)}' of type '{TypeName(member.Type)}' is not covered by any constructor";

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
    /// <param name="origin">
    /// The call site the failure should blame. Without one the failure carries
    /// the reason only, unlocated, for callers that re-locate it themselves.
    /// </param>
    /// <param name="methodName">
    /// The method the located failure names; used together with
    /// <paramref name="origin" />.
    /// </param>
    /// <returns>The C# expression, or a failure located at the call site.</returns>
    public static Result<string> Serialize(
        object? value,
        FrozenSurface surface = FrozenSurface.Runtime,
        SyntaxNode? origin = null,
        string? methodName = null
    )
    {
        try
        {
            // One builder for the whole literal: RenderValue and the {% call %}
            // helpers thread it through nested items.
            var builder = new StringBuilder();
            RenderValue(builder, value, surface);
            return builder.ToString();
        }
        catch (NotSupportedException ex)
        {
            // With a call site the failure names the method and the reason
            // there instead of printing the descriptor's raw format; without
            // one the reason stands alone, unlocated.
            return origin is null
                ? GenerationError.Unlocated(Descriptors.SerializationFailed, ex.Message)
                : GenerationError.AtFormat(
                    Descriptors.SerializationFailed,
                    origin,
                    methodName ?? string.Empty,
                    ex.Message
                );
        }
    }
}
