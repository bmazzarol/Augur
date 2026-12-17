# AUGUR009 - Interceptors need C# 12

**Severity:** error - the build fails.

Augur replaces a call with an interceptor, and interceptors are a C# 12 feature.
When the compilation is below C# 12 there is no interceptor to attach, so Augur
reports the call rather than silently leaving it alone.

```csharp
// LangVersion 11
var total = Add(2, 3);
```

```text
error AUGUR009: Augur replaces calls to [CompileTime] method 'Add' with an interceptor, which requires LangVersion 12 or later
```

## Fix

Set the language version in the project:

```xml
<PropertyGroup>
  <LangVersion>12</LangVersion>
</PropertyGroup>
```

Or target a TFM that carries C# 12 or later by default. The Augur package ships a
`build/Augur.props` file that opts the compilation in to
`Augur.Interceptors`; it assumes a compiler that understands interceptors.

The minimum target framework for Augur is .NET 6, but interceptors need the C# 12
language version, so a .NET 6 project has to ask for it explicitly.

## See also

- [Interceptors](../articles/interceptors.md) - the namespace opt in
- [AUGUR010](AUGUR010.md) - a call that cannot be intercepted
