using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;

namespace Augur;

/// <summary>
/// The comparer a frozen collection carries into its literal. A probe on a
/// real compiler settled the route per family: a well-known static comparer
/// is named in the literal, a custom comparer is frozen through the value
/// surface like any other state, and one that is neither is refused with a
/// diagnostic naming the type - never silently downgraded to the default.
/// </summary>
internal static partial class Serializer
{
    // The well-known static comparers a literal can name, by instance
    // identity: a probe confirmed each static is a singleton, so reference
    // equality tells the author's comparer from a lookalike.
    private static readonly (object Comparer, string Name)[] NamedComparers =
    {
        (StringComparer.Ordinal, "global::System.StringComparer.Ordinal"),
        (StringComparer.OrdinalIgnoreCase, "global::System.StringComparer.OrdinalIgnoreCase"),
        (StringComparer.InvariantCulture, "global::System.StringComparer.InvariantCulture"),
        (
            StringComparer.InvariantCultureIgnoreCase,
            "global::System.StringComparer.InvariantCultureIgnoreCase"
        ),
        (StringComparer.CurrentCulture, "global::System.StringComparer.CurrentCulture"),
        (
            StringComparer.CurrentCultureIgnoreCase,
            "global::System.StringComparer.CurrentCultureIgnoreCase"
        ),
    };

    // The comparer a collection is rebuilt with when the author named none:
    // EqualityComparer<T>.Default, by identity. A probe confirmed every
    // family Augur freezes - Dictionary, ImmutableHashSet and
    // ImmutableDictionary - reports that instance as its default.
    private static object DefaultComparerOf(Type elementType)
    {
        return typeof(EqualityComparer<>)
            .MakeGenericType(elementType)
            .GetProperty("Default", BindingFlags.Public | BindingFlags.Static)!
            .GetValue(null)!;
    }

    // The name of the default comparer, for the literal form that needs the
    // argument written out even when it is the default - the
    // ImmutableDictionary two-comparer overload, say.
    private static string DefaultComparerName(Type elementType) =>
        "global::System.Collections.Generic.EqualityComparer<"
        + TypeName(elementType)
        + ">.Default";

    // The comparer a value carries under a property name, with the property
    // that declared it. A probe found the property named per family:
    // Comparer on Dictionary and HashSet, KeyComparer on ImmutableHashSet
    // and ImmutableDictionary.
    private static (PropertyInfo Property, object Value)? ComparerProperty(
        object value,
        string name
    )
    {
        var property = value
            .GetType()
            .GetProperty(name, BindingFlags.Instance | BindingFlags.Public);
        var comparer = property?.GetValue(value);
        return property is not null && comparer is not null ? (property, comparer) : null;
    }

    // The literal expression for a comparer, or null when the collection is
    // rebuilt with the same comparison rule anyway: the default comparer, by
    // identity, is the one a literal without the argument uses.
    private static string? ComparerExpression(object? comparer, Type elementType)
    {
        if (comparer is null || ReferenceEquals(comparer, DefaultComparerOf(elementType)))
        {
            return null;
        }

        var named = NamedComparers.FirstOrDefault(entry =>
            ReferenceEquals(comparer, entry.Comparer)
        );
        if (named.Comparer is not null)
        {
            return named.Name;
        }

        // A custom comparer is a struct or class like any other: its state is
        // the literal's state, and the struct-and-class machinery freezes it.
        var type = comparer.GetType();
        if (!CanSerialize(type))
        {
            throw new NotSupportedException(
                "the comparer of type '"
                    + TypeName(type)
                    + "' has no literal form"
                    + (DescribeFailure(type) is string reason ? ". " + reason : string.Empty)
            );
        }

        var builder = new StringBuilder();
        RenderValue(builder, comparer);
        return builder.ToString();
    }

    // The comparer argument a Dictionary literal carries: empty when the
    // default reproduces the rule, parenthesised otherwise.
    private static string DictionaryComparerArgument(object value, Type keyType)
    {
        var found = ComparerProperty(value, "Comparer") ?? ComparerProperty(value, "KeyComparer");
        var expression = ComparerExpression(found?.Value, keyType);
        return expression is null ? string.Empty : "(" + expression + ")";
    }

    // The WithComparers segment an ImmutableDictionary literal carries:
    // empty when both default, the one-comparer form when only the key
    // comparer differs, and the two-comparer form otherwise - with the key
    // named as EqualityComparer<T>.Default when it is the default but the
    // value comparer must still be written out.
    private static string ComparersSegment(Type keyType, Type valueType, object value)
    {
        var key = ComparerExpression(
            (ComparerProperty(value, "Comparer") ?? ComparerProperty(value, "KeyComparer"))?.Value,
            keyType
        );
        var valueComparer = ComparerExpression(
            ComparerProperty(value, "ValueComparer")?.Value,
            valueType
        );

        if (key is null && valueComparer is null)
        {
            return string.Empty;
        }

        if (valueComparer is null)
        {
            return ".WithComparers(" + key + ")";
        }

        if (key is null)
        {
            key = DefaultComparerName(keyType);
        }

        return ".WithComparers(" + key + ", " + valueComparer + ")";
    }

    // The set comparer and the element it compares, or null when the set
    // carries no comparer the default literal would not reproduce. A probe
    // settled the route: a collection expression names no type and carries no
    // comparer, and ImmutableHashSet has no Create overload that takes one,
    // so a set with a comparer is written as the named form instead.
    private static (string Expression, Type ElementType)? SetComparer(object value)
    {
        var found = ComparerProperty(value, "KeyComparer") ?? ComparerProperty(value, "Comparer");
        if (found is null)
        {
            return null;
        }

        var (property, comparer) = found.Value;

        // The property's declared type is IEqualityComparer<T>: T is the
        // element the set compares, and the default a literal would use.
        if (
            !property.PropertyType.IsGenericType
            || property.PropertyType.GetGenericTypeDefinition() != typeof(IEqualityComparer<>)
        )
        {
            return null;
        }

        var elementType = property.PropertyType.GetGenericArguments()[0];
        var expression = ComparerExpression(comparer, elementType);
        return expression is null ? null : (expression, elementType);
    }
}
