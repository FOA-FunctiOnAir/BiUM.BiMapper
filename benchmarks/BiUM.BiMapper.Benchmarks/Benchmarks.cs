using AutoMapper.QueryableExtensions;
using BenchmarkDotNet.Attributes;
using Mapster;

namespace BiUM.BiMapper.Benchmarks;

[MemoryDiagnoser]
public class FlatMapBenchmarks
{
    private AutoMapper.IMapper _autoMapper = null!;
    private TypeAdapterConfig _mapster = null!;
    private IMapper _biMapper = null!;
    private IMapper _biMapperGenerated = null!;
    private Order _order = null!;

    [GlobalSetup]
    public void Setup()
    {
        _autoMapper = Mappers.CreateAutoMapper(out _);
        _mapster = Mappers.CreateMapster();
        _biMapper = Mappers.CreateBiMapper();
        _biMapperGenerated = Mappers.CreateBiMapper(useGeneratedMaps: true);
        _order = TestData.CreateOrder(0);
    }

    [Benchmark(Baseline = true)]
    public OrderFlatDto Manual() => new()
    {
        Id = _order.Id,
        Number = _order.Number,
        Date = _order.Date,
        Time = _order.Time,
        Total = _order.Total,
        Priority = _order.Priority,
        Active = _order.Active,
        Status = _order.Status,
        Note = _order.Note,
        CustomerId = _order.CustomerId
    };

    [Benchmark]
    public OrderFlatDto AutoMapper() => _autoMapper.Map<OrderFlatDto>(_order);

    [Benchmark]
    public OrderFlatDto Mapster() => _order.Adapt<OrderFlatDto>(_mapster);

    [Benchmark]
    public OrderFlatDto BiMapper() => _biMapper.Map<OrderFlatDto>(_order);

    [Benchmark]
    public OrderFlatDto BiMapperGenerated() => _biMapperGenerated.Map<OrderFlatDto>(_order);

    [Benchmark]
    public OrderFlatDto BiMapperTyped() => _biMapper.Map<Order, OrderFlatDto>(_order);
}

[MemoryDiagnoser]
public class NestedMapBenchmarks
{
    private AutoMapper.IMapper _autoMapper = null!;
    private TypeAdapterConfig _mapster = null!;
    private IMapper _biMapper = null!;
    private IMapper _biMapperGenerated = null!;
    private Order _order = null!;

    [Params(10)]
    public int Lines { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _autoMapper = Mappers.CreateAutoMapper(out _);
        _mapster = Mappers.CreateMapster();
        _biMapper = Mappers.CreateBiMapper();
        _biMapperGenerated = Mappers.CreateBiMapper(useGeneratedMaps: true);
        _order = TestData.CreateOrder(Lines);
    }

    [Benchmark(Baseline = true)]
    public OrderDto Manual() => Mappers.ManualMap(_order);

    [Benchmark]
    public OrderDto AutoMapper() => _autoMapper.Map<OrderDto>(_order);

    [Benchmark]
    public OrderDto Mapster() => _order.Adapt<OrderDto>(_mapster);

    [Benchmark]
    public OrderDto BiMapper() => _biMapper.Map<OrderDto>(_order);

    [Benchmark]
    public OrderDto BiMapperGenerated() => _biMapperGenerated.Map<OrderDto>(_order);
}

[MemoryDiagnoser]
public class ListMapBenchmarks
{
    private AutoMapper.IMapper _autoMapper = null!;
    private TypeAdapterConfig _mapster = null!;
    private IMapper _biMapper = null!;
    private IMapper _biMapperGenerated = null!;
    private List<Order> _orders = null!;

    [Params(1000)]
    public int Count { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _autoMapper = Mappers.CreateAutoMapper(out _);
        _mapster = Mappers.CreateMapster();
        _biMapper = Mappers.CreateBiMapper();
        _biMapperGenerated = Mappers.CreateBiMapper(useGeneratedMaps: true);
        _orders = [.. Enumerable.Range(0, Count).Select(_ => TestData.CreateOrder(3))];
    }

    [Benchmark(Baseline = true)]
    public List<OrderDto> Manual() => [.. _orders.Select(Mappers.ManualMap)];

    [Benchmark]
    public List<OrderDto> AutoMapper() => _autoMapper.Map<List<OrderDto>>(_orders);

    [Benchmark]
    public List<OrderDto> Mapster() => _orders.Adapt<List<OrderDto>>(_mapster);

    [Benchmark]
    public List<OrderDto> BiMapper() => _biMapper.Map<List<OrderDto>>(_orders);

    [Benchmark]
    public List<OrderDto> BiMapperGenerated() => _biMapperGenerated.Map<List<OrderDto>>(_orders);
}

[MemoryDiagnoser]
public class ProjectionBenchmarks
{
    private AutoMapper.IConfigurationProvider _autoMapperConfiguration = null!;
    private TypeAdapterConfig _mapster = null!;
    private IMapper _biMapper = null!;
    private IQueryable<Order> _query = null!;

    [GlobalSetup]
    public void Setup()
    {
        Mappers.CreateAutoMapper(out _autoMapperConfiguration);
        _mapster = Mappers.CreateMapster();
        _biMapper = Mappers.CreateBiMapper();
        _query = new List<Order> { TestData.CreateOrder(3) }.AsQueryable();
    }

    [Benchmark]
    public System.Linq.Expressions.Expression AutoMapper() => _query.ProjectTo<OrderDto>(_autoMapperConfiguration, new { suffix = "-y" }).Expression;

    [Benchmark]
    public System.Linq.Expressions.Expression Mapster() => _query.ProjectToType<OrderDto>(_mapster).Expression;

    [Benchmark]
    public System.Linq.Expressions.Expression BiMapper() => _biMapper.ProjectTo<OrderDto>(_query, new { suffix = "-y" }).Expression;
}

[MemoryDiagnoser]
public class StartupBenchmarks
{
    private Order _order = null!;

    [GlobalSetup]
    public void Setup()
    {
        _order = TestData.CreateOrder(3);
    }

    [Benchmark]
    public OrderDto AutoMapper() => Mappers.CreateAutoMapper(out _).Map<OrderDto>(_order);

    [Benchmark]
    public OrderDto Mapster() => _order.Adapt<OrderDto>(Mappers.CreateMapster());

    [Benchmark]
    public OrderDto BiMapper() => Mappers.CreateBiMapper().Map<OrderDto>(_order);

    [Benchmark]
    public OrderDto BiMapperGenerated() => Mappers.CreateBiMapper(useGeneratedMaps: true).Map<OrderDto>(_order);
}