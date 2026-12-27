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
}
