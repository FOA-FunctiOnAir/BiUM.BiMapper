using FluentAssertions;
using Microsoft.CodeAnalysis;
using Xunit;

namespace BiUM.BiMapper.Generators.Tests;

public class AnalyzerTests
{
    private const string Models = """
        namespace Sample;

        public class Address
        {
            public string? City { get; set; }
        }

        public class Source
        {
            public int Id { get; set; }

            public string? Name { get; set; }

            public Address? Address { get; set; }
        }

        public class Destination
        {
            public int Id { get; set; }

            public string? Name { get; set; }

            public string? AddressCity { get; set; }

            public string? Missing { get; set; }

            public string? ReadOnly => Name;
        }

        public class Constructed
        {
            public Constructed(int id, string? addressCity)
            {
                Id = id;
                City = addressCity;
            }

            public int Id { get; set; }

            public string? City { get; }

            public string? Name { get; set; }
        }

        [System.AttributeUsage(System.AttributeTargets.Property)]
        public sealed class IgnoreMapAttribute : System.Attribute
        {
        }

        public class SelfInitDestination
        {
            public SelfInitDestination()
            {
                Missing = "default";
            }

            public int Id { get; set; }

            public string? Missing { get; set; }
        }

        public class AuditedDestination
        {
            public int Id { get; set; }

            [IgnoreMap]
            public string? Missing { get; set; }
        }

        public class Nested
        {
            public Address Inner { get; set; } = new();
        }
        """;

    private static async Task<IReadOnlyList<Diagnostic>> Analyze(string body)
    {
        var profile = """
            using BiUM.BiMapper;

            namespace Sample;

            public sealed class TestProfile : Profile
            {
                public TestProfile()
                {
            """ + body + """

                }
            }
            """;

        var diagnostics = await CompilationFactory.RunAnalyzer(Models, profile);

        return diagnostics.Where(d => d.Id == MapAnalyzer.MissingSourceId).ToList();
    }

    [Fact]
    public async Task Reports_destination_member_without_source()
    {
        var diagnostics = await Analyze("CreateMap<Source, Destination>();");

        diagnostics.Should().ContainSingle();
        diagnostics[0].Severity.Should().Be(DiagnosticSeverity.Warning);
        diagnostics[0].GetMessage().Should().Be("'Destination.Missing' has no matching source member on 'Source'");
        diagnostics[0].Location.SourceTree!.GetText().ToString(diagnostics[0].Location.SourceSpan).Should().Be("CreateMap<Source, Destination>()");
    }

    [Fact]
    public async Task Reports_when_member_list_is_explicitly_destination()
    {
        var diagnostics = await Analyze("CreateMap<Source, Destination>(MemberList.Destination);");

        diagnostics.Should().ContainSingle();
    }

    [Fact]
    public async Task Does_not_report_members_marked_with_ignore_map()
    {
        var diagnostics = await Analyze("CreateMap<Source, AuditedDestination>();");

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task Does_not_report_members_assigned_elsewhere()
    {
        var diagnostics = await Analyze("CreateMap<Source, Destination>(); var d = new Destination(); d.Missing = \"filled\";");

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task Does_not_report_members_set_in_object_initializers()
    {
        var diagnostics = await Analyze("CreateMap<Source, Destination>(); _ = new Destination { Missing = \"filled\" };");

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task Reports_members_only_initialised_in_their_own_constructor()
    {
        var diagnostics = await Analyze("CreateMap<Source, SelfInitDestination>();");

        diagnostics.Should().ContainSingle().Which.GetMessage().Should().Contain("SelfInitDestination.Missing");
    }

    [Fact]
    public async Task Reports_member_configured_only_for_explicit_expansion()
    {
        var diagnostics = await Analyze("CreateMap<Source, Destination>().ForMember(d => d.Missing, o => o.ExplicitExpansion());");

        diagnostics.Should().ContainSingle();
    }

    [Fact]
    public async Task Reports_on_map_from_convention_class()
    {
        const string mapFrom = """
            using BiUM.BiMapper;

            namespace Sample;

            public interface IMapFrom<T>
            {
                void Mapping(Profile profile)
                {
                    profile.CreateMap(typeof(T), GetType());
                }
            }

            public class ConventionDto : IMapFrom<Source>
            {
                public int Id { get; set; }

                public string? Unknown { get; set; }
            }

            public class CustomDto : IMapFrom<Source>
            {
                public string? Unknown { get; set; }

                public void Mapping(Profile profile)
                {
                    profile.CreateMap(typeof(Source), typeof(CustomDto));
                }
            }
            """;

        var diagnostics = (await CompilationFactory.RunAnalyzer(Models, mapFrom)).Where(d => d.Id == MapAnalyzer.MissingSourceId).ToList();

        diagnostics.Should().ContainSingle();
        diagnostics[0].GetMessage().Should().Be("'ConventionDto.Unknown' has no matching source member on 'Source'");
        diagnostics[0].Location.SourceTree!.GetText().ToString(diagnostics[0].Location.SourceSpan).Should().Be("ConventionDto");
    }

    [Theory]
    [InlineData("CreateMap<Source, Destination>().ForMember(d => d.Missing, o => o.Ignore());")]
    [InlineData("CreateMap<Source, Destination>().Ignore(d => d.Missing);")]
    [InlineData("CreateMap<Source, Destination>().ForMember(d => d.Missing, o => o.MapFrom(s => s.Name));")]
    [InlineData("CreateMap<Source, Destination>().ForMember(\"Missing\", o => o.Ignore());")]
    [InlineData("CreateMap<Source, Destination>().ForPath(d => d.Missing, o => o.MapFrom(s => s.Name));")]
    [InlineData("CreateMap<Source, Destination>(MemberList.None);")]
    [InlineData("CreateMap<Source, Destination>(MemberList.Source);")]
    [InlineData("CreateMap<Source, Destination>().ForAllOtherMembers(o => o.Ignore());")]
    [InlineData("CreateMap<Source, Destination>().ForAllMembers(o => o.Ignore());")]
    [InlineData("CreateMap<Source, Destination>().ConvertUsing(s => new Destination());")]
    [InlineData("CreateMap<Source, Constructed>();")]
    [InlineData("CreateMap<Source, Nested>().ForPath(d => d.Inner.City, o => o.MapFrom(s => s.Name));")]
    [InlineData("CreateMap<Destination, Source>().ForMember(d => d.Address, o => o.Ignore());")]
    public async Task Does_not_report_resolved_or_excluded_members(string body)
    {
        var diagnostics = await Analyze(body);

        diagnostics.Should().BeEmpty();
    }
}