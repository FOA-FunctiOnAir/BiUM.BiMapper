using FluentAssertions;
using System.Linq.Expressions;
using Xunit;

namespace BiUM.BiMapper.Tests;

public class OptimizationTests
{
    public class Parent
    {
        public Child? Child { get; set; }

        public string Name { get; set; } = string.Empty;
    }

    public class Child
    {
        public Grandchild? Grandchild { get; set; }
    }

    public class Grandchild
    {
        public string? Label { get; set; }
    }

    public class DerivedParent : Parent
    {
    }

    public class ParentDto
    {
        public string? Label { get; set; }

        public int LabelLength { get; set; }

        public string? Upper { get; set; }

        public string? Name { get; set; }

        public string? Stamp { get; set; }
    }

    public enum SourceKind
    {
        First = 1,
        Second = 2
    }

    public enum DestinationKind
    {
        First = 1,
        Second = 2,
        Third = 3
    }

    public class KindSource
    {
        public SourceKind Kind { get; set; }
    }

    public class KindDto
    {
        public DestinationKind Kind { get; set; }
    }

    private sealed class ParentProfile : Profile
    {
        public ParentProfile()
        {
            CreateMap<Parent, ParentDto>()
                .ForMember(d => d.Label, o => o.MapFrom(s => s.Child!.Grandchild!.Label))
                .ForMember(d => d.LabelLength, o => o.MapFrom(s => s.Child!.Grandchild!.Label!.Length))
                .ForMember(d => d.Upper, o => o.MapFrom(s => s.Child!.Grandchild!.Label!.ToUpperInvariant()));

            CreateMap<KindSource, KindDto>();
        }
    }

    private static IMapper CreateMapper(Action<MapperConfigurationOptions>? configure = null)
    {
        return new MapperConfiguration(o =>
        {
            o.AddProfile(new ParentProfile());
            configure?.Invoke(o);
        }).CreateMapper();
    }

    [Fact]
    public void MapFrom_chains_are_null_safe_without_throwing()
    {
        var mapper = CreateMapper();

        mapper.Map<ParentDto>(new Parent { Name = "warmup" });

        var exceptions = 0;

        void Handler(object? sender, System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs e) => exceptions++;

        AppDomain.CurrentDomain.FirstChanceException += Handler;

        ParentDto result;

        try
        {
            result = mapper.Map<ParentDto>(new Parent { Name = "p", Child = new Child() });
        }
        finally
        {
            AppDomain.CurrentDomain.FirstChanceException -= Handler;
        }

        exceptions.Should().Be(0);
        result.Label.Should().BeNull();
        result.LabelLength.Should().Be(0);
        result.Upper.Should().BeNull();
        result.Name.Should().Be("p");
    }

    [Fact]
    public void MapFrom_chains_map_values_when_present()
    {
        var mapper = CreateMapper();

        var result = mapper.Map<ParentDto>(new Parent { Child = new Child { Grandchild = new Grandchild { Label = "abc" } } });

        result.Label.Should().Be("abc");
        result.LabelLength.Should().Be(3);
        result.Upper.Should().Be("ABC");
    }

    [Fact]
    public void Untyped_map_handles_several_runtime_source_types()
    {
        var mapper = CreateMapper();

        for (var i = 0; i < 3; i++)
        {
            mapper.Map<ParentDto>(new Parent { Name = "base" }).Name.Should().Be("base");
            mapper.Map<ParentDto>(new DerivedParent { Name = "derived" }).Name.Should().Be("derived");
        }
    }

    [Fact]
    public void Inline_after_map_expressions_run_for_configured_maps()
    {
        var mapper = CreateMapper(o => o.ForAllMaps((source, destination) =>
        {
            if (destination != typeof(ParentDto))
            {
                return null;
            }

            var s = Expression.Parameter(typeof(Parent), "s");
            var d = Expression.Parameter(typeof(ParentDto), "d");

            var body = Expression.Assign(
                Expression.Property(d, nameof(ParentDto.Stamp)),
                Expression.Call(
                    typeof(string).GetMethod(nameof(string.Concat), [typeof(string), typeof(string)])!,
                    Expression.Constant("stamped:"),
                    Expression.Property(s, nameof(Parent.Name))));

            return Expression.Lambda(body, s, d);
        }));

        mapper.Map<ParentDto>(new Parent { Name = "x" }).Stamp.Should().Be("stamped:x");
        mapper.Map<Parent, ParentDto>(new Parent { Name = "y" }).Stamp.Should().Be("stamped:y");
    }

    [Fact]
    public void Enum_with_same_names_and_values_maps_directly()
    {
        var mapper = CreateMapper();

        mapper.Map<KindDto>(new KindSource { Kind = SourceKind.Second }).Kind.Should().Be(DestinationKind.Second);
    }

    [Fact]
    public void Warmup_compiles_all_configured_maps_and_projections()
    {
        var mapper = CreateMapper();

        var failures = mapper.Warmup();

        failures.Should().BeEmpty();
    }
}