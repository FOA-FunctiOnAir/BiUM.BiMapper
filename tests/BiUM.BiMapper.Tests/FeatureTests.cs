using FluentAssertions;
using System.Data;
using System.Dynamic;
using System.Linq.Expressions;
using Xunit;

namespace BiUM.BiMapper.Tests;

public class FeatureTests
{
    public class Money
    {
        public decimal Amount { get; set; }

        public string Currency { get; set; } = string.Empty;
    }

    public class Person
    {
        public int Id { get; set; }

        public string Name { get; set; } = string.Empty;

        public string? Nickname { get; set; }

        public int Age { get; set; }

        public Address? Address { get; set; }

        public List<string> Tags { get; set; } = [];
    }

    public class Address
    {
        public string City { get; set; } = string.Empty;

        public string Street { get; set; } = string.Empty;
    }

    public class PersonDto
    {
        public int Id { get; set; }

        public string? Name { get; set; }

        public string? Nickname { get; set; }

        public int Age { get; set; }

        public string? AddressCity { get; set; }

        public string? Display { get; set; }

        public List<string>? Tags { get; set; }
    }

    public record PersonRecord(int Id, string Title);

    private static IMapper Mapper(Action<MapperConfigurationOptions> configure)
    {
        return new MapperConfiguration(configure).CreateMapper();
    }

    private static Person CreatePerson() => new()
    {
        Id = 1,
        Name = " Ada ",
        Age = 36,
        Address = new Address { City = "London", Street = "Main" },
        Tags = ["a", "b"]
    };

    [Fact]
    public void ConvertUsing_expression_replaces_the_whole_map()
    {
        var mapper = Mapper(o => o.CreateMap<Money, string>().ConvertUsing(m => m.Amount + " " + m.Currency));

        mapper.Map<Money, string>(new Money { Amount = 5, Currency = "TRY" }).Should().Be("5 TRY");
    }

    private sealed class MoneyConverter : ITypeConverter<Money, string>
    {
        public string Convert(Money source, string destination, ResolutionContext context) => $"{source.Currency}:{source.Amount}";
    }

    [Fact]
    public void ConvertUsing_type_converter_is_resolved_from_context()
    {
        var mapper = Mapper(o => o.CreateMap<Money, string>().ConvertUsing<MoneyConverter>());

        mapper.Map<Money, string>(new Money { Amount = 7, Currency = "USD" }).Should().Be("USD:7");
    }

    [Fact]
    public void ConstructUsing_and_ForCtorParam_control_creation()
    {
        var mapper = Mapper(o =>
        {
            o.CreateMap<Person, PersonDto>().ConstructUsing(p => new PersonDto { Display = "built:" + p.Id });
            o.CreateMap<Person, PersonRecord>().ForCtorParam("Title", c => c.MapFrom(p => p.Name.Trim().ToUpperInvariant()));
        });

        mapper.Map<PersonDto>(CreatePerson()).Display.Should().Be("built:1");
        mapper.Map<PersonRecord>(CreatePerson()).Should().Be(new PersonRecord(1, "ADA"));
    }

    [Fact]
    public void Condition_PreCondition_and_NullSubstitute_are_applied()
    {
        var mapper = Mapper(o => o.CreateMap<Person, PersonDto>()
            .ForMember(d => d.Age, m => m.Condition(p => p.Age >= 18))
            .ForMember(d => d.Name, m => m.PreCondition(p => p.Id > 0))
            .ForMember(d => d.Nickname, m => m.NullSubstitute("none")));

        var adult = mapper.Map<PersonDto>(CreatePerson());
        var child = mapper.Map<PersonDto>(new Person { Id = 0, Name = "x", Age = 5 });

        adult.Age.Should().Be(36);
        adult.Nickname.Should().Be("none");
        child.Age.Should().Be(0);
        child.Name.Should().BeNull();
    }

