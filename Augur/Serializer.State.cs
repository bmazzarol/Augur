using System;
using System.Collections.Generic;
using System.Reflection;

namespace Augur;

/// <summary>
/// The state surface of a struct, record or class: the members a literal has
/// to reproduce, and the declared state it cannot.
/// </summary>
internal static partial class Serializer
{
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

    // The declared instance state of a type, whatever its visibility.
    private static readonly BindingFlags DeclaredStateBindingFlags =
        BindingFlags.Instance
        | BindingFlags.Public
        | BindingFlags.NonPublic
        | BindingFlags.DeclaredOnly;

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
    // privately-set properties. A readonly field - of a struct or a class - is
    // not hidden: a constructor reproduces it.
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

            if (!field.IsPublic)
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

    // Where a class's state members land in the literal: the constructor call
    // covering the prefix of the members, and the object initializer writing
    // the rest. Unplaced is the first member no constructor covers and no
    // initializer can set, or null when every member is placed.
    private readonly record struct Placement(
        ConstructorInfo? Constructor,
        int Covered,
        StateMember? Unplaced
    );

    // The longest prefix of the members a public constructor takes, matched by
    // name and by type. The parameterless constructor is the empty prefix, so
    // a class whose state is all settable keeps the initializer form.
    private static Placement Place(Type type, StateMember[] members)
    {
        ConstructorInfo? best = null;
        var covered = 0;

        foreach (var ctor in type.GetConstructors())
        {
            var parameters = ctor.GetParameters();
            if (parameters.Length > members.Length || !MatchesPrefix(parameters, members))
            {
                continue;
            }

            if (best is null || parameters.Length > covered)
            {
                best = ctor;
                covered = parameters.Length;
            }
        }

        // With no constructor to call, the initializer has nothing to start
        // from, so the first member is the one a literal could not place.
        if (best is null)
        {
            return new Placement(null, 0, members.Length > 0 ? members[0] : null);
        }

        // Past the constructor's parameters only settable members can go, and
        // a readonly one there is a member no literal can place.
        for (var i = covered; i < members.Length; i++)
        {
            if (!members[i].Settable)
            {
                return new Placement(best, covered, members[i]);
            }
        }

        return new Placement(best, covered, null);
    }

    // A parameter maps to the member at the same position by name,
    // case-insensitively, and the member's type must convert to the parameter's.
    private static bool MatchesPrefix(
        System.Reflection.ParameterInfo[] parameters,
        StateMember[] members
    )
    {
        for (var i = 0; i < parameters.Length; i++)
        {
            if (
                !string.Equals(
                    parameters[i].Name,
                    members[i].Name,
                    StringComparison.OrdinalIgnoreCase
                ) || !parameters[i].ParameterType.IsAssignableFrom(members[i].Type)
            )
            {
                return false;
            }
        }

        return true;
    }
}
