# BiUM.BiMapper


Fast, dependency-free object mapper for .NET with an AutoMapper-style profile API and a compiled expression engine (map and `IQueryable` projection). MIT licensed.

```csharp
public class OrderProfile : Profile
{
    public OrderProfile()
    {
        CreateMap<Order, OrderDto>()
            .ForMember(d => d.Title, o => o.MapFrom(s => s.Number + " / " + s.Customer.Name))
            .ForMember(d => d.Secret, o => o.Ignore());

        CreateMap<OrderLine, OrderLineDto>();
    }
}

var configuration = new MapperConfiguration(o => o.AddProfile<OrderProfile>());
configuration.AssertConfigurationIsValid();

var mapper = configuration.CreateMapper();

var dto = mapper.Map<OrderDto>(order);
var list = mapper.Map<List<OrderDto>>(orders);
var query = mapper.ProjectTo<OrderDto>(dbContext.Orders, new { languageId });
```

## Behaviour

- Case-insensitive member matching, flattening (`CustomerAddressCity` ← `Customer.Address.City`), `GetX()` methods are not mapped.
- Null source → `null`; null source collection → empty collection; `MapFrom` and flattened chains are null-safe.
- Collections (`List`, arrays, `HashSet`, `IEnumerable`, `IList`, `ICollection`, `IReadOnly*`, `Dictionary`) are copied; nested types map implicitly (can be disabled with `AllowImplicitMaps = false`).
- Enum ↔ enum by name, enum ↔ number/string, nullable ↔ value, `ToString()` for string targets, `System.Convert` for numeric types.
- Constructor mapping for types without a parameterless constructor (records).
- `Map(source, destination)` updates an existing object and reuses nested destination objects.
- `ProjectTo` builds a cached projection expression; closure variables used in `MapFrom` (e.g. `languageId`) are replaced by `parameters` values and stay SQL parameters in EF Core.
- `ForAllMaps(predicate, afterMap)` and per-map `AfterMap` hooks.

## Benchmarks

.NET 10, BenchmarkDotNet 0.15.8, AutoMapper 17.0.0, Mapster 10.0.14 (`benchmarks/BiUM.BiMapper.Benchmarks`, 2026-12-07, developer machine — absolute numbers are noisy, ratios are representative).

| Scenario | Manual | AutoMapper | Mapster | BiMapper |
|---|---:|---:|---:|---:|
| Flat object, 10 members (`Map<T>(object)` / typed) | 21 ns | 126 ns | 44 ns | 48 ns / 43 ns |
| Nested object + 10 lines | 247 ns | 553 ns | 292 ns | 355 ns |
| List of 1 000 orders | 175 µs | 207 µs | 193 µs | 204 µs |
| `ProjectTo` expression with parameters | – | 37.5 µs | 0.4 µs ¹ | 2.6 µs |
| Configuration + first map (startup) | – | 7.1 ms / 166 KB | 17.5 ms / 2 138 KB | **6.0 ms / 96 KB** |

¹ Mapster does not replace projection parameters; its number is for a cached expression without parameter substitution.

Allocations of BiMapper equal hand-written code in all mapping scenarios. `MapFrom` expressions over null navigations complete without exceptions (null checks are compiled in).

Run: `dotnet run -c Release --project benchmarks/BiUM.BiMapper.Benchmarks -- --filter "*"`

## License

MIT — see [LICENSE](LICENSE).