    [Fact]
    public void BeforeMap_ForAllMembers_and_ForAllOtherMembers_are_applied()
    {
        var mapper = Mapper(o => o.CreateMap<Person, PersonDto>()
            .ForMember(d => d.Name, m => m.MapFrom(p => p.Name))
            .ForAllOtherMembers(m => m.Ignore())
            .BeforeMap((_, d) => d.Display = "before"));

        var dto = mapper.Map<PersonDto>(CreatePerson());

        dto.Name.Should().Be(" Ada ");
        dto.Id.Should().Be(0);
        dto.AddressCity.Should().BeNull();
        dto.Display.Should().Be("before");

        var conditional = Mapper(o => o.CreateMap<Person, PersonDto>().ForAllMembers(m => m.Condition(p => p.Id > 10)));

        conditional.Map<PersonDto>(CreatePerson()).Name.Should().BeNull();
    }

    private sealed class DisplayResolver : IValueResolver<Person, PersonDto, string?>
    {
        public string? Resolve(Person source, PersonDto destination, string? destinationMember, ResolutionContext context)
            => $"{source.Name.Trim()}#{(context.Items.TryGetValue("suffix", out var suffix) ? suffix : null)}";
    }

    private sealed class LengthResolver : IMemberValueResolver<Person, PersonDto, string, int>
    {
        public int Resolve(Person source, PersonDto destination, string sourceMember, int destinationMember, ResolutionContext context) => sourceMember.Length;
    }

    private sealed class UpperConverter : IValueConverter<string, string?>
    {
        public string? Convert(string sourceMember, ResolutionContext context) => sourceMember.ToUpperInvariant();
    }

    [Fact]
    public void Value_resolvers_converters_and_items_work()
    {
        var mapper = Mapper(o => o.CreateMap<Person, PersonDto>()
            .ForMember(d => d.Display, m => m.MapFrom<DisplayResolver>())
            .ForMember(d => d.Age, m => m.MapFrom<LengthResolver, string>(p => p.Name))
            .ForMember(d => d.Nickname, m => m.ConvertUsing<UpperConverter, string>(p => p.Name))
            .ForMember(d => d.Id, m => m.MapFrom((p, _, _, context) => p.Id * (context.Items.TryGetValue("factor", out var factor) ? (int)factor! : 1))));

        var withItems = mapper.Map<PersonDto>(CreatePerson(), opt =>
        {
            opt.Items["suffix"] = "x";
            opt.Items["factor"] = 10;
        });

        withItems.Display.Should().Be("Ada#x");
        withItems.Age.Should().Be(5);
        withItems.Nickname.Should().Be(" ADA ");
        withItems.Id.Should().Be(10);

        mapper.Map<PersonDto>(CreatePerson()).Id.Should().Be(1);
    }

    [Fact]
    public void Service_factory_creates_resolvers()
    {
        var created = 0;

        var mapper = new MapperConfiguration(o => o.CreateMap<Person, PersonDto>().ForMember(d => d.Display, m => m.MapFrom<DisplayResolver>()))
            .CreateMapper(type =>
            {
                created++;

                return Activator.CreateInstance(type);
            });

        mapper.Map<PersonDto>(CreatePerson());

        created.Should().Be(1);
    }

    [Fact]
    public void Map_options_run_before_and_after_map()
    {
        var mapper = Mapper(o => o.CreateMap<Person, PersonDto>());
        var destination = new PersonDto();
        var calls = new List<string>();

        mapper.Map(CreatePerson(), destination, opt =>
        {
            opt.BeforeMap((_, _) => calls.Add("before"));
            opt.AfterMap((_, _) => calls.Add("after"));
        });

        calls.Should().Equal("before", "after");
    }

    public class Holder
    {
        public List<string> Items { get; set; } = [];
    }

