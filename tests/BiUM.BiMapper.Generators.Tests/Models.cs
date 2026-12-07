using System.Collections.ObjectModel;

namespace BiUM.BiMapper.Generators.Tests;

public enum SourceStatus
{
    Draft = 0,
    Active = 1,
    Closed = 2
}

public enum TargetStatus
{
    Draft = 0,
    Active = 1,
    Closed = 2
}

public enum RenamedStatus
{
    Closed = 0,
    Draft = 1,
    Active = 2,
    Archived = 3
}

public class Geo
{
    public double Lat { get; set; }
}

public class Address
{
    public string City { get; set; } = string.Empty;

    public string? Street { get; set; }

    public Geo? Geo { get; set; }
}

public class Customer
{
    public string Name { get; set; } = string.Empty;

    public Address? Address { get; set; }
}

public class OrderLine
{
    public string Product { get; set; } = string.Empty;

    public int Quantity { get; set; }

    public decimal Price { get; set; }
}

public class Order
{
    public int Id { get; set; }

    public string? Number { get; set; }

    public Customer? Customer { get; set; }

    public SourceStatus Status { get; set; }

    public SourceStatus OtherStatus { get; set; }

    public SourceStatus? MaybeStatus { get; set; }

    public int? NullableInt { get; set; }

    public int PlainInt { get; set; }

    public long? NullableLong { get; set; }

    public int? NullableNumber { get; set; }

    public string? Amount { get; set; }

    public string? StatusText { get; set; }

    public string? Code { get; set; }

    public string? Duration { get; set; }

    public string? Quantity { get; set; }

    public Guid Reference { get; set; }

    public DateTime CreatedAt { get; set; }

    public int Count { get; set; }

    public double Ratio { get; set; }

    public bool Flag { get; set; }

    public char Letter { get; set; }

    public int EnumNumber { get; set; }

    public SourceStatus Level { get; set; }

    public string? Payload { get; set; }

    public List<OrderLine> Lines { get; set; } = [];

    public OrderLine[]? LineArray { get; set; }

    public List<string>? Tags { get; set; }

    public HashSet<int> Numbers { get; set; } = [];

    public int[] Scores { get; set; } = [];

    public Dictionary<string, OrderLine> LineMap { get; set; } = [];

    public Dictionary<string, long>? Totals { get; set; }

    public IEnumerable<int>? Codes { get; set; }

    public List<OrderLine>? Extra { get; set; }

    public Address? Shipping { get; set; }

    public List<List<int>> Matrix { get; set; } = [];
}

public class OrderLineDto
{
    public string? Product { get; set; }

    public int Quantity { get; set; }

    public decimal Price { get; set; }
}

public class AddressDto
{
    public string? City { get; set; }

    public string? Street { get; set; }
}

public class CustomerDto
{
    public string? Name { get; set; }

    public AddressDto? Address { get; set; }
}

public class OrderDto
{
    public int Id { get; set; }

    public string? Number { get; set; }

    public int NumberLength { get; set; }

    public string? CustomerName { get; set; }

    public string? CustomerAddressCity { get; set; }

    public double CustomerAddressGeoLat { get; set; }

    public CustomerDto? Customer { get; set; }

    public TargetStatus Status { get; set; }

    public RenamedStatus OtherStatus { get; set; }

    public TargetStatus? MaybeStatus { get; set; }

    public int NullableInt { get; set; }

    public int? PlainInt { get; set; }

    public int? NullableLong { get; set; }

    public TargetStatus NullableNumber { get; set; }

    public decimal Amount { get; set; }

    public TargetStatus StatusText { get; set; }

    public Guid Code { get; set; }

    public TimeSpan Duration { get; set; }

    public int? Quantity { get; set; }

    public string? Reference { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public string? Count { get; set; }

    public int Ratio { get; set; }

    public int Flag { get; set; }

    public int Letter { get; set; }

    public SourceStatus EnumNumber { get; set; }

    public long Level { get; set; }

    public object? Payload { get; set; }

    public List<OrderLineDto> Lines { get; set; } = [];

    public OrderLineDto[]? LineArray { get; set; }

    public IReadOnlyList<string>? Tags { get; set; }

    public HashSet<long>? Numbers { get; set; }

    public ISet<int>? Scores { get; set; }

    public Dictionary<string, OrderLineDto>? LineMap { get; set; }

    public IDictionary<string, int>? Totals { get; set; }

    public int[]? Codes { get; set; }

    public Collection<OrderLineDto>? Extra { get; set; }

    public Address? Shipping { get; set; }

    public List<List<long>>? Matrix { get; set; }

    public string? Display { get; set; }

    public string? CityUpper { get; set; }

    public int LineCount { get; set; }

    public decimal Total { get; set; }

    public string? Formatted { get; set; }

    public string? Secret { get; set; }

    public string? PathValue { get; set; }

    public string? Unused { get; set; }
}

public sealed class OrderSummary
{
    public OrderSummary(int id, string? number, decimal total)
    {
        Id = id;
        Number = number;
        Total = total;
    }

    public int Id { get; }

    public string? Number { get; }

    public decimal Total { get; }
}

public record OrderRecord(int Id, string? Number, TargetStatus Status);

public class Account
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string? Code { get; set; }
}

public class AccountDto
{
    private AccountDto()
    {
    }

    public int Id { get; init; }

    public string? Name { get; private set; }

    public string? Code { get; set; }
}

public class RequiredAccountDto
{
    public required string Name { get; set; }

    public int Id { get; set; }
}

public class Node
{
    public string Name { get; set; } = string.Empty;

    public Node? Parent { get; set; }

    public List<Node> Children { get; set; } = [];
}

public class NodeDto
{
    public string? Name { get; set; }

    public NodeDto? Parent { get; set; }

    public List<NodeDto> Children { get; set; } = [];
}

public class Gadget
{
    public int Id { get; set; }

    public string? Name { get; set; }
}

public class GadgetDto
{
    public int Id { get; set; }

    public string? Name { get; set; }
}

public class GadgetView
{
    public int Id { get; set; }

    public string? Name { get; set; }
}

public class Product
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public decimal Price { get; set; }

    public SourceStatus Status { get; set; }
}

public interface IMapFrom<T>
{
    void Mapping(Profile profile)
    {
        profile.CreateMap(typeof(T), GetType());
    }
}

public class ProductDto : IMapFrom<Product>
{
    public int Id { get; set; }

    public string? Name { get; set; }

    [IgnoreMap]
    public decimal Price { get; set; }

    public TargetStatus Status { get; set; }
}

public static class TestFormatting
{
    public static string Format(string? number, int id)
    {
        return (number ?? "none") + "#" + id;
    }
}