using FluentAssertions;
using Xunit;

namespace BiUM.BiMapper.Generators.Tests;

public class GeneratorTests
{
    private const string Models = """
        using System;
        using System.Collections.Generic;
        using System.Collections.ObjectModel;

        namespace Sample;

        public enum Kind { One = 1, Two = 2 }

        public enum OtherKind { Two = 2, One = 1, Three = 3 }

        public enum ShiftedKind { One = 10, Two = 20 }

        public class Child
        {
            public string? Label { get; set; }

            public int Size { get; set; }
        }

        public class ChildDto
        {
            public string? Label { get; set; }

            public long Size { get; set; }
        }

        public class Source
        {
            public int Id { get; set; }

            public string? Name { get; set; }

            public string? Number { get; set; }

            public Kind Kind { get; set; }

            public Kind Shifted { get; set; }

            public Kind? MaybeKind { get; set; }

            public int? Optional { get; set; }

            public decimal Price { get; set; }

            public string? When { get; set; }

            public Guid Reference { get; set; }

            public DateTime Created { get; set; }

            public bool Active { get; set; }

            public Child? Child { get; set; }

            public List<Child>? Children { get; set; }

            public Child[] ChildArray { get; set; } = [];

            public List<string?> Notes { get; set; } = [];

            public Dictionary<string, Child>? ChildMap { get; set; }

            public IEnumerable<int>? Values { get; set; }

            public HashSet<string>? Set { get; set; }

            public List<int> Codes { get; set; } = [];

            public Child? Same { get; set; }
        }

        public class Destination
        {
            public int Id { get; set; }

            public string? Name { get; set; }

            public int Number { get; set; }

            public OtherKind Kind { get; set; }

            public ShiftedKind Shifted { get; set; }

            public OtherKind? MaybeKind { get; set; }

            public long Optional { get; set; }

            public double Price { get; set; }

            public DateTime? When { get; set; }

            public string? Reference { get; set; }

            public DateTimeOffset Created { get; set; }

            public string? Active { get; set; }

            public string? ChildLabel { get; set; }

            public ChildDto? Child { get; set; }

            public IReadOnlyCollection<ChildDto>? Children { get; set; }

            public ChildDto[]? ChildArray { get; set; }

            public List<string> Notes { get; set; } = [];

            public IDictionary<string, ChildDto>? ChildMap { get; set; }

            public ISet<long>? Values { get; set; }

            public HashSet<string>? Set { get; set; }

            public Collection<long>? Codes { get; set; }

            public Child? Same { get; set; }

            public string? Computed { get; set; }

            public string? Skipped { get; set; }

            public string Required { get; init; } = string.Empty;
        }

        public sealed class Immutable
        {
            public Immutable(int id, string name)
            {
                Id = id;
                Name = name;
            }

            public int Id { get; }

            public string Name { get; }
        }
        """;

    private const string Profile = """
        using BiUM.BiMapper;
        using System.Linq;

        namespace Sample;

        public sealed class SampleProfile : Profile
        {
            public SampleProfile()
            {
                CreateMap<Child, ChildDto>();

                CreateMap<Source, Destination>()
                    .ForMember(d => d.Computed, o => o.MapFrom(s => s.Child!.Label!.Trim() + s.Children!.Count()))
                    .ForMember(d => d.Skipped, o => o.Ignore())
                    .ForMember(d => d.Required, o => o.MapFrom(s => s.Name ?? "x"));

                CreateMap<Source, Immutable>()
                    .ForMember(d => d.Name, o => o.MapFrom(s => s.Name + "!"));
            }
        }
        """;

    [Fact]
    public void Generated_source_compiles_without_diagnostics()
    {
        var result = CompilationFactory.RunGenerator(Models, Profile);

        result.GeneratorDiagnostics.Should().BeEmpty();
        result.Input.GetDiagnostics().Where(d => d.Severity >= Microsoft.CodeAnalysis.DiagnosticSeverity.Warning).Should().BeEmpty();
        result.OutputDiagnostics.Should().BeEmpty();
        result.Generated.Should().NotBeNull();
        result.Generated.Should().Contain("Register<global::Sample.Child, global::Sample.ChildDto>(\"v1|\"");
        result.Generated.Should().Contain("Register<global::Sample.Source, global::Sample.Destination>(\"v1|Computed:M;Required:M;Skipped:I\"");
        result.Generated.Should().Contain("Register<global::Sample.Source, global::Sample.Immutable>(\"v1|Name:M\"");
        result.Generated.Should().Contain("[global::System.Runtime.CompilerServices.ModuleInitializer]");
        result.Generated.Should().Contain("EnumByName<global::Sample.Kind, global::Sample.ShiftedKind>");
        result.Generated.Should().Contain("UnsafeAccessorKind.Method, Name = \"set_Required\"");
    }

