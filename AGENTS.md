# AGENTS.md — BiUM.BiMapper

Standalone, dependency-free object mapper (MIT). AutoMapper-style profile API, Mapster-style compiled expression engine. Used by BiUM through the `BiUM.Mapping.BiMapper` bridge package, but has **no BiUM dependency** and must stay that way.

## Layout

| Path | Purpose |
|---|---|
| `src/BiUM.BiMapper/Profile.cs` | `Profile`: `CreateMap<TSource, TDestination>()` → `ForMember` / `ForPath` (`MapFrom`, `Ignore`), `AfterMap`; non-generic `CreateMap(Type, Type)` with `LambdaExpression` overloads (used by the BiUM bridge). |
| `src/BiUM.BiMapper/MapperConfiguration.cs` | `MapperConfiguration(options => …)`: `AddProfile`, `ForAllMaps(predicate, afterMap)`, `AllowImplicitMaps` (default `true`), `AssertConfigurationIsValid()`. Last `CreateMap` for the same type pair wins. |
| `src/BiUM.BiMapper/Mapper.cs` | `IMapper`: `Map<TDestination>(object?)`, `Map<TSource, TDestination>(…)`, `Map(source, destination)`, `Map(object?, Type, Type)`, `ProjectTo<T>(IQueryable, parameters)`, `GetProjection<TSource, TDestination>(parameters)`. Typed calls resolve the compiled delegate through a static generic slot index (no hashing). |
| `src/BiUM.BiMapper/Internal/MapPlanBuilder.cs` | Builds the map (`Func<TSource, TDestination?, TDestination>`) and projection (`Expression<Func<TSource, TDestination>>`) expression trees. |
| `src/BiUM.BiMapper/Internal/*` | Member/type caches, collection and enum helpers, parameter replacement, compiled entries. |
| `tests/BiUM.BiMapper.Tests` | Behaviour tests. BiUM additionally runs its engine parity suite (AutoMapper / BiMapper / Mapster) against this package. |
| `benchmarks/BiUM.BiMapper.Benchmarks` | BenchmarkDotNet: manual vs AutoMapper vs Mapster vs BiMapper (flat, nested, list, projection build, startup). Run: `dotnet run -c Release --project benchmarks/BiUM.BiMapper.Benchmarks -- --filter "*"`. |

## Mapping rules (keep in sync with tests)

- Member matching: case-insensitive by name; flattening (`CustomerAddressCity` ← `Customer.Address.City`); `GetX()` methods are **not** mapped; properties with a public getter and any setter, and public fields, are written.
- `MapFrom` expressions are inlined. In `Map` every dereferenced nullable target in the expression is null-checked up front (any null → default for the whole expression, AutoMapper semantics) without throwing; a `NullReferenceException` catch remains only as a fallback (inside lambdas / conditionals). Flattened chains are null-safe.
- Null source → `null`. Null source collection → empty collection. Collections are always copied (`List`, arrays, `HashSet`, `IEnumerable`/`IList`/`ICollection`/`IReadOnly*`, concrete `ICollection<T>`, `Dictionary` values).
- Same complex type without an explicit map → reference is assigned. Different complex types → nested map (implicit unless `AllowImplicitMaps = false`). `Map(source, destination)` reuses existing nested destination objects.
- Conversions: nullable ↔ value, enum → enum by name (direct cast when names and values match; fallback by value; projection casts), enum ↔ numeric, string ↔ enum, `ToString()` for string destinations, `System.Convert` for numeric/bool/char, `Parse`/`ChangeType` for string sources.
- Constructors: parameterless (public or not) first, otherwise the widest public constructor whose parameters resolve by name.
- Projection: no after-maps; nested complex → `x == null ? null : new …`; collections → `Select(…).ToList()/ToArray()/ToHashSet()`; members whose conversion cannot be expressed are skipped; closure members named like `parameters` properties (`new { languageId }`) are replaced by `StrongBox` values so EF keeps them as SQL parameters.

## Feature implementation map

