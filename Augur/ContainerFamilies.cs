using System;
using System.Collections.Generic;

namespace Augur;

/// <summary>
/// The container families Augur knows, in one table. The serializer decides
/// mutability and serialization from the Kind, the generator decides the
/// frozen surface from the Surface, and adding a family is an edit here and
/// nowhere else. The keys are generic definition full names, because the
/// generator targets netstandard2.0, where the immutable collection types are
/// absent and a name is the only match available.
/// </summary>
internal static class ContainerFamilies
{
    /// <summary>
    /// What a container is: a mutable list or dictionary the caller can change,
    /// or a frozen list or dictionary family written as its own literal.
    /// </summary>
    internal enum Kind
    {
        List,
        Dictionary,
        FrozenList,
        FrozenDictionary,
    }

    private sealed record Entry(Kind Kind, FrozenSurface Surface, string? Literal);

    internal const string ImmutableArrayName =
        "global::System.Collections.Immutable.ImmutableArray";

    internal const string ImmutableListName = "global::System.Collections.Immutable.ImmutableList";

    internal const string ImmutableHashSetName =
        "global::System.Collections.Immutable.ImmutableHashSet";

    internal const string ImmutableDictionaryName =
        "global::System.Collections.Immutable.ImmutableDictionary";

    private static readonly Dictionary<string, Entry> ByName = new(StringComparer.Ordinal)
    {
        ["System.Collections.Generic.List`1"] = new(Kind.List, FrozenSurface.Runtime, null),
        ["System.Collections.Generic.IList`1"] = new(Kind.List, FrozenSurface.Runtime, null),
        ["System.Collections.Generic.IReadOnlyList`1"] = new(
            Kind.List,
            FrozenSurface.FrozenList,
            null
        ),
        ["System.Collections.Generic.IEnumerable`1"] = new(Kind.List, FrozenSurface.Runtime, null),
        ["System.Collections.Generic.ICollection`1"] = new(Kind.List, FrozenSurface.Runtime, null),
        ["System.Collections.Generic.IReadOnlyCollection`1"] = new(
            Kind.List,
            FrozenSurface.FrozenList,
            null
        ),
        ["System.Collections.Generic.Dictionary`2"] = new(
            Kind.Dictionary,
            FrozenSurface.Runtime,
            null
        ),
        ["System.Collections.Generic.IDictionary`2"] = new(
            Kind.Dictionary,
            FrozenSurface.Runtime,
            null
        ),
        ["System.Collections.Generic.IReadOnlyDictionary`2"] = new(
            Kind.Dictionary,
            FrozenSurface.FrozenDictionary,
            null
        ),
        ["System.Collections.Immutable.ImmutableArray`1"] = new(
            Kind.FrozenList,
            FrozenSurface.FrozenList,
            ImmutableArrayName
        ),
        ["System.Collections.Immutable.ImmutableList`1"] = new(
            Kind.FrozenList,
            FrozenSurface.FrozenList,
            ImmutableListName
        ),
        ["System.Collections.Immutable.ImmutableHashSet`1"] = new(
            Kind.FrozenList,
            FrozenSurface.FrozenList,
            ImmutableHashSetName
        ),
        ["System.Collections.Immutable.ImmutableDictionary`2"] = new(
            Kind.FrozenDictionary,
            FrozenSurface.FrozenDictionary,
            ImmutableDictionaryName
        ),
    };

    /// <summary>
    /// The family a generic definition belongs to, or null when it is not one
    /// of the known containers.
    /// </summary>
    /// <param name="definition">The generic type definition.</param>
    /// <returns>The family, or null.</returns>
    internal static Kind? KindOf(Type definition)
    {
        return definition.FullName is string name && ByName.TryGetValue(name, out var entry)
            ? entry.Kind
            : null;
    }

    /// <summary>
    /// The literal name a frozen family is written with, or null when the
    /// definition is not a frozen family.
    /// </summary>
    /// <param name="definition">The generic type definition.</param>
    /// <returns>The literal name, or null.</returns>
    internal static string? LiteralOf(Type definition)
    {
        return definition.FullName is string name && ByName.TryGetValue(name, out var entry)
            ? entry.Literal
            : null;
    }

    /// <summary>
    /// The frozen surface a declaration promises, by its generic definition
    /// full name with the arity tick already appended; the generator reads the
    /// symbol side and normalises the name before asking.
    /// </summary>
    /// <param name="definitionName">The normalised definition full name.</param>
    /// <returns>The surface, or null when the declaration is not a container.</returns>
    internal static FrozenSurface? SurfaceOf(string definitionName)
    {
        return ByName.TryGetValue(definitionName, out var entry) ? entry.Surface : null;
    }
}