    [Fact]
    public void Unsupported_maps_are_skipped()
    {
        const string source = """
            using BiUM.BiMapper;
            using System;
            using System.Collections.Generic;
            using System.Linq.Expressions;

            namespace Sample;

            public class A
            {
                public int Id { get; set; }

                public string? Name { get; set; }
            }

            public class B
            {
                public int Id { get; set; }

                public string? Name { get; set; }
            }

            public class C
            {
                public int Id { get; set; }

                public string? Name { get; set; }
            }

            public class D
            {
                public int Id { get; set; }

                public string? Name { get; set; }
            }

            public class E
            {
                public int Id { get; set; }

                public string? Name { get; set; }
            }

            public class F
            {
                public int Id { get; set; }

                public string? Name { get; set; }
            }

            public class Tree
            {
                public Tree? Parent { get; set; }

                public List<Tree> Children { get; set; } = [];
            }

            public class TreeDto
            {
                public TreeDto? Parent { get; set; }

                public List<TreeDto> Children { get; set; } = [];
            }

            public abstract class Base
            {
                public int Id { get; set; }
            }

            public class Holder
            {
                private class Hidden
                {
                    public int Id { get; set; }
                }

                public static void Configure(Profile profile)
                {
                    profile.CreateMap<A, Hidden>();
                }
            }

            public sealed class SkippedProfile : Profile
            {
                private readonly string _suffix = "!";

                public SkippedProfile()
                {
                    CreateMap<A, B>().ForMember(d => d.Name, o => o.Condition(s => s.Id > 0));
                    CreateMap<A, C>().ForMember(d => d.Name, o => o.MapFrom(Source()));
                    CreateMap<A, D>().ForMember(d => d.Name, o => o.MapFrom(s => s.Name + _suffix));
                    CreateMap<A, E>();
                    CreateMap<A, E>();
                    CreateMap<A, F>().ReverseMap().ForMember(d => d.Name, o => o.Ignore());
                    CreateMap<Tree, TreeDto>();
                    CreateMap<A, Base>();
                    CreateMap<B, C>().ConvertUsing(s => new C { Id = s.Id });
                    CreateMap<B, D>().AfterMap((s, d) => d.Id = 1);

                    var local = "?";

                    CreateMap<B, E>().ForMember(d => d.Name, o => o.MapFrom(s => s.Name + local));

                    var expression = CreateMap<B, F>();

                    expression.ForMember(d => d.Name, o => o.Ignore());
                }

                private static Expression<Func<A, string?>> Source()
                {
                    return s => s.Name;
                }
            }

            public sealed class SupportedProfile : Profile
            {
                public SupportedProfile()
                {
                    CreateMap<C, D>().ReverseMap();
                }
            }
            """;

        var result = CompilationFactory.RunGenerator(source);

        result.OutputDiagnostics.Should().BeEmpty();
        result.Generated.Should().NotBeNull();
        result.Generated.Should().Contain("Register<global::Sample.C, global::Sample.D>");

        foreach (var pair in new[] { "A, global::Sample.B", "A, global::Sample.C", "A, global::Sample.D", "A, global::Sample.E", "A, global::Sample.F", "F, global::Sample.A", "D, global::Sample.C", "Tree, global::Sample.TreeDto", "A, global::Sample.Base", "B, global::Sample.C", "B, global::Sample.D", "B, global::Sample.E", "B, global::Sample.F" })
        {
            result.Generated.Should().NotContain("Register<global::Sample." + pair + ">");
        }

        result.Generated.Should().NotContain("Hidden");
    }

