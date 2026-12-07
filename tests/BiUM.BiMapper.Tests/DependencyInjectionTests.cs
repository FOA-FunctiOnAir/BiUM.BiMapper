using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BiUM.BiMapper.Tests;

public class DependencyInjectionTests
{
    public class Source
    {
        public string Name { get; set; } = string.Empty;
    }

    public class Destination
    {
        public string? Name { get; set; }

        public string? Greeting { get; set; }
    }

    public interface IGreetingService
    {
        string Greet(string name);
    }

    public sealed class GreetingService : IGreetingService
    {
        public string Greet(string name) => "Hello " + name;
    }

    public sealed class GreetingResolver : IValueResolver<Source, Destination, string?>
    {
        private readonly IGreetingService _service;

        public GreetingResolver(IGreetingService service)
        {
            _service = service;
        }

        public string? Resolve(Source source, Destination destination, string? destinationMember, ResolutionContext context) => _service.Greet(source.Name);
    }

    public sealed class DiProfile : Profile
    {
        public DiProfile()
        {
            CreateMap<Source, Destination>().ForMember(d => d.Greeting, o => o.MapFrom<GreetingResolver>());
        }
    }

    [Fact]
    public void AddBiMapper_registers_profiles_mapper_and_resolvers_from_container()
    {
        var services = new ServiceCollection();

        services.AddSingleton<IGreetingService, GreetingService>();
        services.AddBiMapper(typeof(DependencyInjectionTests).Assembly);

        using var provider = services.BuildServiceProvider();

        var mapper = provider.GetRequiredService<IMapper>();

        var result = mapper.Map<Destination>(new Source { Name = "Ada" });

        result.Name.Should().Be("Ada");
        result.Greeting.Should().Be("Hello Ada");
        provider.GetRequiredService<MapperConfiguration>().Should().NotBeNull();
    }
}