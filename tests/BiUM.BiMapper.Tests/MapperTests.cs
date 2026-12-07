using FluentAssertions;
using Xunit;

namespace BiUM.BiMapper.Tests;

public class MapperTests
{
    public enum SourceStatus
    {
        Draft = 0,
        Active = 1,
        Closed = 5
    }

    public enum DestinationStatus
    {
        Draft = 0,
        Closed = 1,
        Active = 2
    }

    public class Customer
    {
        public string Name { get; set; } = string.Empty;

        public Address? Address { get; set; }
    }

    public class Address
    {
        public string City { get; set; } = string.Empty;
    }

    public class Line
    {
        public int Quantity { get; set; }

        public decimal Price { get; set; }
    }

    public class Order
    {
        public Guid Id { get; set; }

        public string Number { get; set; } = string.Empty;

        public int Amount { get; set; }

        public double Ratio { get; set; }

        public int? OptionalCount { get; set; }

        public SourceStatus Status { get; set; }

        public Customer? Customer { get; set; }

        public List<Line>? Lines { get; set; }

        public Dictionary<string, int> Tags { get; set; } = [];

        public string Secret { get; set; } = string.Empty;

        public string? StatusText { get; set; }

        public string GetDescription() => "method" + Number;
    }

    public class LineDto
    {
        public int Quantity { get; set; }

        public decimal Price { get; set; }
    }

    public class CustomerDto
    {
        public string? Name { get; set; }
    }

    public class OrderDto
    {
        public Guid Id { get; set; }

        public string? NUMBER { get; set; }

        public long Amount { get; set; }

        public int Ratio { get; set; }

        public int OptionalCount { get; set; }

        public DestinationStatus Status { get; set; }

        public string? CustomerName { get; set; }

        public string? CustomerAddressCity { get; set; }

        public CustomerDto? Customer { get; set; }

        public List<LineDto>? Lines { get; set; }

        public LineDto[]? LinesArray { get; set; }

        public Dictionary<string, int>? Tags { get; set; }

        public string? Secret { get; set; }

        public string? Label { get; set; }

        public string? Description { get; set; }

        public SourceStatus? StatusText { get; set; }

        public int LinesCount { get; set; }

        public string? AfterMapped { get; set; }

        public string? PrivateSet { get; private set; }
    }

    public record OrderSummary(Guid Id, string Number);

    public class OrderProfile : Profile
    {
        public OrderProfile()
        {
            CreateMap<Order, OrderDto>()
                .ForMember(d => d.Label, o => o.MapFrom(s => s.Number + "-" + s.Customer!.Name))
                .ForMember(d => d.LinesArray, o => o.MapFrom(s => s.Lines))
                .ForMember(d => d.Secret, o => o.Ignore())
                .AfterMap((s, d) => d.AfterMapped = "after:" + s.Number);

            CreateMap<Line, LineDto>();
            CreateMap<Customer, CustomerDto>();
        }
    }

    private static IMapper CreateMapper() => new MapperConfiguration(o => o.AddProfile<OrderProfile>()).CreateMapper();

    private static Order CreateOrder() => new()
    {
        Id = Guid.NewGuid(),
        Number = "A-1",
        Amount = 7,
        Ratio = 2.5,
        OptionalCount = 3,
        Status = SourceStatus.Closed,
        Customer = new Customer { Name = "Acme", Address = new Address { City = "Ankara" } },
        Lines = [new Line { Quantity = 2, Price = 3.5m }, new Line { Quantity = 1, Price = 1m }],
        Tags = new Dictionary<string, int> { ["x"] = 1 },
        Secret = "s",
        StatusText = "Active"
    };

    [Fact]
    public void Maps_members_by_convention_flattening_and_configuration()
    {
        var mapper = CreateMapper();
        var order = CreateOrder();

        var dto = mapper.Map<OrderDto>(order);

        dto.Id.Should().Be(order.Id);
        dto.NUMBER.Should().Be("A-1");
        dto.Amount.Should().Be(7);
        dto.Ratio.Should().Be(2);
        dto.OptionalCount.Should().Be(3);
        dto.Status.Should().Be(DestinationStatus.Closed);
        dto.CustomerName.Should().Be("Acme");
        dto.CustomerAddressCity.Should().Be("Ankara");
        dto.Customer!.Name.Should().Be("Acme");
        dto.Lines.Should().HaveCount(2);
        dto.Lines![0].Price.Should().Be(3.5m);
        dto.LinesArray.Should().HaveCount(2);
        dto.Tags.Should().ContainKey("x");
        dto.Secret.Should().BeNull();
        dto.Label.Should().Be("A-1-Acme");
        dto.Description.Should().BeNull();
        dto.StatusText.Should().Be(SourceStatus.Active);
        dto.LinesCount.Should().Be(2);
        dto.AfterMapped.Should().Be("after:A-1");
    }

