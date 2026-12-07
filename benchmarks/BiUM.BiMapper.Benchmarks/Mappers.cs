using AutoMapper.Internal;
using Mapster;
using Microsoft.Extensions.Logging.Abstractions;
using System.Linq.Expressions;

namespace BiUM.BiMapper.Benchmarks;

public static class Mappers
{
    public static AutoMapper.IMapper CreateAutoMapper(out AutoMapper.IConfigurationProvider configuration)
    {
        var config = new AutoMapper.MapperConfiguration(
            cfg =>
            {
                cfg.Internal().MethodMappingEnabled = false;
                cfg.CreateMap<Order, OrderFlatDto>();
                cfg.CreateMap<OrderLine, OrderLineDto>();
                cfg.CreateMap<Order, OrderDto>().ForMember(d => d.Title, o => o.MapFrom(TitleExpression()));
            },
            NullLoggerFactory.Instance);

        configuration = config;

        return config.CreateMapper();
    }

    public static TypeAdapterConfig CreateMapster()
    {
        var config = new TypeAdapterConfig();

        config.Default.NameMatchingStrategy(NameMatchingStrategy.IgnoreCase);
        config.NewConfig<Order, OrderFlatDto>();
        config.NewConfig<OrderLine, OrderLineDto>();
        config.NewConfig<Order, OrderDto>().Map(d => d.Title, TitleExpression());
        config.Compile();

        return config;
    }

    public static IMapper CreateBiMapper(bool useGeneratedMaps = false)
    {
        var configuration = new MapperConfiguration(o =>
        {
            o.UseGeneratedMaps = useGeneratedMaps;
            o.AddProfile<BenchmarkProfile>();
        });

        configuration.AssertConfigurationIsValid();

        return configuration.CreateMapper();
    }

    public static Expression<Func<Order, string>> TitleExpression()
    {
        var suffix = "-x";

        return s => s.Number + suffix;
    }

    public static OrderDto ManualMap(Order source)
    {
        var lines = new List<OrderLineDto>(source.Lines.Count);

        foreach (var line in source.Lines)
        {
            lines.Add(new OrderLineDto { Id = line.Id, Product = line.Product, Quantity = line.Quantity, Price = line.Price });
        }

        return new OrderDto
        {
            Id = source.Id,
            Number = source.Number,
            Date = source.Date,
            Total = source.Total,
            Priority = source.Priority,
            Status = source.Status,
            CustomerName = source.Customer?.Name,
            CustomerEmail = source.Customer?.Email,
            Title = source.Number + "-x",
            Lines = lines
        };
    }

    private sealed class BenchmarkProfile : Profile
    {
        public BenchmarkProfile()
        {
            CreateMap<Order, OrderFlatDto>();
            CreateMap<OrderLine, OrderLineDto>();
            CreateMap<Order, OrderDto>().ForMember(d => d.Title, o => o.MapFrom(s => s.Number + "-x"));
        }
    }
}