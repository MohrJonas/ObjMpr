using Mohr.Jonas.ObjMpr;
using Mohr.Jonas.ObjMpr.Inversion;

namespace ObjMpr.Tests;

public class ObjectMapperInversionTests
{
    public sealed class ReadOnlyFieldSource
    {
        public readonly string? Value = "fixed";
    }

    [Fact]
    public void Invert_ReversesDirectBindings()
    {
        var forward = new ObjectMapper<ObjectMapperTests.Source, ObjectMapperTests.Target>(c =>
        {
            c.Bind(s => s.Name, t => t.Name);
            c.Bind(s => s.Count, t => t.Count);
        });
        var inverse = forward.Invert();

        var result = inverse.Map(forward.Map(new ObjectMapperTests.Source { Id = 7, Name = "John", Count = 3 }));

        Assert.Equal("John", result.Name);
        Assert.Equal(3, result.Count);
        Assert.Equal(0, result.Id);
    }

    [Fact]
    public void Invert_ReversesAutoMappings()
    {
        var forward = new ObjectMapper<ObjectMapperTests.Source, ObjectMapperTests.AutoTarget>(c => c.AutoMapping = true);
        var inverse = forward.Invert();

        var result = inverse.Map(forward.Map(new ObjectMapperTests.Source { Name = "John", Count = 3 }));

        Assert.Equal("John", result.Name);
        Assert.Equal(3, result.Count);
    }

    [Fact]
    public void Invert_ThrowsForFallbackBinding()
    {
        var mapper = new ObjectMapper<ObjectMapperTests.Source, ObjectMapperTests.Target>(c => c.Bind(s => s.Name, t => t.Name, "<unknown>"));

        Assert.Throws<InvalidOperationException>(() => mapper.Invert());
    }

    [Fact]
    public void Invert_ThrowsForNestedMapper()
    {
        var mapper = new ObjectMapper<ObjectMapperTests.Customer, ObjectMapperTests.CustomerDto>(c => c.Bind(
            s => s.Address,
            t => t.Address,
            new ObjectMapper<ObjectMapperTests.Address, ObjectMapperTests.AddressDto>(a => a.Bind(s => s.City, t => t.City))
        ));

        Assert.Throws<InvalidOperationException>(() => mapper.Invert());
    }

    [Fact]
    public void Invert_ThrowsForConvergingBinding()
    {
        var mapper = new ObjectMapper<ObjectMapperTests.Source, ObjectMapperTests.Target>(c => c.BindConverging(
            s => s.FirstName,
            s => s.LastName,
            t => t.FullName,
            (first, last) => $"{last}, {first}"
        ));

        Assert.Throws<InvalidOperationException>(() => mapper.Invert());
    }

    [Fact]
    public void Invert_ThrowsWhenSourceMemberIsBoundTwice()
    {
        var mapper = new ObjectMapper<ObjectMapperTests.Source, ObjectMapperTests.Target>(c =>
        {
            c.Bind(s => s.Name, t => t.Name);
            c.Bind(s => s.Name, t => t.FullName);
        });

        Assert.Throws<InvalidOperationException>(() => mapper.Invert());
    }

    [Fact]
    public void Invert_ThrowsWhenSourceFieldIsReadOnly()
    {
        var mapper = new ObjectMapper<ReadOnlyFieldSource, ObjectMapperTests.FieldTarget>(c => c.Bind(s => s.Value, t => t.Value));

        Assert.Throws<ArgumentException>(() => mapper.Invert());
    }

    [Fact]
    public void Invert_ThrowsOnNullMapper()
    {
        ObjectMapper<ObjectMapperTests.Source, ObjectMapperTests.Target> mapper = null!;

        Assert.Throws<ArgumentNullException>(() => mapper.Invert());
    }
}
