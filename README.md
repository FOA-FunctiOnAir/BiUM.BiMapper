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

## Parameterised projections that stay SQL parameters

`ProjectTo` builds one cached projection per type pair. Closure variables captured in `MapFrom` expressions are replaced per call by the values you pass in `parameters`, wrapped so that EF Core keeps them as **SQL parameters** — one cached query plan, no SQL text per value, no injection surface:

```csharp
CreateMap<Product, ProductDto>()
    .ForMember(d => d.Name, o => o.MapFrom(p => p.Translations
        .Where(t => t.LanguageId == languageId)
        .Select(t => t.Text)
        .FirstOrDefault()));

var products = mapper.ProjectTo<ProductDto>(db.Products, new { languageId = currentLanguage });
```

AutoMapper offers the same idea; Mapster's `ProjectToType` has no parameter substitution.

## Features

**Configuration**
- Profiles, `CreateMap<TSource, TDestination>(MemberList)`, open generic maps `CreateMap(typeof(Page<>), typeof(PageDto<>))`, `ReverseMap()` with automatic unflattening (`CustomerName` → `Customer.Name`) and reversed `MapFrom` member chains.
- Members: `MapFrom(expression | "MemberName" | IValueResolver | IMemberValueResolver | (src, dest, member, context) => …)`, `ConvertUsing<IValueConverter>`, `Ignore`, `Condition`, `PreCondition`, `NullSubstitute`, `UseDestinationValue`, `ExplicitExpansion`, `ForPath` (nested paths create intermediate objects), `ForCtorParam`, `ForAllMembers`, `ForAllOtherMembers`.
- Type maps: `ConvertUsing(expression | ITypeConverter)`, `ConstructUsing`, `BeforeMap` / `AfterMap`, `Include` / `IncludeBase` / `IncludeAllDerived` (polymorphic map and projection), `IncludeMembers`, `PreserveReferences`, `MaxDepth`, `AddTransform<T>`.
- Global: `AllowImplicitMaps`, `AllowNullCollections`, `AllowNullDestinationValues`, `ShouldMapProperty` / `ShouldMapField`, `AddGlobalIgnore`, naming conventions (`LowerUnderscoreNamingConvention` ↔ PascalCase), `RecognizePrefixes` / `RecognizePostfixes` (source and destination), `ReplaceMemberName`, `AddTransform<T>`, `ForAllMaps`, `ConstructServicesUsing`.
- `AssertConfigurationIsValid()` compiles every map and reports unmapped destination members (or source members with `MemberList.Source`).
- `[IgnoreMap]` on a destination member (recognised by attribute name, so libraries can declare their own without referencing BiMapper): never mapped, never validated, not reported by BIM001.

**Mapping**
- Case-insensitive matching and flattening, `GetX()` methods are not mapped, null source → `null`, null collections → empty, `MapFrom` null-safe without exceptions.
- Collections and dictionaries are copied; enum ↔ enum by name (direct cast when names and values match), enum ↔ number/string, nullable ↔ value, `ToString()`, `System.Convert`, `Parse`.
- Records / constructor-only types, `Map(source, destination)` into existing objects, `Map(source, options => options.Items[...] / BeforeMap / AfterMap)` with `ResolutionContext`.
- Cyclic object graphs: reference tracking is switched on automatically for type maps whose destination type graph has a cycle (other maps pay nothing).
- `IDictionary<string, object?>` / `ExpandoObject` ↔ objects, `MapDataReader<T>(IDataReader)`.
- `MapExpression<TSource, TDestination, TResult>(Expression<Func<TDestination, TResult>>)` translates DTO predicates to entity predicates.

**Performance and tooling**
- No reflection on the hot path, nested maps inlined, typed calls through static generic slots, `Warmup()` to compile everything at startup.
- Source generator (shipped in the package): maps that use only the convention / `MapFrom` lambda / `Ignore` subset are generated at compile time and used automatically (NativeAOT friendly); everything else falls back to compiled expressions.
- Analyzer `BIM001`: warns at build time when a destination member has no matching source member and is never assigned anywhere else in the project (members filled after mapping, e.g. `dto.Client = …` in a repository or an object initializer, are not reported; assignments in the destination type's own constructor do not count).
- `BiUM.BiMapper.DependencyInjection`: `services.AddBiMapper(assemblies)` registers profiles, `IMapper` and resolver/converter types.

## Benchmarks

.NET 10, BenchmarkDotNet 0.15.8, AutoMapper 17.0.0, Mapster 10.0.14 (`benchmarks/BiUM.BiMapper.Benchmarks`, 2026-12-07, developer machine). Absolute numbers vary between runs on a shared machine, the ratios to hand-written code are stable.

| Scenario (ratio to hand-written code) | AutoMapper | Mapster | BiMapper (compiled) | BiMapper (source generated) |
|---|---:|---:|---:|---:|
| Flat object, 10 members | 7.5× | 2.2× | 2.4× | 2.7× ² |
| Nested object + 10 lines | 2.0× | 1.24× | 1.20× | **1.00×** |
| List of 1 000 orders | 1.21× | 1.16× | 1.20× | **1.16×** |
| Configuration + first map (startup) | 3.3 ms / 166 KB | 10.1 ms / 2.1 MB | **4.0 ms / 96 KB** | 4.1 ms |

| `ProjectTo` expression | AutoMapper | Mapster | BiMapper |
|---|---:|---:|---:|
| Cached projection, no parameters | – | 0.4 µs | 0.5 µs |
| With parameters (`new { languageId }`) | 34.6 µs | not supported | 1.3 µs |

² The untyped `Map<T>(object)` call adds one delegate hop around the generated method; typed calls and nested/collection maps use it directly.

Allocations of BiMapper equal hand-written code in every mapping scenario. `MapFrom` expressions over null navigations complete without exceptions (null checks are compiled in).

Run: `dotnet run -c Release --project benchmarks/BiUM.BiMapper.Benchmarks -- --filter "*"`

## License

MIT — see [LICENSE](LICENSE).