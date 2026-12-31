using System.Collections.Immutable;
using System.Globalization;
using Firebreak;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Augur;

/// <summary>
/// Whether a target can be frozen at all. Every refusal is a located failure, and a target with more than one refusal reports all of them at once.
/// </summary>
public sealed partial class AugurSourceGenerator
{
    private static Result<Target> ValidateTarget(Target target)
    {
        var node = target.AttributeNode;
        var errors = new List<GenerationError>();

        if (target.IsGeneric)
        {
            errors.Add(
                GenerationError.AtFormat(
                    Descriptors.GenericMethodsNotSupported,
                    node,
                    target.MethodName
                )
            );
        }

        if (target.IsAsync)
        {
            errors.Add(
                GenerationError.AtFormat(
                    Descriptors.AsyncTargetNotSupported,
                    node,
                    target.MethodName
                )
            );
        }

        if (!target.IsAccessible)
        {
            errors.Add(
                GenerationError.AtFormat(
                    Descriptors.TargetNotAccessible,
                    node,
                    target.MethodName,
                    target.InaccessibleSymbol
                )
            );
        }

        if (target.ContainerNamespace.Length == 0)
        {
            errors.Add(
                GenerationError.AtFormat(
                    Descriptors.ReceiverInGlobalNamespace,
                    node,
                    target.MethodName
                )
            );
        }

        if (target.Chain.Any(level => !level.IsPartial))
        {
            var nonPartial = target.Chain.First(level => !level.IsPartial);
            errors.Add(
                GenerationError.AtFormat(
                    Descriptors.ContainingTypeNotPartial,
                    node,
                    target.MethodName,
                    nonPartial.Name
                )
            );
        }

        if (!target.IsStatic && !target.InstanceConstructible)
        {
            errors.Add(
                GenerationError.AtFormat(
                    Descriptors.InstanceTargetNotConstructible,
                    node,
                    target.MethodName,
                    target.TypeName
                )
            );
        }

        if (target.HasDomain)
        {
            var size = (long)target.DomainMax - target.DomainMin + 1;
            var domainIsUsable =
                target.DomainBoundsAreReadable
                && target.Parameters.Count == 1
                && target.Parameters[0].RefKindKeyword.Length == 0
                && target.Parameters[0].DefaultValue.Length == 0
                && IsIntegralDisplay(target.Parameters[0].TypeDisplay)
                && target.DomainMax >= target.DomainMin
                && target.DomainMin >= target.ParameterTypeMin
                && target.DomainMax <= target.ParameterTypeMax
                && size <= MaxDomainSize;

            if (!domainIsUsable)
            {
                errors.Add(
                    GenerationError.AtFormat(
                        Descriptors.FrozenDomainInvalid,
                        node,
                        target.MethodName,
                        target.DomainText,
                        MaxDomainSize.ToString(CultureInfo.InvariantCulture)
                    )
                );
            }
        }

        return errors.Count == 0 ? Result.Ok(target) : Result.Err<Target>(errors);
    }

    private static bool IsIntegralDisplay(string typeDisplay)
    {
        return typeDisplay
            is "int"
                or "long"
                or "short"
                or "byte"
                or "uint"
                or "ulong"
                or "ushort"
                or "sbyte"
                or "char";
    }
}
