# ObjMpr

ObjMpr is a lightweight object-to-object mapper for .NET. You configure the bindings once, using lambda expressions, and then map as many objects as you need. It is useful for turning database entities into view models, DTOs or any other type.

## Packages

| Package | Purpose |
| --- | --- |
| [`Mohr.Jonas.ObjMpr`](https://www.nuget.org/packages/Mohr.Jonas.ObjMpr) | The mapper itself. |
| [`Mohr.Jonas.ObjMpr.Inversion`](https://www.nuget.org/packages/Mohr.Jonas.ObjMpr.Inversion) | Optional extension that creates an inverse mapper, for example to map a view model back to an entity. |

```shell
dotnet add package Mohr.Jonas.ObjMpr
dotnet add package Mohr.Jonas.ObjMpr.Inversion
```

## Quick start

```csharp
using Mohr.Jonas.ObjMpr;

internal sealed record DatabaseUser
{
    public required int Id { get; init; }
    public string? Username { get; init; }
    public string? FirstName { get; init; }
    public string? LastName { get; init; }
    public required string EmailAddress { get; init; }
}

internal sealed record UserViewModel
{
    public required string Username { get; init; }
    public required string DisplayName { get; init; }
    public required string EmailLocalPart { get; init; }
    public required string EmailDomainPart { get; init; }
}

var mapper = new ObjectMapper<DatabaseUser, UserViewModel>(static configure =>
{
    configure
        .Bind(
            static src => src.Username,
            static dst => dst.Username,
            "<unknown>"
        )
        .BindConverging(
            static src => src.FirstName,
            static src => src.LastName,
            static dst => dst.DisplayName,
            (firstName, lastName) => $"{lastName}, {firstName}"
        )
        .BindDiverging(
            static src => src.EmailAddress,
            static dst => dst.EmailLocalPart,
            static dst => dst.EmailDomainPart,
            static email =>
            {
                var parts = email.Split("@");
                return (parts[0], parts[1]);
            }
        )
        .Ignore(static src => src.Id);
});

UserViewModel viewModel = mapper.Map(new DatabaseUser
{
    Id = 1,
    Username = null,
    FirstName = "John",
    LastName = "Doe",
    EmailAddress = "john@example.com"
});
// viewModel.Username    == "<unknown>"
// viewModel.DisplayName == "Doe, John"
// viewModel.EmailLocalPart == "john"
// viewModel.EmailDomainPart == "example.com"
```

## Configuring a mapper

Create a mapper with `new ObjectMapper<TSource, TTarget>(configure)`. The callback runs once, inside the constructor. Every binding method returns the mapper, so calls can be chained. Use `Map` or `MapAll` to convert objects. Each call to `Map` creates a new target object with its parameterless constructor.

| Method | Description |
| --- | --- |
| `Bind(src, dst)` | Copies a value of the same type. |
| `Bind(src, dst, mapper)` | Converts the value with `mapper` before assigning it. |
| `Bind(src, dst, fallback)` / `Bind(src, dst, fallbackFactory)` | Uses the fallback when the source value is `default`, for example `null`. |
| `Bind(src, dst, mapper, fallback)` / `Bind(src, dst, mapper, fallbackFactory)` | Combines a conversion with a fallback. The fallback is converted too. |
| `Bind(src, dst, nestedMapper)` | Maps a nested object with another `ObjectMapper`. A `null` source produces a `null` target. |
| `Bind(srcItems, dstItems, itemMapper)` | Maps each item of a sequence into a new `List<T>`. |
| `BindConverging(src1, ..., srcN, dst, mapper)` | Combines 2 to 16 source members into one target member. |
| `BindDiverging(src, dst1, ..., dstN, mapper)` | Splits one source member into 2 to 16 target members. |
| `Ignore(dst)` / `Ignore(src)` | Marks a member as intentionally unmapped. |
| `Map(source)` / `Map(source, target)` | Maps one object, either into a new target or into an existing one. |
| `MapAll(sources)` | Maps a sequence of objects. |

### Automatic mapping

Set `AutoMapping = true` to bind public fields and properties that have the same name and exact type. Automatic bindings are added after the explicit ones, and members that are already bound or ignored are skipped.

```csharp
new ObjectMapper<DatabaseUser, UserViewModel>(static configure =>
{
    configure.AutoMapping = true;
    // ...
});
```

### Validating members

`UnhandledMemberOptions` controls what happens to members that are neither bound, ignored nor auto-mapped. The check runs once, when the mapper is constructed.

| Option | Effect |
| --- | --- |
| `Ignore` (default) | Unhandled members are skipped. |
| `ThrowOnUnhandledSourceMember` | Throws `InvalidOperationException` if a readable source member is unhandled. |
| `ThrowOnUnhandledTargetMember` | Throws `InvalidOperationException` if a writable target member is unhandled. |

The options can be combined with `|`:

```csharp
configure.UnhandledMemberOptions =
    UnhandledMemberOptions.ThrowOnUnhandledSourceMember | UnhandledMemberOptions.ThrowOnUnhandledTargetMember;
```

## Inverting a mapper

With the `Mohr.Jonas.ObjMpr.Inversion` package, call `Invert()` to create a mapper that maps in the opposite direction:

```csharp
using Mohr.Jonas.ObjMpr.Inversion;

var mapper = new ObjectMapper<DatabaseUser, UserViewModel>(static configure =>
{
    configure.Bind(static src => src.Username, static dst => dst.Username);
});

var inverse = mapper.Invert(); // ObjectMapper<UserViewModel, DatabaseUser>
```

Only mappers made of direct `Bind(source, target)` calls and automatic mapping can be inverted. Inverting any other binding throws `InvalidOperationException`. This includes fallbacks, conversions, nested mappers, `BindConverging` and `BindDiverging`. The inverse mapper uses default options.

## Null handling

- `Map(null)` and `MapAll` with a `null` element throw `ArgumentNullException`.
- A `null` nested object or sequence produces a `null` target member.
- Null values are copied as they are, unless a fallback is configured.

## Requirements

- .NET 10 (`net10.0`).
- The target type needs a parameterless constructor.

## License

MIT. See the repository for details.

## Repository

<https://github.com/mohrjonas/objmpr>