    [Fact]
    public void UseDestinationValue_keeps_existing_collection_instance()
    {
        var mapper = Mapper(o => o.CreateMap<Holder, Holder>().ForMember(d => d.Items, m => m.UseDestinationValue()));
        var destination = new Holder();
        var existing = destination.Items;

        mapper.Map(new Holder { Items = ["x", "y"] }, destination);

        destination.Items.Should().BeSameAs(existing).And.Equal("x", "y");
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

    [Fact]
    public void Cyclic_graphs_preserve_references_automatically()
    {
        var mapper = Mapper(o => o.CreateMap<Node, NodeDto>());
        var root = new Node { Name = "root" };
        var child = new Node { Name = "child", Parent = root };

        root.Children.Add(child);

        var dto = mapper.Map<NodeDto>(root);

        dto.Children.Should().ContainSingle();
        dto.Children[0].Parent.Should().BeSameAs(dto);
    }

    [Fact]
    public void MaxDepth_stops_deep_graphs()
    {
        var mapper = Mapper(o => o.CreateMap<Node, NodeDto>().PreserveReferences(false).MaxDepth(2));
        var level3 = new Node { Name = "3" };
        var level2 = new Node { Name = "2", Children = [level3] };
        var level1 = new Node { Name = "1", Children = [level2] };

        var dto = mapper.Map<NodeDto>(level1);

        dto.Children[0].Name.Should().Be("2");
        dto.Children[0].Children.Should().ContainSingle().Which.Should().BeNull();
    }

    public class SnakeSource
    {
        public string first_name { get; set; } = string.Empty;

        public string SrcCity { get; set; } = string.Empty;

        public string Straße { get; set; } = string.Empty;
    }

    public class CamelDestination
    {
        public string? FirstName { get; set; }

        public string? City { get; set; }

        public string? Strasse { get; set; }
    }

    [Fact]
    public void Naming_conventions_prefixes_and_replacements_match_members()
    {
        var mapper = Mapper(o =>
        {
            o.SourceMemberNamingConvention = LowerUnderscoreNamingConvention.Instance;
            o.RecognizePrefixes("Src");
            o.ReplaceMemberName("ß", "ss");
            o.CreateMap<SnakeSource, CamelDestination>();
        });

        var result = mapper.Map<CamelDestination>(new SnakeSource { first_name = "Ada", SrcCity = "Paris", Straße = "Main" });

        result.FirstName.Should().Be("Ada");
        result.City.Should().Be("Paris");
        result.Strasse.Should().Be("Main");
    }

    public class Wrapper
    {
        public int Id { get; set; }

        public Address Inner { get; set; } = new();
    }

    public class FlatAddressDto
    {
        public int Id { get; set; }

        public string? City { get; set; }

        public string? Street { get; set; }
    }

    [Fact]
    public void IncludeMembers_flattens_child_objects()
    {
        var mapper = Mapper(o => o.CreateMap<Wrapper, FlatAddressDto>().IncludeMembers(w => w.Inner));

        var result = mapper.Map<FlatAddressDto>(new Wrapper { Id = 3, Inner = new Address { City = "Rome", Street = "Via" } });

        result.Should().BeEquivalentTo(new FlatAddressDto { Id = 3, City = "Rome", Street = "Via" });
    }

    public class Page<T>
    {
        public List<T> Items { get; set; } = [];

        public int Total { get; set; }
    }

    public class PageDto<T>
    {
        public List<T> Items { get; set; } = [];

        public int Total { get; set; }
    }

    [Fact]
    public void Open_generic_maps_are_closed_on_demand()
    {
        var mapper = Mapper(o =>
        {
            o.CreateMap(typeof(Page<>), typeof(PageDto<>));
            o.CreateMap<Person, PersonDto>();
        });

        var result = mapper.Map<PageDto<PersonDto>>(new Page<Person> { Items = [CreatePerson()], Total = 1 });

        result.Total.Should().Be(1);
        result.Items.Should().ContainSingle().Which.AddressCity.Should().Be("London");
    }

    [Fact]
    public void ExplicitExpansion_members_are_projected_only_when_requested()
    {
        var mapper = Mapper(o => o.CreateMap<Person, PersonDto>().ForMember(d => d.AddressCity, m => m.ExplicitExpansion()));
        var query = new List<Person> { CreatePerson() }.AsQueryable();

        mapper.ProjectTo<PersonDto>(query).Single().AddressCity.Should().BeNull();
        mapper.ProjectTo<PersonDto>(query, null, d => d.AddressCity).Single().AddressCity.Should().Be("London");
    }

    [Fact]
    public void Value_transformers_apply_globally_and_per_map()
    {
        var mapper = Mapper(o =>
        {
            o.AddTransform<string?>(s => s == null ? null : s.Trim());
            o.CreateMap<Person, PersonDto>().AddTransform<int>(i => i * 2);
        });

        var result = mapper.Map<PersonDto>(CreatePerson());

        result.Name.Should().Be("Ada");
        result.Age.Should().Be(72);
    }

    public class Customer
    {
        public string Name { get; set; } = string.Empty;
    }

    public class Order
    {
        public int Id { get; set; }

        public Customer? Customer { get; set; }
    }

    public class OrderDto
    {
        public int Id { get; set; }

        public string? CustomerName { get; set; }

        public string? Buyer { get; set; }
    }

    [Fact]
    public void ReverseMap_unflattens_members_and_MapFrom_paths()
    {
        var conventionMapper = Mapper(o => o.CreateMap<Order, OrderDto>().ReverseMap());

        var pathMapper = Mapper(o => o.CreateMap<Order, OrderDto>()
            .ForMember(d => d.Buyer, m => m.MapFrom(s => s.Customer!.Name))
            .ReverseMap());

        var fromFlattened = conventionMapper.Map<Order>(new OrderDto { Id = 4, CustomerName = "Acme" });
        var fromPath = pathMapper.Map<Order>(new OrderDto { Id = 5, Buyer = "Beta" });

        fromFlattened.Id.Should().Be(4);
        fromFlattened.Customer!.Name.Should().Be("Acme");
        fromPath.Customer!.Name.Should().Be("Beta");
    }

    [Fact]
    public void ForPath_creates_intermediate_objects()
    {
        var mapper = Mapper(o => o.CreateMap<OrderDto, Order>().ForPath(d => d.Customer!.Name, m => m.MapFrom(s => s.Buyer)));

        mapper.Map<Order>(new OrderDto { Buyer = "Gamma" }).Customer!.Name.Should().Be("Gamma");
    }

    public class Animal
    {
        public string Name { get; set; } = string.Empty;
    }

    public class Dog : Animal
    {
        public bool Barks { get; set; }
    }

    public class AnimalDto
    {
        public string? Name { get; set; }

        public string? Kind { get; set; }
    }

    public class DogDto : AnimalDto
    {
        public bool Barks { get; set; }
    }

    [Fact]
    public void Include_and_IncludeBase_map_derived_types_polymorphically()
    {
        var mapper = Mapper(o =>
        {
            o.CreateMap<Animal, AnimalDto>().ForMember(d => d.Kind, m => m.MapFrom(a => "animal")).Include<Dog, DogDto>();
            o.CreateMap<Dog, DogDto>();
        });

        Animal animal = new Dog { Name = "Rex", Barks = true };

        var result = mapper.Map<Animal, AnimalDto>(animal);

        result.Should().BeOfType<DogDto>();
        ((DogDto)result).Barks.Should().BeTrue();
        result.Kind.Should().Be("animal");

        var projected = mapper.ProjectTo<AnimalDto>(new List<Animal> { animal, new Animal { Name = "Cat" } }.AsQueryable()).ToList();

        projected[0].Should().BeOfType<DogDto>();
        projected[1].Should().BeOfType<AnimalDto>();

        var viaBase = Mapper(o =>
        {
            o.CreateMap<Animal, AnimalDto>().ForMember(d => d.Kind, m => m.MapFrom(a => "base"));
            o.CreateMap<Dog, DogDto>().IncludeBase<Animal, AnimalDto>();
        });

        viaBase.Map<Animal, AnimalDto>(animal).Should().BeOfType<DogDto>().Which.Kind.Should().Be("base");

        var allDerived = Mapper(o =>
        {
            o.CreateMap<Animal, AnimalDto>().IncludeAllDerived();
            o.CreateMap<Dog, DogDto>();
        });

        allDerived.Map<Animal, AnimalDto>(animal).Should().BeOfType<DogDto>();
    }

    [Fact]
    public void Null_handling_options_are_honoured()
    {
        var nullCollections = Mapper(o =>
        {
            o.AllowNullCollections = true;
            o.CreateMap<Person, PersonDto>();
        });

        nullCollections.Map<PersonDto>(new Person { Tags = null! }).Tags.Should().BeNull();

        var emptyObjects = Mapper(o =>
        {
            o.AllowNullDestinationValues = false;
            o.CreateMap<Order, Order>();
            o.CreateMap<Customer, Customer>();
        });

        emptyObjects.Map<Order>(new Order { Customer = null }).Customer.Should().NotBeNull();
    }

    [Fact]
    public void ShouldMapProperty_and_global_ignores_filter_members()
    {
        var mapper = Mapper(o =>
        {
            o.ShouldMapProperty = p => p.Name != nameof(PersonDto.Age);
            o.AddGlobalIgnore("Nick");
            o.CreateMap<Person, PersonDto>();
        });

        var result = mapper.Map<PersonDto>(new Person { Name = "a", Nickname = "n", Age = 3 });

        result.Name.Should().Be("a");
        result.Age.Should().Be(0);
        result.Nickname.Should().BeNull();
    }

    [Fact]
    public void MapExpression_translates_destination_predicates_to_source()
    {
        var mapper = Mapper(o => o.CreateMap<Person, PersonDto>());
        Expression<Func<PersonDto, bool>> predicate = d => d.AddressCity == "London" && d.Age > 30;

        var translated = mapper.MapExpression<Person, PersonDto, bool>(predicate);
        var people = new List<Person> { CreatePerson(), new Person { Age = 50, Address = new Address { City = "Paris" } } };

        people.AsQueryable().Where(translated).Should().ContainSingle().Which.Id.Should().Be(1);
    }

    [Fact]
    public void DataReader_rows_are_mapped_by_column_name()
    {
        var table = new DataTable();

        table.Columns.Add("id", typeof(int));
        table.Columns.Add("name", typeof(string));
        table.Columns.Add("age", typeof(long));
        table.Rows.Add(1, "Ada", 36L);
        table.Rows.Add(2, DBNull.Value, 40L);

        var mapper = Mapper(_ => { });

        var people = mapper.MapDataReader<PersonDto>(table.CreateDataReader()).ToList();

        people.Should().HaveCount(2);
        people[0].Name.Should().Be("Ada");
        people[0].Age.Should().Be(36);
        people[1].Name.Should().BeNull();
    }

    [Fact]
    public void Dictionaries_and_dynamic_objects_map_both_ways()
    {
        var mapper = Mapper(_ => { });

        var fromDictionary = mapper.Map<IDictionary<string, object?>, PersonDto>(new Dictionary<string, object?> { ["name"] = "Ada", ["Age"] = "36" });

        fromDictionary.Name.Should().Be("Ada");
        fromDictionary.Age.Should().Be(36);

        var toDictionary = mapper.Map<Address, Dictionary<string, object?>>(new Address { City = "Oslo", Street = "S" });

        toDictionary["City"].Should().Be("Oslo");

        dynamic expando = mapper.Map<Address, ExpandoObject>(new Address { City = "Bern" });

        ((string)expando.City).Should().Be("Bern");
    }

    public class AuditedDto
    {
        public string? Name { get; set; }

        [IgnoreMap]
        public int Age { get; set; }

        [IgnoreMap]
        public string? FilledLater { get; set; }
    }

    [Fact]
    public void IgnoreMap_members_are_not_mapped_and_not_validated()
    {
        var configuration = new MapperConfiguration(o => o.CreateMap<Person, AuditedDto>());

        configuration.Invoking(c => c.AssertConfigurationIsValid()).Should().NotThrow();

        var result = configuration.CreateMapper().Map<AuditedDto>(CreatePerson());

        result.Name.Should().Be(" Ada ");
        result.Age.Should().Be(0);
        mapperProjection(configuration).Age.Should().Be(0);

        static AuditedDto mapperProjection(MapperConfiguration configuration) =>
            configuration.CreateMapper().ProjectTo<AuditedDto>(new List<Person> { CreatePerson() }.AsQueryable()).Single();
    }

    [Fact]
    public void Validation_respects_member_list_options()
    {
        new MapperConfiguration(o => o.CreateMap<Person, PersonDto>(MemberList.None)).Invoking(c => c.AssertConfigurationIsValid()).Should().NotThrow();

        var sourceList = new MapperConfiguration(o => o.CreateMap<Person, Customer>(MemberList.Source));

        sourceList.Invoking(c => c.AssertConfigurationIsValid()).Should().Throw<BiMapperConfigurationException>()
            .Which.Errors.Should().Contain(e => e.EndsWith("'Age'"));

        new MapperConfiguration(o => o.CreateMap<Person, PersonDto>().ForMember(d => d.Display, m => m.Ignore()))
            .Invoking(c => c.AssertConfigurationIsValid()).Should().NotThrow();
    }
}