    [Fact]
    public void Null_navigation_and_collections_are_handled_like_AutoMapper()
    {
        var mapper = CreateMapper();

        var dto = mapper.Map<OrderDto>(new Order { Number = "B", OptionalCount = null });

        dto.Customer.Should().BeNull();
        dto.CustomerName.Should().BeNull();
        dto.CustomerAddressCity.Should().BeNull();
        dto.Label.Should().BeNull();
        dto.Lines.Should().NotBeNull().And.BeEmpty();
        dto.OptionalCount.Should().Be(0);
    }

    [Fact]
    public void Null_source_returns_null()
    {
        CreateMapper().Map<OrderDto>(null).Should().BeNull();
    }

    [Fact]
    public void Map_into_existing_destination_reuses_instances()
    {
        var mapper = CreateMapper();
        var existingCustomer = new CustomerDto();
        var destination = new OrderDto { Customer = existingCustomer };

        var result = mapper.Map(CreateOrder(), destination);

        result.Should().BeSameAs(destination);
        destination.Customer.Should().BeSameAs(existingCustomer);
        existingCustomer.Name.Should().Be("Acme");
    }

    [Fact]
    public void Lists_map_at_top_level()
    {
        var mapper = CreateMapper();

        var result = mapper.Map<List<LineDto>>(new List<Line> { new() { Quantity = 4 } });

        result.Should().ContainSingle().Which.Quantity.Should().Be(4);
    }

    [Fact]
    public void Constructor_destination_is_supported()
    {
        var mapper = CreateMapper();
        var order = CreateOrder();

        var summary = mapper.Map<OrderSummary>(order);

        summary.Should().Be(new OrderSummary(order.Id, "A-1"));
    }

    [Fact]
    public void Untyped_map_uses_runtime_types()
    {
        var mapper = CreateMapper();

        var result = mapper.Map(new Line { Quantity = 9 }, typeof(Line), typeof(LineDto));

        result.Should().BeOfType<LineDto>().Which.Quantity.Should().Be(9);
    }

    [Fact]
    public void Global_after_map_runs_for_matching_configured_maps()
    {
        var mapper = new MapperConfiguration(o => o
            .AddProfile<OrderProfile>()
            .ForAllMaps((s, d) => d == typeof(LineDto), (_, d) => ((LineDto)d).Quantity = 100))
            .CreateMapper();

        mapper.Map<LineDto>(new Line { Quantity = 1 }).Quantity.Should().Be(100);
    }

    [Fact]
    public void Implicit_maps_can_be_disabled()
    {
        var mapper = new MapperConfiguration(o => o.AllowImplicitMaps = false).CreateMapper();

        var act = () => mapper.Map<LineDto>(new Line());

        act.Should().Throw<BiMapperException>();
    }

    [Fact]
    public void Configuration_validation_reports_unmapped_destination_members()
    {
        var configuration = new MapperConfiguration(o => o.AddProfile<OrderProfile>());

        var exception = configuration.Invoking(c => c.AssertConfigurationIsValid()).Should().Throw<BiMapperConfigurationException>().Which;

        exception.Errors.Should().HaveCount(3);
        exception.Errors.Should().Contain(e => e.EndsWith("'Description'"));
        exception.Errors.Should().Contain(e => e.EndsWith("'AfterMapped'"));
        exception.Errors.Should().Contain(e => e.EndsWith("'PrivateSet'"));
    }

    [Fact]
    public void Projection_matches_map_result()
    {
        var mapper = CreateMapper();
        var orders = new List<Order> { CreateOrder() }.AsQueryable();

        var dto = mapper.ProjectTo<OrderDto>(orders).Single();

        dto.NUMBER.Should().Be("A-1");
        dto.CustomerName.Should().Be("Acme");
        dto.CustomerAddressCity.Should().Be("Ankara");
        dto.Customer!.Name.Should().Be("Acme");
        dto.Lines.Should().HaveCount(2);
        dto.LinesArray.Should().HaveCount(2);
        dto.Label.Should().Be("A-1-Acme");
        dto.Secret.Should().BeNull();
        ((int)dto.Status).Should().Be(5);
    }

    [Fact]
    public void Projection_replaces_closure_parameters()
    {
        var profile = new ParameterProfile();
        var mapper = new MapperConfiguration(o => o.AddProfile(profile)).CreateMapper();
        var lines = new List<Line> { new() { Quantity = 2 } }.AsQueryable();

        var withDefault = mapper.ProjectTo<LineDto>(lines).Single();
        var withParameter = mapper.ProjectTo<LineDto>(lines, new { multiplier = 10 }).Single();

        withDefault.Quantity.Should().Be(2);
        withParameter.Quantity.Should().Be(20);
    }

    private sealed class ParameterProfile : Profile
    {
        public ParameterProfile()
        {
            var multiplier = 1;

            CreateMap<Line, LineDto>().ForMember(d => d.Quantity, o => o.MapFrom(s => s.Quantity * multiplier));
        }
    }
}