    [Fact]
    public void Map_from_convention_and_foreign_profiles_are_recognized()
    {
        const string source = """
            using System;
            using System.Linq.Expressions;

            namespace Other.Mapping
            {
                public interface IMapFrom<T>
                {
                    void Mapping(Profile profile)
                    {
                        profile.CreateMap(typeof(T), GetType());
                    }
                }

                public interface IMapExpression<TSource, TDestination>
                {
                    IMapExpression<TSource, TDestination> ForMember<TMember>(Expression<Func<TDestination, TMember>> member, Action<IOptions<TSource>> options);
                }

                public interface IOptions<TSource>
                {
                    void MapFrom<TValue>(Expression<Func<TSource, TValue>> source);

                    void Ignore();
                }

                public class Profile
                {
                    public void CreateMap(Type source, Type destination)
                    {
                    }

                    public IMapExpression<TSource, TDestination> CreateMap<TSource, TDestination>()
                    {
                        throw new NotSupportedException();
                    }
                }
            }

            namespace Sample
            {
                using Other.Mapping;

                public class Item
                {
                    public int Id { get; set; }

                    public string Title { get; set; } = string.Empty;
                }

                public class ItemDto : IMapFrom<Item>
                {
                    public int Id { get; set; }

                    public string? Title { get; set; }
                }

                public class CustomItemDto : IMapFrom<Item>
                {
                    public int Id { get; set; }

                    public void Mapping(Profile profile)
                    {
                        profile.CreateMap(typeof(Item), typeof(CustomItemDto));
                    }
                }

                public class ItemView
                {
                    public int Id { get; set; }

                    public string? Caption { get; set; }
                }

                public sealed class ItemProfile : Profile
                {
                    public ItemProfile()
                    {
                        CreateMap<Item, ItemView>().ForMember(d => d.Caption, o => o.MapFrom(s => s.Title.ToUpper()));
                    }
                }
            }
            """;

        var result = CompilationFactory.RunGenerator(source);

        result.OutputDiagnostics.Should().BeEmpty();
        result.Generated.Should().Contain("Register<global::Sample.Item, global::Sample.ItemDto>(\"v1|\"");
        result.Generated.Should().Contain("Register<global::Sample.Item, global::Sample.ItemView>(\"v1|Caption:M\"");
        result.Generated.Should().NotContain("CustomItemDto>");
    }

    [Fact]
    public void Map_from_lambdas_are_translated_with_qualified_names()
    {
        const string source = """
            using BiUM.BiMapper;
            using System.Linq;
            using Text = System.Text;
            using static System.Math;

            namespace Sample;

            public enum Level { Low, High }

            public class Part
            {
                public int Value { get; set; }
            }

            public class Box
            {
                public int Width { get; set; }

                public int Height { get; set; }

                public Part[] Parts { get; set; } = [];

                public string? Label { get; set; }
            }

            public class Holder
            {
                public int Value { get; set; }
            }

            public class BoxDto
            {
                public int Largest { get; set; }

                public Level Level { get; set; }

                public string? Builder { get; set; }

                public Holder? Holder { get; set; }

                public string? Label { get; set; }

                public int PartCount { get; set; }

                public string? Name { get; set; }
            }

            public sealed class BoxProfile : Profile
            {
                public BoxProfile()
                {
                    CreateMap<Box, BoxDto>()
                        .ForMember(d => d.Largest, o => o.MapFrom(s => Max(s.Width, s.Height) // widest side
                        ))
                        .ForMember(d => d.Level, o => o.MapFrom(s => s.Width > 10 ? Level.High : Level.Low))
                        .ForMember(d => d.Builder, o => o.MapFrom(s => new Text.StringBuilder(s.Label).Append('!').ToString()))
                        .ForMember(d => d.Holder, o => o.MapFrom(s => new Holder { Value = s.Parts.Length }))
                        .ForMember(d => d.Label, o => o.MapFrom(s => $"{s.Label!.Length}:{s.Label}"))
                        .ForMember(d => d.PartCount, o => o.MapFrom(s => s.Parts.Count(p => p.Value > 0)))
                        .ForMember(d => d.Name, o => o.MapFrom(s => nameof(Box)));
                }
            }
            """;

        var result = CompilationFactory.RunGenerator(source);

        result.OutputDiagnostics.Should().BeEmpty();
        result.Generated.Should().Contain("global::System.Math.Max(s.Width, s.Height)");
        result.Generated.Should().Contain("global::Sample.Level.High");
        result.Generated.Should().Contain("new global::System.Text.StringBuilder(s.Label)");
        result.Generated.Should().Contain("new global::Sample.Holder { Value = s.Parts.Length }");
        result.Generated.Should().Contain("if (s.Label == null)");
        result.Generated.Should().Contain("global::System.Linq.Enumerable.Count(s.Parts, p => p.Value > 0)");
        result.Generated.Should().Contain("return \"Box\";");
    }

    [Fact]
    public void Nothing_is_generated_without_maps()
    {
        var result = CompilationFactory.RunGenerator("namespace Sample; public class Empty { }");

        result.Generated.Should().BeNull();
        result.OutputDiagnostics.Should().BeEmpty();
    }
}