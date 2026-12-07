using FluentAssertions;
using Xunit;

namespace BiUM.BiMapper.Generators.Tests;

public class EquivalenceTests
{
    private static Mapper CreateMapper(bool generated)
    {
        var configuration = new MapperConfiguration(options =>
        {
            options.UseGeneratedMaps = generated;
            options.AddProfile<OrderProfile>();
            options.AddProfile<UnsupportedProfile>();
            options.AddProfile(new MapFromProfile(typeof(EquivalenceTests).Assembly));
        });

        return (Mapper)configuration.CreateMapper();
    }

    private static Order CreateOrder()
    {
        return new Order
        {
            Id = 7,
            Number = "ORD-7",
            Customer = new Customer
            {
                Name = "Ada",
                Address = new Address { City = "Izmir", Street = "Kordon", Geo = new Geo { Lat = 38.42 } }
            },
            Status = SourceStatus.Active,
            OtherStatus = SourceStatus.Closed,
            MaybeStatus = SourceStatus.Draft,
            NullableInt = 5,
            PlainInt = 9,
            NullableLong = 123L,
            NullableNumber = 2,
            Amount = "12.5",
            StatusText = "closed",
            Code = "1c1f7d0e-8a1e-4b0b-9a43-1d6f0a3c8b11",
            Duration = "01:02:03",
            Quantity = "42",
            Reference = Guid.Parse("8b0a3a52-6f43-4a49-a3c8-5f5e2a4fdc77"),
            CreatedAt = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc),
            Count = 3,
            Ratio = 2.5,
            Flag = true,
            Letter = 'A',
            EnumNumber = 1,
            Level = SourceStatus.Closed,
            Payload = "payload",
            Lines =
            [
                new OrderLine { Product = "Pen", Quantity = 2, Price = 1.5m },
                new OrderLine { Product = "Book", Quantity = 1, Price = 10m }
            ],
            LineArray = [new OrderLine { Product = "Cup", Quantity = 4, Price = 3m }],
            Tags = ["a", "b"],
            Numbers = [3, 1, 2],
            Scores = [5, 5, 6],
            LineMap = new Dictionary<string, OrderLine> { ["x"] = new OrderLine { Product = "X", Quantity = 1, Price = 2m } },
            Totals = new Dictionary<string, long> { ["t"] = 10L, ["u"] = 20L },
            Codes = Enumerable.Range(1, 3),
            Extra = [new OrderLine { Product = "Extra", Quantity = 3, Price = 4m }],
            Shipping = new Address { City = "Ankara" },
            Matrix = [[1, 2], [3]]
        };
    }

    private static Order CreateSparseOrder()
    {
        return new Order
        {
            Id = 8,
            CreatedAt = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc),
            Customer = new Customer { Name = "Bob" },
            Amount = string.Empty,
            Code = string.Empty,
            Quantity = string.Empty,
            StatusText = " ",
            LineArray = null,
            Tags = null,
            Totals = null,
            Codes = null,
            Extra = null
        };
    }

    private static TDestination AssertEquivalent<TSource, TDestination>(TSource source)
    {
        var generated = CreateMapper(true).Map<TSource, TDestination>(source);
        var compiled = CreateMapper(false).Map<TSource, TDestination>(source);

        generated.Should().BeEquivalentTo(compiled, options => options.WithStrictOrdering().RespectingRuntimeTypes().IgnoringCyclicReferences());

        return generated;
    }

    [Fact]
    public void Generated_maps_are_registered_only_for_supported_maps()
    {
        GeneratedMapRegistry.IsRegistered(typeof(Order), typeof(OrderDto)).Should().BeTrue();
        GeneratedMapRegistry.IsRegistered(typeof(Product), typeof(ProductDto)).Should().BeTrue();
        GeneratedMapRegistry.IsRegistered(typeof(Node), typeof(NodeDto)).Should().BeFalse();
        GeneratedMapRegistry.IsRegistered(typeof(Gadget), typeof(GadgetDto)).Should().BeFalse();
        GeneratedMapRegistry.IsRegistered(typeof(Gadget), typeof(GadgetView)).Should().BeFalse();
    }

    [Theory]
    [InlineData(typeof(Order), typeof(OrderDto))]
    [InlineData(typeof(OrderLine), typeof(OrderLineDto))]
    [InlineData(typeof(Customer), typeof(CustomerDto))]
    [InlineData(typeof(Address), typeof(AddressDto))]
    [InlineData(typeof(Order), typeof(OrderSummary))]
    [InlineData(typeof(Order), typeof(OrderRecord))]
    [InlineData(typeof(Account), typeof(AccountDto))]
    [InlineData(typeof(Account), typeof(RequiredAccountDto))]
    [InlineData(typeof(Product), typeof(ProductDto))]
    public void Supported_maps_use_generated_code(Type source, Type destination)
    {
        CreateMapper(true).IsGeneratedMap(source, destination).Should().BeTrue();
        CreateMapper(false).IsGeneratedMap(source, destination).Should().BeFalse();
    }

    [Theory]
    [InlineData(typeof(Node), typeof(NodeDto))]
    [InlineData(typeof(Gadget), typeof(GadgetDto))]
    [InlineData(typeof(Gadget), typeof(GadgetView))]
    public void Unsupported_maps_fall_back_to_compiled_plans(Type source, Type destination)
    {
        CreateMapper(true).IsGeneratedMap(source, destination).Should().BeFalse();
    }

    [Fact]
    public void Full_order_maps_identically()
    {
        var result = AssertEquivalent<Order, OrderDto>(CreateOrder());

        result.CustomerName.Should().Be("Ada");
        result.CustomerAddressCity.Should().Be("Izmir");
        result.CustomerAddressGeoLat.Should().Be(38.42);
        result.NumberLength.Should().Be(5);
        result.Customer!.Address!.City.Should().Be("Izmir");
        result.Status.Should().Be(TargetStatus.Active);
        result.OtherStatus.Should().Be(RenamedStatus.Closed);
        result.MaybeStatus.Should().Be(TargetStatus.Draft);
        result.NullableLong.Should().Be(123);
        result.NullableNumber.Should().Be(TargetStatus.Closed);
        result.Amount.Should().Be(12.5m);
        result.StatusText.Should().Be(TargetStatus.Closed);
        result.Duration.Should().Be(new TimeSpan(1, 2, 3));
        result.Quantity.Should().Be(42);
        result.Count.Should().Be("3");
        result.Flag.Should().Be(1);
        result.Letter.Should().Be(65);
        result.Level.Should().Be(2);
        result.Lines.Select(l => l.Product).Should().Equal("Pen", "Book");
        result.Numbers.Should().Equal(3L, 1L, 2L);
        result.Scores.Should().BeEquivalentTo([5, 6]);
        result.Totals!["u"].Should().Be(20);
        result.Codes.Should().Equal(1, 2, 3);
        result.Extra!.Single().Product.Should().Be("Extra");
        result.Matrix.Should().HaveCount(2);
        result.Display.Should().Be("Ada/Izmir");
        result.CityUpper.Should().Be("IZMIR");
        result.LineCount.Should().Be(1);
        result.Total.Should().Be(13m);
        result.Formatted.Should().Be("ORD-7#7");
        result.PathValue.Should().Be("ORD-7!");
        result.Secret.Should().BeNull();
        result.Unused.Should().BeNull();
    }

    [Fact]
    public void Sparse_order_maps_identically_with_null_safety()
    {
        var result = AssertEquivalent<Order, OrderDto>(CreateSparseOrder());

        result.CustomerAddressCity.Should().BeNull();
        result.CustomerAddressGeoLat.Should().Be(0);
        result.Display.Should().BeNull();
        result.CityUpper.Should().BeNull();
        result.Amount.Should().Be(0m);
        result.Code.Should().Be(Guid.Empty);
        result.Quantity.Should().Be(0);
        result.StatusText.Should().Be(TargetStatus.Draft);
        result.MaybeStatus.Should().BeNull();
        result.PlainInt.Should().Be(0);
        result.Tags.Should().BeEmpty();
        result.LineArray.Should().BeEmpty();
        result.Totals.Should().BeEmpty();
        result.Codes.Should().BeEmpty();
        result.Extra.Should().BeEmpty();
        result.Formatted.Should().Be("none#8");
    }

    [Fact]
    public void Missing_customer_maps_identically()
    {
        var order = CreateOrder();

        order.Customer = null;
        order.Number = null;

        var result = AssertEquivalent<Order, OrderDto>(order);

        result.Customer.Should().BeNull();
        result.CustomerName.Should().BeNull();
        result.NumberLength.Should().Be(0);
        result.PathValue.Should().Be("!");
    }

    [Fact]
    public void Mapping_into_existing_destination_matches()
    {
        foreach (var generated in new[] { true, false })
        {
            var mapper = CreateMapper(generated);
            var customer = new CustomerDto { Name = "old" };
            var existing = new OrderDto { Secret = "keep", Customer = customer, Unused = "stay" };

            var result = mapper.Map(CreateOrder(), existing);

            result.Should().BeSameAs(existing);
            result.Customer.Should().BeSameAs(customer);
            result.Customer!.Name.Should().Be("Ada");
            result.Secret.Should().Be("keep");
            result.Unused.Should().Be("stay");
        }

        var generatedResult = CreateMapper(true).Map(CreateOrder(), new OrderDto { Secret = "keep", Customer = new CustomerDto() });
        var compiledResult = CreateMapper(false).Map(CreateOrder(), new OrderDto { Secret = "keep", Customer = new CustomerDto() });

        generatedResult.Should().BeEquivalentTo(compiledResult, options => options.WithStrictOrdering().RespectingRuntimeTypes());
    }

    [Fact]
    public void Constructor_and_record_destinations_map_identically()
    {
        var summary = AssertEquivalent<Order, OrderSummary>(CreateOrder());
        var record = AssertEquivalent<Order, OrderRecord>(CreateOrder());

        summary.Total.Should().Be(13m);
        summary.Number.Should().Be("ORD-7");
        record.Should().Be(new OrderRecord(7, "ORD-7", TargetStatus.Active));
    }

    [Fact]
    public void Non_public_setters_constructors_and_required_members_map_identically()
    {
        var account = new Account { Id = 3, Name = "Main", Code = "M" };

        var dto = AssertEquivalent<Account, AccountDto>(account);
        var required = AssertEquivalent<Account, RequiredAccountDto>(account);

        dto.Id.Should().Be(3);
        dto.Name.Should().Be("Main");
        required.Name.Should().Be("Main");
    }

    [Fact]
    public void Map_from_convention_maps_identically()
    {
        var result = AssertEquivalent<Product, ProductDto>(new Product { Id = 1, Name = "Lamp", Price = 9.9m, Status = SourceStatus.Closed });

        result.Status.Should().Be(TargetStatus.Closed);
        result.Name.Should().Be("Lamp");
        result.Price.Should().Be(0);
    }

    [Fact]
    public void Unsupported_maps_still_map_identically()
    {
        var root = new Node { Name = "root" };

        root.Children.Add(new Node { Name = "child", Parent = root });

        var node = AssertEquivalent<Node, NodeDto>(root);

        node.Children.Single().Parent.Should().BeSameAs(node);
        AssertEquivalent<Gadget, GadgetDto>(new Gadget { Id = 0, Name = "x" }).Name.Should().BeNull();
        AssertEquivalent<Gadget, GadgetView>(new Gadget { Id = 1, Name = "x" }).Name.Should().Be("x?");
    }

    [Fact]
    public void Null_source_and_runtime_typed_maps_match()
    {
        CreateMapper(true).Map<Order?, OrderDto?>(null).Should().BeNull();
        CreateMapper(false).Map<Order?, OrderDto?>(null).Should().BeNull();

        var generated = CreateMapper(true).Map<OrderDto>(CreateOrder());
        var compiled = CreateMapper(false).Map<OrderDto>(CreateOrder());

        generated.Should().BeEquivalentTo(compiled, options => options.WithStrictOrdering().RespectingRuntimeTypes());
    }
}