| Area | Where | Notes |
|---|---|---|
| Fluent API (members, type maps, reverse, includes, transforms) | `Profile.cs` | Every feature the source generator cannot reproduce sets `TypeMapConfig.UsesUnsupportedGeneratorFeatures`. |
| Global options (naming conventions, prefixes, replacements, `ShouldMap*`, global ignores, null options, transforms, services) | `MapperConfiguration.cs`, `Internal/NameMatcher.cs` | Name matching is resolved at plan build time only. |
| Inheritance (`Include`, `IncludeBase`, `IncludeAllDerived`) | `MapperConfiguration.ApplyInheritance`, `MapPlanBuilder` | Base member config is copied to derived maps; polymorphic dispatch by runtime type in map and `TypeIs` conditional in projection. |
| Open generics | `MapperConfiguration.TryGetTypeMap` | Closed on demand; only member `Ignore` and before/after maps are carried over. |
| Context features (resolvers, converters, `ITypeConverter`, `Items`, `MaxDepth`, reference tracking) | `Abstractions.cs` (`ResolutionContext`), `Internal/MapEntry.cs` | **Separate compiled plan** `Func<TSource, TDestination?, ResolutionContext, TDestination>`; maps that do not need a context keep the context-free plan (zero cost). A map needs a context when it uses a resolver/converter/type converter, `MaxDepth`, or reference tracking. |
| Reference tracking | `MapPlanBuilder.UsesPreserveReferences` | Automatic only when the destination type graph is cyclic (AutoMapper rule); `PreserveReferences(bool)` overrides. |
| Validation | `MapperConfiguration.AssertConfigurationIsValid`, `MapPlanBuilder.GetUnmappedMembers` | `MemberList.Destination` (default), `Source`, `None`. |
| Expression mapping | `Internal/ExpressionMapper.cs` | Replaces DTO parameter with the projection body and simplifies member access on `MemberInit` / `new` / null-check conditionals. |
| Data reader, dictionaries, `ExpandoObject` | `Internal/DataReaderMapper.cs`, `MapPlanBuilder.BuildFromDictionary/BuildToDictionary`, `Internal/ObjectConverter.cs` | Map mode only. |
| Generated maps | `GeneratedMapRegistry.cs`, `Generated/MapHelpers.cs`, `src/BiUM.BiMapper.Generators` | Generated delegate is used when `UseGeneratedMaps` is on, the global options are default and the fingerprint (`v1|Member:I|M|C;…`) matches the runtime config; global after-map expressions are composed around it. |
| DI | `src/BiUM.BiMapper.DependencyInjection` | `AddBiMapper(assemblies)` / `AddBiMapper(configure, assemblies)`; resolvers via `ActivatorUtilities`. |

Every new feature needs tests in `tests/BiUM.BiMapper.Tests` (and, when it affects generated maps, in the generator tests).

## Performance notes

- No reflection on the hot path: reflection and `Compile()` run once per type pair. Typed `Map<TSource, TDestination>` resolves the compiled delegate through a static generic slot index; `Map<TDestination>(object)` uses a per-destination cache of up to 8 runtime source types with a directly compiled `Func<object, TDestination>`.
- Nested maps are inlined into the parent plan (depth ≤ 6, recursive types fall back to a compiled entry call).
- `ForAllMaps(Func<Type, Type, LambdaExpression?>)` after-maps are inlined into the compiled plan (BiUM uses it for audit fields); `ForAllMaps(predicate, Action<object, object>)` is invoked as a delegate.
- `IMapper.Warmup(includeProjections)` compiles every configured map (typed and object entry) and projection; returns failures instead of throwing. BiUM runs it in a background hosted service at startup.
- `[IgnoreMap]` (any attribute with that name) excludes a destination member in runtime plans, validation, the generator and BIM001.
- BIM001 is a compilation-end diagnostic: it collects every property/field assignment in the compilation (outside the destination type's own constructors) and only reports unmapped members that are never assigned. It therefore appears on full builds, not as you type.
- Generated maps register a typed delegate and an object delegate (`Register(fingerprint, factory, objectFactory)`); the object delegate is used for `Map<T>(object)` when no after-map has to be composed.
- Projection parameters: closure members are collected once per projection; per call only the matching `parameters` values are read (compiled getters) and replaced. Deliberately no cache per parameter value (low gain, unbounded cardinality).

## Conventions

Same as BiUM: no code comments, braces on every block, blank line before `if` / `return` that follows other statements, CRLF, UTF-8 without BOM, no trailing newline at end of file, sorted usings (`format-and-build.ps1`). No `*.g.cs` / partial split files.

## Publishing

`.github/workflows/publish.yaml`: version `1.0.<run_number - MINOR_START_RUN>`, pushes to GitHub Packages (`SECRET_KEY`, same feed as BiUM) and to nuget.org when `NUGET_API_KEY` is set. PackageId `BiUM.BiMapper`.

## Consumers

BiUM `src/BiUM.Mapping.BiMapper` (`UseLocalBiMapper` / `LocalBiMapperPath` in BiUM `Directory.Build.props` for local development before a package is published). Publish BiMapper first, then bump `BiUM.BiMapper` in BiUM `Directory.Packages.props`.