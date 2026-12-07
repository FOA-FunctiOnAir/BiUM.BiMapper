using BiUM.BiMapper.Internal;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Threading;

namespace BiUM.BiMapper;

public sealed class Mapper : IMapper
{
    private static readonly MethodInfo QueryableSelect = typeof(Queryable).GetMethods()
        .First(m => m.Name == nameof(Queryable.Select) && m.GetParameters()[1].ParameterType.GetGenericArguments()[0].GetGenericArguments().Length == 2);

    private static readonly ConcurrentDictionary<TypePair, MethodInfo> SelectMethods = new();

    private readonly ConcurrentDictionary<TypePair, IMapEntry> _entries = new();
    private readonly ConcurrentDictionary<TypePair, IMapEntry> _runtimeEntries = new();
    private readonly ConcurrentDictionary<(TypePair Pair, string Expansions), ProjectionPlan> _projections = new();
    private readonly ConcurrentDictionary<(Type Type, string Schema), Delegate> _readers = new();
    private readonly Func<Type, object?>? _serviceFactory;
    private readonly Lock _slotLock = new();
    private object?[] _slots = new object?[64];

    public Mapper(MapperConfiguration configuration)
        : this(configuration, null)
    {
    }

    public Mapper(MapperConfiguration configuration, Func<Type, object?>? serviceFactory)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        Configuration = configuration;
        _serviceFactory = serviceFactory ?? configuration.Options.ServiceFactory;
        Builder = new MapPlanBuilder(this);
    }

    public MapperConfiguration Configuration { get; }

    public bool UseGeneratedMaps => Configuration.Options.UseGeneratedMaps;

    internal MapPlanBuilder Builder { get; }

    public TDestination Map<TDestination>(object? source)
    {
        if (source is null)
        {
            return default!;
        }

        var sourceType = source.GetType();
        var index = MapSlot<RuntimeSlot, TDestination>.Index;
        var slots = Volatile.Read(ref _slots);

        var cached = index < slots.Length ? slots[index] as RuntimeMap<TDestination> : null;

        if (cached is not null)
        {
            var types = cached.SourceTypes;

            for (var i = 0; i < types.Length; i++)
            {
                if (types[i] == sourceType)
                {
                    return cached.Maps[i](source);
                }
            }
        }

        var entry = (IObjectMapEntry<TDestination>)GetRuntimeEntry(sourceType, typeof(TDestination));
        var map = entry.ObjectMap;

        StoreSlot(index, RuntimeMap<TDestination>.Add(cached, sourceType, map));

        return map(source);
    }

    public TDestination Map<TDestination>(object? source, Action<IMappingOperationOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (source is null)
        {
            return default!;
        }

        var context = new ResolutionContext(this);

        options(context);

        var entry = GetRuntimeEntry(source.GetType(), typeof(TDestination));

        return (TDestination)MapWithOptions(entry, source, null, context)!;
    }

    public TDestination Map<TSource, TDestination>(TSource source)
    {
        return GetEntry<TSource, TDestination>().Map(source, default);
    }

    public TDestination Map<TSource, TDestination>(TSource source, TDestination destination)
    {
        return GetEntry<TSource, TDestination>().Map(source, destination);
    }

    public TDestination Map<TSource, TDestination>(TSource source, TDestination destination, Action<IMappingOperationOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var context = new ResolutionContext(this);

        options(context);

        return (TDestination)MapWithOptions(GetEntry<TSource, TDestination>(), source, destination, context)!;
    }

    public object? Map(object? source, Type sourceType, Type destinationType)
    {
        ArgumentNullException.ThrowIfNull(sourceType);
        ArgumentNullException.ThrowIfNull(destinationType);

        if (source is null)
        {
            return null;
        }

        return GetEntry(new TypePair(sourceType, destinationType)).MapUntyped(source, null);
    }

    public IQueryable<TDestination> ProjectTo<TDestination>(IQueryable source, object? parameters = null)
    {
        return ProjectTo<TDestination>(source, parameters, []);
    }

    public IQueryable<TDestination> ProjectTo<TDestination>(IQueryable source, object? parameters, params Expression<Func<TDestination, object?>>[] membersToExpand)
    {
        ArgumentNullException.ThrowIfNull(source);

        var pair = new TypePair(source.ElementType, typeof(TDestination));
        var projection = GetProjection(pair, parameters, ExpansionNames(membersToExpand));

        var selectMethod = SelectMethods.GetOrAdd(pair, static key => QueryableSelect.MakeGenericMethod(key.Source, key.Destination));

        var select = Expression.Call(selectMethod, source.Expression, Expression.Quote(projection));

        return source.Provider.CreateQuery<TDestination>(select);
    }

    public Expression<Func<TSource, TDestination>> GetProjection<TSource, TDestination>(object? parameters = null)
    {
        return (Expression<Func<TSource, TDestination>>)GetProjection(new TypePair(typeof(TSource), typeof(TDestination)), parameters, null);
    }

    public Expression<Func<TSource, TResult>> MapExpression<TSource, TDestination, TResult>(Expression<Func<TDestination, TResult>> expression)
    {
        ArgumentNullException.ThrowIfNull(expression);

        var projection = (Expression<Func<TSource, TDestination>>)GetProjection(new TypePair(typeof(TSource), typeof(TDestination)), null, null);

        return ExpressionMapper.Map(expression, projection);
    }

    public IEnumerable<TDestination> MapDataReader<TDestination>(IDataReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);

        var schema = string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(i => reader.GetName(i)));
        var read = (Func<IDataRecord, TDestination>)_readers.GetOrAdd((typeof(TDestination), schema), static (key, record) => DataReaderMapper.Build<TDestination>(record), (IDataRecord)reader);

        while (reader.Read())
        {
            yield return read(reader);
        }
    }

    public IReadOnlyList<MapperWarmupFailure> Warmup(bool includeProjections = true)
    {
        var failures = new List<MapperWarmupFailure>();

        foreach (var pair in Configuration.TypeMaps.Keys.ToList())
        {
            try
            {
                var entry = GetEntry(pair);

                entry.EnsureCompiled();
                entry.EnsureObjectMapCompiled();
            }
            catch (Exception ex)
            {
                failures.Add(new MapperWarmupFailure(pair.Source, pair.Destination, false, ex));
            }

            if (!includeProjections)
            {
                continue;
            }

            try
            {
                GetProjection(pair, null, null);
            }
            catch (Exception ex)
            {
                failures.Add(new MapperWarmupFailure(pair.Source, pair.Destination, true, ex));
            }
        }

        return failures;
    }

    internal object? CreateService(Type serviceType)
    {
        return _serviceFactory?.Invoke(serviceType) ?? Activator.CreateInstance(serviceType);
    }

    public bool IsGeneratedMap(Type sourceType, Type destinationType)
    {
        var entry = GetEntry(new TypePair(sourceType, destinationType));

        entry.EnsureCompiled();

        return entry.IsGenerated;
    }

    internal void Compile(TypePair pair)
    {
        GetEntry(pair).EnsureCompiled();
    }

    internal MapEntry<TSource, TDestination> GetEntry<TSource, TDestination>()
    {
        var index = MapSlot<TSource, TDestination>.Index;
        var slots = Volatile.Read(ref _slots);

        if (index < slots.Length && slots[index] is MapEntry<TSource, TDestination> cached)
        {
            return cached;
        }

        var entry = (MapEntry<TSource, TDestination>)GetEntry(new TypePair(typeof(TSource), typeof(TDestination)));

        StoreSlot(index, entry);

        return entry;
    }

    internal IMapEntry GetEntry(TypePair pair)
    {
        return _entries.GetOrAdd(pair, static (key, mapper) =>
        {
            var entryType = typeof(MapEntry<,>).MakeGenericType(key.Source, key.Destination);

            return (IMapEntry)Activator.CreateInstance(entryType, mapper, key)!;
        }, this);
    }

    private static object? MapWithOptions(IMapEntry entry, object? source, object? destination, ResolutionContext context)
    {
        if (source is null)
        {
            return null;
        }

        if (destination is not null)
        {
            context.RunBeforeMaps(source, destination);
        }

        var result = entry.MapUntypedWithContext(source, destination, context);

        if (result is not null)
        {
            context.RunAfterMaps(source, result);
        }

        return result;
    }

    private static string ExpansionNames<TDestination>(Expression<Func<TDestination, object?>>[] membersToExpand)
    {
        if (membersToExpand.Length == 0)
        {
            return string.Empty;
        }

        var names = new List<string>();

        foreach (var member in membersToExpand)
        {
            var body = member.Body is UnaryExpression { NodeType: ExpressionType.Convert } unary ? unary.Operand : member.Body;

            if (body is MemberExpression memberExpression)
            {
                names.Add(memberExpression.Member.Name);
            }
        }

        names.Sort(StringComparer.Ordinal);

        return string.Join(",", names);
    }

    private void StoreSlot(int index, object value)
    {
        lock (_slotLock)
        {
            var current = _slots;

            if (index >= current.Length)
            {
                var resized = new object?[Math.Max(index + 1, current.Length * 2)];

                Array.Copy(current, resized, current.Length);

                current = resized;
            }

            current[index] = value;

            Volatile.Write(ref _slots, current);
        }
    }

    private IMapEntry GetRuntimeEntry(Type runtimeSourceType, Type destinationType)
    {
        return _runtimeEntries.GetOrAdd(new TypePair(runtimeSourceType, destinationType), static (key, mapper) =>
        {
            var configured = mapper.Builder.FindConfiguredSource(key.Source, key.Destination);

            return mapper.GetEntry(new TypePair(configured ?? key.Source, key.Destination));
        }, this);
    }

    private LambdaExpression GetProjection(TypePair pair, object? parameters, string? expansions)
    {
        var key = (pair, expansions ?? string.Empty);

        var plan = _projections.GetOrAdd(key, static (k, mapper) =>
        {
            var set = string.IsNullOrEmpty(k.Item2) ? null : new HashSet<string>(k.Item2.Split(','), StringComparer.OrdinalIgnoreCase);

            return new ProjectionPlan(mapper.Builder.BuildProjection(k.Item1, set));
        }, this);

        return plan.Apply(parameters);
    }

    private sealed class RuntimeSlot
    {
    }

    private sealed class RuntimeMap<TDestination>
    {
        private const int MaxTypes = 8;

        private RuntimeMap(Type[] sourceTypes, Func<object, TDestination>[] maps)
        {
            SourceTypes = sourceTypes;
            Maps = maps;
        }

        public Type[] SourceTypes { get; }

        public Func<object, TDestination>[] Maps { get; }

        public static RuntimeMap<TDestination> Add(RuntimeMap<TDestination>? current, Type sourceType, Func<object, TDestination> map)
        {
            if (current is null || current.SourceTypes.Length >= MaxTypes)
            {
                return new RuntimeMap<TDestination>([sourceType], [map]);
            }

            return new RuntimeMap<TDestination>([.. current.SourceTypes, sourceType], [.. current.Maps, map]);
        }
    }
}