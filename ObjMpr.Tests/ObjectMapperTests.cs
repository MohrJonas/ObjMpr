using System.Linq.Expressions;
using Mohr.Jonas.ObjMpr;

namespace ObjMpr.Tests;

public class ObjectMapperTests
{
    public sealed class Source
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public string? FirstName { get; set; }
        public string? LastName { get; set; }
        public string? Email { get; set; }
        public int Count { get; set; }
    }

    public sealed class Target
    {
        public string? Name { get; set; }
        public string? FullName { get; set; }
        public string? EmailLocal { get; set; }
        public string? EmailDomain { get; set; }
        public int Count { get; set; }
    }

    public sealed class FieldSource
    {
        public string? Value;
    }

    public sealed class FieldTarget
    {
        public string? Value;
    }

    public sealed record InitOnlyTarget
    {
        public string? Name { get; init; }
    }

    public sealed class ReadOnlyNameTarget
    {
        public string? Name { get; } = "fixed";
    }

    public sealed class AutoTarget
    {
        public string? Id { get; set; }
        public string? Name { get; set; }
        public int Count { get; set; }
    }

    public sealed class NameOnly
    {
        public string? Name { get; set; }
    }

    public sealed class MinimalSource
    {
        public int Id { get; set; }
        public string? Name { get; set; }
    }

    public sealed class MinimalTarget
    {
        public string? Name { get; set; }
        public string? Extra { get; set; }
    }

    public sealed class NoDefaultConstructorTarget
    {
        public NoDefaultConstructorTarget(int value) { }

        public string? Name { get; set; }
    }

    [Fact]
    public void Bind_CopiesValueFromSourceToTarget()
    {
        var mapper = new ObjectMapper<Source, Target>(c => c.Bind(s => s.Name, t => t.Name));

        var target = mapper.Map(new Source { Name = "John" });

        Assert.Equal("John", target.Name);
    }

    [Fact]
    public void Bind_WorksWithFields()
    {
        var mapper = new ObjectMapper<FieldSource, FieldTarget>(c => c.Bind(s => s.Value, t => t.Value));

        var target = mapper.Map(new FieldSource { Value = "x" });

        Assert.Equal("x", target.Value);
    }

    [Fact]
    public void Bind_SetsInitOnlyProperty()
    {
        var mapper = new ObjectMapper<Source, InitOnlyTarget>(c => c.Bind(s => s.Name, t => t.Name));

        var target = mapper.Map(new Source { Name = "John" });

        Assert.Equal("John", target.Name);
    }

    [Fact]
    public void Bind_UsesFallbackValueWhenSourceIsDefault()
    {
        var mapper = new ObjectMapper<Source, Target>(c => c.Bind(s => s.Name, t => t.Name, "unknown"));

        Assert.Equal("unknown", mapper.Map(new Source()).Name);
        Assert.Equal("John", mapper.Map(new Source { Name = "John" }).Name);
    }

    [Fact]
    public void Bind_UsesFallbackValueTypeWhenSourceIsDefault()
    {
        var mapper = new ObjectMapper<Source, Target>(c => c.Bind(s => s.Count, t => t.Count, 42));

        Assert.Equal(42, mapper.Map(new Source { Count = 0 }).Count);
        Assert.Equal(5, mapper.Map(new Source { Count = 5 }).Count);
    }

    [Fact]
    public void Bind_UsesFallbackFactoryWhenSourceIsDefault()
    {
        var mapper = new ObjectMapper<Source, Target>(c => c.Bind(s => s.Name, t => t.Name, () => "generated"));

        Assert.Equal("generated", mapper.Map(new Source()).Name);
        Assert.Equal("John", mapper.Map(new Source { Name = "John" }).Name);
    }

    [Fact]
    public void Bind_MapperTransformsValue()
    {
        var mapper = new ObjectMapper<Source, Target>(c => c.Bind(s => s.Id, t => t.Name, id => "#" + id));

        var target = mapper.Map(new Source { Id = 5 });

        Assert.Equal("#5", target.Name);
    }

    [Fact]
    public void Bind_MapperWithFallback_UsesMapperOnFallbackWhenSourceIsDefault()
    {
        var mapper = new ObjectMapper<Source, Target>(c => c.Bind(s => s.Id, t => t.Name, id => $"#{id}", 7));

        Assert.Equal("#7", mapper.Map(new Source { Id = 0 }).Name);
        Assert.Equal("#3", mapper.Map(new Source { Id = 3 }).Name);
    }

    [Fact]
    public void Bind_MapperWithFallbackFactory_UsesMapperOnFallbackWhenSourceIsDefault()
    {
        var mapper = new ObjectMapper<Source, Target>(c => c.Bind(s => s.Id, t => t.Name, id => $"#{id}", () => 7));

        Assert.Equal("#7", mapper.Map(new Source { Id = 0 }).Name);
        Assert.Equal("#3", mapper.Map(new Source { Id = 3 }).Name);
    }

    [Fact]
    public void BindConverging_CombinesTwoSources()
    {
        var mapper = new ObjectMapper<Source, Target>(c => c.BindConverging(
            s => s.FirstName,
            s => s.LastName,
            t => t.FullName,
            (first, last) => $"{last}, {first}"
        ));

        Assert.Equal("Doe, John", mapper.Map(new Source { FirstName = "John", LastName = "Doe" }).FullName);
        Assert.Equal(", John", mapper.Map(new Source { FirstName = "John" }).FullName);
    }

    [Fact]
    public void BindConverging_CombinesThreeSources()
    {
        var mapper = new ObjectMapper<Source, Target>(c => c.BindConverging(
            s => s.FirstName,
            s => s.LastName,
            s => s.Email,
            t => t.FullName,
            (first, last, email) => $"{last}, {first} <{email}>"
        ));

        var target = mapper.Map(new Source { FirstName = "John", LastName = "Doe", Email = "john@example.com" });

        Assert.Equal("Doe, John <john@example.com>", target.FullName);
    }

    [Fact]
    public void BindDiverging_SplitsOneSourceIntoTwoTargets()
    {
        var mapper = new ObjectMapper<Source, Target>(c => c.BindDiverging(
            s => s.Email,
            t => t.EmailLocal,
            t => t.EmailDomain,
            email => SplitEmail(email)
        ));

        var target = mapper.Map(new Source { Email = "john@example.com" });

        Assert.Equal("john", target.EmailLocal);
        Assert.Equal("example.com", target.EmailDomain);
    }

    private static (string, string) SplitEmail(string? email)
    {
        var parts = (email ?? string.Empty).Split('@');
        return (parts[0], parts.Length > 1 ? parts[1] : string.Empty);
    }

    [Fact]
    public void Ignore_SourceMemberSatisfiesThrowOnUnhandledSourceMember()
    {
        var mapper = new ObjectMapper<MinimalSource, MinimalTarget>(c =>
        {
            c.UnhandledMemberOptions = UnhandledMemberOptions.ThrowOnUnhandledSourceMember;
            c.Bind(s => s.Name, t => t.Name).Ignore(s => s.Id);
        });

        Assert.Equal("x", mapper.Map(new MinimalSource { Name = "x" }).Name);
    }

    [Fact]
    public void Ignore_TargetMemberSatisfiesThrowOnUnhandledTargetMember()
    {
        var mapper = new ObjectMapper<MinimalSource, MinimalTarget>(c =>
        {
            c.UnhandledMemberOptions = UnhandledMemberOptions.ThrowOnUnhandledTargetMember;
            c.Bind(s => s.Name, t => t.Name).Ignore(t => t.Extra);
        });

        Assert.Equal("x", mapper.Map(new MinimalSource { Name = "x" }).Name);
    }

    [Fact]
    public void Map_ReturnsNewInstanceForEachCall()
    {
        var mapper = new ObjectMapper<Source, Target>(c => c.Bind(s => s.Name, t => t.Name));
        var source = new Source { Name = "John" };

        var first = mapper.Map(source);
        var second = mapper.Map(source);

        Assert.NotSame(first, second);
        Assert.Equal("John", second.Name);
    }

    [Fact]
    public void MapAll_MapsParams()
    {
        var mapper = new ObjectMapper<Source, Target>(c => c.Bind(s => s.Name, t => t.Name));

        var names = mapper.MapAll(new Source { Name = "a" }, new Source { Name = "b" }).Select(t => t.Name).ToList();

        Assert.Equal(new[] { "a", "b" }, names);
    }

    [Fact]
    public void MapAll_MapsEnumerable()
    {
        var mapper = new ObjectMapper<Source, Target>(c => c.Bind(s => s.Name, t => t.Name));
        var sources = new List<Source> { new() { Name = "a" }, new() { Name = "b" } };

        var names = mapper.MapAll(sources).Select(t => t.Name).ToList();

        Assert.Equal(new[] { "a", "b" }, names);
    }

    [Fact]
    public void MapAll_IsEager()
    {
        var mapper = new ObjectMapper<Source, Target>(c => c.Bind(s => s.Name, t => t.Name));
        var enumerated = false;
        IEnumerable<Source> Sources()
        {
            enumerated = true;
            yield return new Source();
        }

        _ = mapper.MapAll(Sources());

        Assert.True(enumerated);
    }

    [Fact]
    public void Map_ThrowsOnNullSource()
    {
        var mapper = new ObjectMapper<Source, Target>(c => c.Bind(s => s.Name, t => t.Name));

        Assert.Throws<ArgumentNullException>(() => mapper.Map(null!));
    }

    [Fact]
    public void MapAll_ThrowsOnNullEnumerable()
    {
        var mapper = new ObjectMapper<Source, Target>(c => c.Bind(s => s.Name, t => t.Name));

        Assert.Throws<ArgumentNullException>(() => mapper.MapAll((IEnumerable<Source>)null!));
    }

    [Fact]
    public void MapAll_ThrowsOnNullArray()
    {
        var mapper = new ObjectMapper<Source, Target>(c => c.Bind(s => s.Name, t => t.Name));

        Assert.Throws<ArgumentNullException>(() => mapper.MapAll((Source[])null!));
    }

    [Fact]
    public void AutoMapping_CopiesMembersWithSameNameAndType()
    {
        var mapper = new ObjectMapper<Source, Target>(c => c.AutoMapping = true);

        var target = mapper.Map(new Source { Name = "John", Count = 3, Email = "john@example.com" });

        Assert.Equal("John", target.Name);
        Assert.Equal(3, target.Count);
        Assert.Null(target.FullName);
        Assert.Null(target.EmailLocal);
    }

    [Fact]
    public void AutoMapping_SkipsMembersWithDifferentType()
    {
        var mapper = new ObjectMapper<Source, AutoTarget>(c => c.AutoMapping = true);

        var target = mapper.Map(new Source { Id = 1, Name = "John" });

        Assert.Null(target.Id);
        Assert.Equal("John", target.Name);
    }

    [Fact]
    public void AutoMapping_SkipsReadOnlyTargets()
    {
        var mapper = new ObjectMapper<Source, ReadOnlyNameTarget>(c => c.AutoMapping = true);

        Assert.Equal("fixed", mapper.Map(new Source { Name = "John" }).Name);
    }

    [Fact]
    public void AutoMapping_ExplicitBindTakesPrecedenceEvenWhenSourceIsNull()
    {
        var mapper = new ObjectMapper<Source, Target>(c =>
        {
            c.AutoMapping = true;
            c.Bind(s => s.FirstName, t => t.Name);
        });

        var target = mapper.Map(new Source { Name = "auto", FirstName = null });

        Assert.Null(target.Name);
    }

    [Fact]
    public void Validation_DefaultOptionsIgnoreUnhandledMembers()
    {
        var mapper = new ObjectMapper<MinimalSource, MinimalTarget>(static _ => { });

        Assert.NotNull(mapper.Map(new MinimalSource()));
    }

    [Fact]
    public void Validation_ThrowsOnUnhandledSourceMember()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => new ObjectMapper<MinimalSource, MinimalTarget>(c =>
        {
            c.UnhandledMemberOptions = UnhandledMemberOptions.ThrowOnUnhandledSourceMember;
            c.Bind(s => s.Name, t => t.Name);
        }));

        Assert.Contains("'Id'", exception.Message);
    }

    [Fact]
    public void Validation_ThrowsOnUnhandledTargetMember()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => new ObjectMapper<MinimalSource, MinimalTarget>(c =>
        {
            c.UnhandledMemberOptions = UnhandledMemberOptions.ThrowOnUnhandledTargetMember;
            c.Bind(s => s.Name, t => t.Name);
        }));

        Assert.Contains("'Extra'", exception.Message);
    }

    [Fact]
    public void Validation_AutoMappedMembersCountAsHandled()
    {
        var mapper = new ObjectMapper<NameOnly, NameOnly>(c =>
        {
            c.AutoMapping = true;
            c.UnhandledMemberOptions = UnhandledMemberOptions.ThrowOnUnhandledSourceMember | UnhandledMemberOptions.ThrowOnUnhandledTargetMember;
        });

        Assert.Equal("x", mapper.Map(new NameOnly { Name = "x" }).Name);
    }

    [Fact]
    public void Validation_ThrowsWhenNotAutoMapped()
    {
        Assert.Throws<InvalidOperationException>(() => new ObjectMapper<NameOnly, NameOnly>(c =>
        {
            c.UnhandledMemberOptions = UnhandledMemberOptions.ThrowOnUnhandledSourceMember;
        }));
    }

    [Fact]
    public void Bind_ThrowsForNonMemberExpression()
    {
        Assert.Throws<ArgumentException>(() => new ObjectMapper<Source, Target>(c => c.Bind(s => s.Id + 1, t => t.Count)));
    }

    [Fact]
    public void Bind_ThrowsForNestedMember()
    {
        Assert.Throws<ArgumentException>(() => new ObjectMapper<Source, Target>(c => c.Bind(s => s.Name!.Length, t => t.Count)));
    }

    [Fact]
    public void Bind_ThrowsForReadOnlyTarget()
    {
        Assert.Throws<ArgumentException>(() => new ObjectMapper<Source, ReadOnlyNameTarget>(c => c.Bind(s => s.Name, t => t.Name)));
    }

    [Fact]
    public void Bind_ThrowsForDuplicateTarget()
    {
        Assert.Throws<InvalidOperationException>(() => new ObjectMapper<Source, Target>(c =>
        {
            c.Bind(s => s.Name, t => t.Name);
            c.Bind(s => s.FirstName, t => t.Name);
        }));
    }

    [Fact]
    public void Ignore_ThrowsWhenTargetAlreadyBound()
    {
        Assert.Throws<InvalidOperationException>(() => new ObjectMapper<Source, Target>(c =>
        {
            c.Bind(s => s.FirstName, t => t.FullName).Ignore(t => t.FullName);
        }));
    }

    [Fact]
    public void Constructor_ThrowsWithoutParameterlessConstructor()
    {
        Assert.Throws<ArgumentException>(() => new ObjectMapper<Source, NoDefaultConstructorTarget>(static _ => { }));
    }

    [Fact]
    public void Constructor_ThrowsOnNullConfigure()
    {
        var exception = Assert.Throws<ArgumentNullException>(() => new ObjectMapper<Source, Target>(null!));

        Assert.Equal("configure", exception.ParamName);
    }

    [Fact]
    public void Bind_ThrowsOnNullSourceSelector()
    {
        var exception = Assert.Throws<ArgumentNullException>(() => new ObjectMapper<Source, Target>(c => c.Bind<string?>(null!, t => t.Name)));

        Assert.Equal("sourceMemberFactory", exception.ParamName);
    }

    [Fact]
    public void Bind_ThrowsOnNullTargetSelector()
    {
        Assert.Throws<ArgumentNullException>(() => new ObjectMapper<Source, Target>(c => c.Bind(s => s.Name, (Expression<Func<Target, string?>>)null!)));
    }

    [Fact]
    public void Bind_ThrowsOnNullMapper()
    {
        Assert.Throws<ArgumentNullException>(() => new ObjectMapper<Source, Target>(c => c.Bind(s => s.Id, t => t.Name, (Func<int, string?>)null!)));
    }

    [Fact]
    public void Bind_ThrowsOnNullFallbackFactory()
    {
        Assert.Throws<ArgumentNullException>(() => new ObjectMapper<Source, Target>(c => c.Bind(s => s.Name, t => t.Name, (Func<string?>)null!)));
    }

    [Fact]
    public void BindConverging_ThrowsOnNullSourceSelector()
    {
        var exception = Assert.Throws<ArgumentNullException>(() => new ObjectMapper<Source, Target>(c =>
            c.BindConverging<string?, string?, string?>(null!, s => s.LastName, t => t.FullName, (first, last) => $"{last}, {first}")));

        Assert.Equal("sourceMember1Factory", exception.ParamName);
    }

    [Fact]
    public void BindConverging_ThrowsOnNullMapper()
    {
        Assert.Throws<ArgumentNullException>(() => new ObjectMapper<Source, Target>(c =>
            c.BindConverging(s => s.FirstName, s => s.LastName, t => t.FullName, (Func<string?, string?, string?>)null!)));
    }

    [Fact]
    public void BindConverging_ThreeSources_ThrowsOnNullMapper()
    {
        Assert.Throws<ArgumentNullException>(() => new ObjectMapper<Source, Target>(c =>
            c.BindConverging(s => s.FirstName, s => s.LastName, s => s.Email, t => t.FullName, (Func<string?, string?, string?, string?>)null!)));
    }

    [Fact]
    public void BindDiverging_ThrowsOnNullMapper()
    {
        Assert.Throws<ArgumentNullException>(() => new ObjectMapper<Source, Target>(c =>
            c.BindDiverging(s => s.Email, t => t.EmailLocal, t => t.EmailDomain, (Func<string?, (string?, string?)>)null!)));
    }

    [Fact]
    public void Ignore_ThrowsOnNullSourceSelector()
    {
        Assert.Throws<ArgumentNullException>(() => new ObjectMapper<Source, Target>(c => c.Ignore((Expression<Func<Source, string?>>)null!)));
    }

    [Fact]
    public void Ignore_ThrowsOnNullTargetSelector()
    {
        var exception = Assert.Throws<ArgumentNullException>(() => new ObjectMapper<Source, Target>(c => c.Ignore((Expression<Func<Target, string?>>)null!)));

        Assert.Equal("targetMemberFactory", exception.ParamName);
    }

    [Fact]
    public void Ignore_ExplicitlyTypedLambdaResolvesSharedMemberName()
    {
        var mapper = new ObjectMapper<Source, Target>(c =>
        {
            c.Ignore((Source s) => s.Name);
            c.Ignore((Target t) => t.Name);
        });

        Assert.Null(mapper.Map(new Source { Name = "John" }).Name);
    }

    public sealed class WideTarget
    {
        public int P1 { get; set; }
        public int P2 { get; set; }
        public int P3 { get; set; }
        public int P4 { get; set; }
        public int P5 { get; set; }
        public int P6 { get; set; }
        public int P7 { get; set; }
        public int P8 { get; set; }
        public int P9 { get; set; }
        public int P10 { get; set; }
        public int P11 { get; set; }
        public int P12 { get; set; }
        public int P13 { get; set; }
        public int P14 { get; set; }
        public int P15 { get; set; }
        public int P16 { get; set; }
    }

    [Fact]
    public void BindConverging_CombinesFourSources()
    {
        var mapper = new ObjectMapper<Source, Target>(c => c.BindConverging(
            s => s.FirstName,
            s => s.LastName,
            s => s.Email,
            s => s.Name,
            t => t.FullName,
            (first, last, email, name) => $"{last}, {first} <{email}> ({name})"
        ));

        var target = mapper.Map(new Source { FirstName = "John", LastName = "Doe", Email = "john@example.com", Name = "J" });

        Assert.Equal("Doe, John <john@example.com> (J)", target.FullName);
    }

    [Fact]
    public void BindConverging_CombinesSixteenSources()
    {
        var mapper = new ObjectMapper<Source, Target>(c => c.BindConverging(
            s => s.Id,
            s => s.Count,
            s => s.Count,
            s => s.Count,
            s => s.Count,
            s => s.Count,
            s => s.Count,
            s => s.Count,
            s => s.Count,
            s => s.Count,
            s => s.Count,
            s => s.Count,
            s => s.Count,
            s => s.Count,
            s => s.Count,
            s => s.Count,
            t => t.Count,
            (a, b, c, d, e, f, g, h, i, j, k, l, m, n, o, p) => a + b + c + d + e + f + g + h + i + j + k + l + m + n + o + p
        ));

        var target = mapper.Map(new Source { Id = 1, Count = 2 });

        Assert.Equal(31, target.Count);
    }

    [Fact]
    public void BindDiverging_SplitsIntoSixteenTargets()
    {
        var mapper = new ObjectMapper<Source, WideTarget>(c => c.BindDiverging(
            s => s.Count,
            t => t.P1,
            t => t.P2,
            t => t.P3,
            t => t.P4,
            t => t.P5,
            t => t.P6,
            t => t.P7,
            t => t.P8,
            t => t.P9,
            t => t.P10,
            t => t.P11,
            t => t.P12,
            t => t.P13,
            t => t.P14,
            t => t.P15,
            t => t.P16,
            count => (count + 1, count + 2, count + 3, count + 4, count + 5, count + 6, count + 7, count + 8, count + 9, count + 10, count + 11, count + 12, count + 13, count + 14, count + 15, count + 16)
        ));

        var target = mapper.Map(new Source { Count = 10 });

        Assert.Equal(11, target.P1);
        Assert.Equal(18, target.P8);
        Assert.Equal(26, target.P16);
    }

    public sealed class Address
    {
        public string? City { get; set; }
    }

    public sealed class AddressDto
    {
        public string? City { get; set; }
    }

    public sealed class Customer
    {
        public string? Name { get; set; }
        public Address Address { get; set; } = null!;
    }

    public sealed class CustomerDto
    {
        public string? Name { get; set; }
        public AddressDto Address { get; set; } = null!;
    }

    public sealed class Order
    {
        public string? Number { get; set; }
    }

    public sealed class OrderDto
    {
        public string? Number { get; set; }
    }

    public sealed class Basket
    {
        public List<Order> Orders { get; set; } = null!;
    }

    public sealed class BasketDto
    {
        public List<OrderDto> Orders { get; set; } = null!;
    }

    public sealed class BasketArrayDto
    {
        public OrderDto[] Orders { get; set; } = null!;
    }

    [Fact]
    public void Map_WithExistingTarget_UpdatesAndReturnsSameInstance()
    {
        var mapper = new ObjectMapper<Source, Target>(c => c.Bind(s => s.Name, t => t.Name));
        var existing = new Target { FullName = "kept" };

        var result = mapper.Map(new Source { Name = "John" }, existing);

        Assert.Same(existing, result);
        Assert.Equal("John", existing.Name);
        Assert.Equal("kept", existing.FullName);
    }

    [Fact]
    public void Map_WithExistingTarget_LeavesIgnoredMembersUnchanged()
    {
        var mapper = new ObjectMapper<Source, Target>(c =>
        {
            c.Bind(s => s.Name, t => t.Name);
            c.Ignore((Target t) => t.FullName);
        });
        var existing = new Target { FullName = "kept" };

        mapper.Map(new Source { Name = "John" }, existing);

        Assert.Equal("kept", existing.FullName);
    }

    [Fact]
    public void Map_WithExistingTarget_CopiesNullValues()
    {
        var mapper = new ObjectMapper<Source, Target>(c => c.Bind(s => s.Name, t => t.Name));
        var existing = new Target { Name = "old" };

        mapper.Map(new Source { Name = null }, existing);

        Assert.Null(existing.Name);
    }

    [Fact]
    public void Map_WithExistingTarget_ThrowsOnNullArguments()
    {
        var mapper = new ObjectMapper<Source, Target>(c => c.Bind(s => s.Name, t => t.Name));

        var sourceException = Assert.Throws<ArgumentNullException>(() => mapper.Map(null!, new Target()));
        Assert.Equal("source", sourceException.ParamName);

        var targetException = Assert.Throws<ArgumentNullException>(() => mapper.Map(new Source(), null!));
        Assert.Equal("target", targetException.ParamName);
    }

    [Fact]
    public void Bind_NestedMapper_MapsSingleObject()
    {
        var mapper = new ObjectMapper<Customer, CustomerDto>(c => c.Bind(
            s => s.Address,
            t => t.Address,
            new ObjectMapper<Address, AddressDto>(a => a.Bind(s => s.City, t => t.City))
        ));

        var target = mapper.Map(new Customer { Address = new Address { City = "Berlin" } });

        Assert.NotNull(target.Address);
        Assert.Equal("Berlin", target.Address.City);
    }

    [Fact]
    public void Bind_NestedMapper_NullProducesNull()
    {
        var mapper = new ObjectMapper<Customer, CustomerDto>(c =>
        {
            c.Bind(s => s.Name, t => t.Name);
            c.Bind(
                s => s.Address,
                t => t.Address,
                new ObjectMapper<Address, AddressDto>(a => a.Bind(s => s.City, t => t.City))
            );
        });

        var target = mapper.Map(new Customer { Name = "John", Address = null! });

        Assert.Equal("John", target.Name);
        Assert.Null(target.Address);
    }

    [Fact]
    public void Bind_CollectionMapper_MapsItemsInOrder()
    {
        var mapper = new ObjectMapper<Basket, BasketDto>(c => c.Bind(
            s => s.Orders,
            t => t.Orders,
            new ObjectMapper<Order, OrderDto>(o => o.Bind(s => s.Number, t => t.Number))
        ));

        var target = mapper.Map(new Basket { Orders = [new Order { Number = "1" }, new Order { Number = "2" }, new Order { Number = "3" }] });

        Assert.NotNull(target.Orders);
        Assert.Equal(new[] { "1", "2", "3" }, target.Orders.Select(order => order.Number));
    }

    [Fact]
    public void Bind_CollectionMapper_NullSequenceProducesNull()
    {
        var mapper = new ObjectMapper<Basket, BasketDto>(c => c.Bind(
            s => s.Orders,
            t => t.Orders,
            new ObjectMapper<Order, OrderDto>(o => o.Bind(s => s.Number, t => t.Number))
        ));

        var target = mapper.Map(new Basket { Orders = null! });

        Assert.Null(target.Orders);
    }

    [Fact]
    public void Bind_CollectionMapper_ThrowsForArrayTarget()
    {
        Assert.Throws<ArgumentException>(() => new ObjectMapper<Basket, BasketArrayDto>(c => c.Bind(
            s => s.Orders,
            t => t.Orders,
            new ObjectMapper<Order, OrderDto>(o => o.Bind(s => s.Number, t => t.Number))
        )));
    }

    [Fact]
    public void Bind_CollectionMapper_ThrowsOnNullItem()
    {
        var mapper = new ObjectMapper<Basket, BasketDto>(c => c.Bind(
            s => s.Orders,
            t => t.Orders,
            new ObjectMapper<Order, OrderDto>(o => o.Bind(s => s.Number, t => t.Number))
        ));

        Assert.Throws<ArgumentNullException>(() => mapper.Map(new Basket { Orders = [new Order { Number = "1" }, null!] }));
    }

    [Fact]
    public void Map_NullableTypeArguments_MapsObject()
    {
        var mapper = new ObjectMapper<Address?, AddressDto?>(a => a.Bind(s => s!.City, t => t!.City));

        var target = mapper.Map(new Address { City = "Berlin" });

        Assert.NotNull(target);
        Assert.Equal("Berlin", target.City);
        Assert.Throws<ArgumentNullException>(() => mapper.Map(null!));
    }
}
