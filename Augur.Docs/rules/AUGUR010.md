# AUGUR010 - The call could not be intercepted

**Severity:** warning - the build succeeds, and the call runs at runtime.

Augur asks Roslyn for an interceptable location for each call. Some calls cannot
be rewritten by the compiler, and Augur reports them instead of pretending the
value was frozen.

```text
warning AUGUR010: Augur could not intercept this call to [CompileTime] method 'Add', so it will run at runtime instead
```

The build succeeds. The method is called as usual, so the behaviour is correct -
only the compile-time saving is lost for that call site.

## When it happens

Interceptors attach to ordinary method invocations the binder can rewrite. A call
is not interceptable when Roslyn binds it in a form it cannot substitute - the
generator asks for the location and gets `null` back.

Augur already checks the language version before asking. A compilation below C# 12
gets [AUGUR009](AUGUR009.md) instead.

## It is not the namespace opt in

A missing `InterceptorsNamespaces` entry is silent: the compiler simply ignores
interceptors in namespaces it has not opted in, and Augur cannot see which
namespaces are enabled. If a call you expected to be frozen still runs at runtime
without a diagnostic, check the property:

```xml
<PropertyGroup>
  <InterceptorsNamespaces>$(InterceptorsNamespaces);Augur.Interceptors</InterceptorsNamespaces>
</PropertyGroup>
```

## Fix

Usually nothing. If a call matters for performance, give it a plain statement of
its own:

```csharp
int value = Add(3, 4);
Console.WriteLine(value);
```

## See also

- [Interceptors](../articles/interceptors.md) - the opt in and what it changes
- [AUGUR009](AUGUR009.md) - the LangVersion requirement
