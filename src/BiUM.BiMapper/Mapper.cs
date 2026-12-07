using BiUM.BiMapper.Internal;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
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
    private readonly ConcurrentDictionary<TypePair, ProjectionPlan> _projections = new();
    private readonly Lock _slotLock = new();
    private object?[] _slots = new object?[64];

    public Mapper(MapperConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        Configuration = configuration;
        Builder = new MapPlanBuilder(this);
    }

    public MapperConfiguration Configuration { get; }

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

    public TDestination Map<TSource, TDestination>(TSource source)
    {
        return GetEntry<TSource, TDestination>().Map(source, default);
    }

    public TDestination Map<TSource, TDestination>(TSource source, TDestination destination)
    {
        return GetEntry<TSource, TDestination>().Map(source, destination);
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
        ArgumentNullException.ThrowIfNull(source);

        var projection = GetProjection(new TypePair(source.ElementType, typeof(TDestination)), parameters);

        var selectMethod = SelectMethods.GetOrAdd(
            new TypePair(source.ElementType, typeof(TDestination)),
            static key => QueryableSelect.MakeGenericMethod(key.Source, key.Destination));

        var select = Expression.Call(selectMethod, source.Expression, Expression.Quote(projection));

        return source.Provider.CreateQuery<TDestination>(select);
    }

    public Expression<Func<TSource, TDestination>> GetProjection<TSource, TDestination>(object? parameters = null)
    {
        return (Expression<Func<TSource, TDestination>>)GetProjection(new TypePair(typeof(TSource), typeof(TDestination)), parameters);
    }

    public IReadOnlyList<MapperWarmupFailure> Warmup(bool includeProjections = true)
    {
        var failures = new List<MapperWarmupFailure>();

        foreach (var pair in Configuration.TypeMaps.Keys)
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
                GetProjection(pair, null);
            }
            catch (Exception ex)
            {
                failures.Add(new MapperWarmupFailure(pair.Source, pair.Destination, true, ex));
            }
        }

        return failures;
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

    internal IMapEntry GetEntry(TypePair pair)
    {
        return _entries.GetOrAdd(pair, static (key, mapper) =>
        {
            var entryType = typeof(MapEntry<,>).MakeGenericType(key.Source, key.Destination);

            return (IMapEntry)Activator.CreateInstance(entryType, mapper, key)!;
        }, this);
    }

    private IMapEntry GetRuntimeEntry(Type runtimeSourceType, Type destinationType)
    {
        return _runtimeEntries.GetOrAdd(new TypePair(runtimeSourceType, destinationType), static (key, mapper) =>
        {
            var configured = mapper.Builder.FindConfiguredSource(key.Source, key.Destination);

            return mapper.GetEntry(new TypePair(configured ?? key.Source, key.Destination));
        }, this);
    }

    private LambdaExpression GetProjection(TypePair pair, object? parameters)
    {
        return _projections.GetOrAdd(pair, static (key, mapper) => new ProjectionPlan(mapper.Builder.BuildProjection(key)), this).Apply(parameters);
    }
}