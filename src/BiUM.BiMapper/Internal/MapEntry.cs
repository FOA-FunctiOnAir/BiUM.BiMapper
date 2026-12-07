using System;
using System.Linq.Expressions;
using System.Threading;

namespace BiUM.BiMapper.Internal;

internal interface IMapEntry
{
    TypePair Pair { get; }

    object? MapUntyped(object? source, object? destination);

    void EnsureCompiled();

    void EnsureObjectMapCompiled();
}

internal interface IObjectMapEntry<TDestination>
{
    Func<object, TDestination> ObjectMap { get; }
}

internal sealed class MapEntry<TSource, TDestination> : IMapEntry, IObjectMapEntry<TDestination>
{
    private readonly Mapper _mapper;
    private Func<TSource, TDestination?, TDestination>? _func;
    private Func<object, TDestination>? _objectMap;
    private readonly Lock _lock = new();

    public Func<object, TDestination> ObjectMap => _objectMap ?? CompileObjectMap();

    public MapEntry(Mapper mapper, TypePair pair)
    {
        _mapper = mapper;
        Pair = pair;
    }

    public TypePair Pair { get; }

    public TDestination Map(TSource source, TDestination? destination)
    {
        var func = _func ?? Compile();

        return func(source, destination);
    }

    public object? MapUntyped(object? source, object? destination)
    {
        return Map((TSource)source!, destination is null ? default : (TDestination)destination);
    }

    public void EnsureObjectMapCompiled()
    {
        _ = _objectMap ?? CompileObjectMap();
    }

    public void EnsureCompiled()
    {
        _ = _func ?? Compile();
    }

    private Func<object, TDestination> CompileObjectMap()
    {
        lock (_lock)
        {
            if (_objectMap is not null)
            {
                return _objectMap;
            }

            var lambda = (Expression<Func<object, TDestination>>)_mapper.Builder.BuildObjectMap(Pair);

            _objectMap = lambda.Compile();

            return _objectMap;
        }
    }

    private Func<TSource, TDestination?, TDestination> Compile()
    {
        lock (_lock)
        {
            if (_func is not null)
            {
                return _func;
            }

            var lambda = (Expression<Func<TSource, TDestination?, TDestination>>)_mapper.Builder.BuildMap(Pair);

            _func = lambda.Compile();

            return _func;
        }
    }
}

internal static class MapSlotCounter
{
    private static int _next = -1;

    public static int Next()
    {
        return Interlocked.Increment(ref _next);
    }
}

internal static class MapSlot<TSource, TDestination>
{
    public static readonly int Index = MapSlotCounter.Next();
}