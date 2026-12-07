using System;
using System.Linq.Expressions;
using System.Threading;

namespace BiUM.BiMapper.Internal;

internal interface IMapEntry
{
    TypePair Pair { get; }

    object? MapUntyped(object? source, object? destination);

    object? MapUntypedWithContext(object? source, object? destination, ResolutionContext context);

    void EnsureCompiled();

    void EnsureObjectMapCompiled();

    bool IsGenerated { get; }
}

internal interface IObjectMapEntry<TDestination>
{
    Func<object, TDestination> ObjectMap { get; }
}

internal sealed class MapEntry<TSource, TDestination> : IMapEntry, IObjectMapEntry<TDestination>
{
    private readonly Mapper _mapper;
    private readonly Lock _lock = new();
    private Func<TSource, TDestination?, TDestination>? _func;
    private Func<TSource, TDestination?, ResolutionContext, TDestination>? _contextFunc;
    private Func<object, TDestination>? _objectMap;
    private Func<object, TDestination>? _generatedObjectMap;
    private int _requiresContext = -1;

    public MapEntry(Mapper mapper, TypePair pair)
    {
        _mapper = mapper;
        Pair = pair;
    }

    public TypePair Pair { get; }

    public bool IsGenerated { get; private set; }

    public Func<object, TDestination> ObjectMap => _objectMap ?? CompileObjectMap();

    private bool RequiresContext
    {
        get
        {
            if (_requiresContext < 0)
            {
                _requiresContext = _mapper.Builder.RequiresContext(Pair) ? 1 : 0;
            }

            return _requiresContext == 1;
        }
    }

    public TDestination Map(TSource source, TDestination? destination)
    {
        var func = _func ?? Compile();

        return func(source, destination);
    }

    public TDestination MapWithContext(TSource source, TDestination? destination, ResolutionContext context)
    {
        var func = _contextFunc ?? CompileWithContext();

        return func(source, destination, context);
    }

    public object? MapUntyped(object? source, object? destination)
    {
        return Map((TSource)source!, destination is null ? default : (TDestination)destination);
    }

    public object? MapUntypedWithContext(object? source, object? destination, ResolutionContext context)
    {
        return MapWithContext((TSource)source!, destination is null ? default : (TDestination)destination, context);
    }

    public void EnsureCompiled()
    {
        _ = _func ?? Compile();
    }

    public void EnsureObjectMapCompiled()
    {
        _ = _objectMap ?? CompileObjectMap();
    }

    private Func<object, TDestination> CompileObjectMap()
    {
        lock (_lock)
        {
            if (_objectMap is not null)
            {
                return _objectMap;
            }

            if (!RequiresContext)
            {
                _ = _func ?? Compile();

                if (_generatedObjectMap is not null)
                {
                    _objectMap = _generatedObjectMap;

                    return _objectMap;
                }
            }

            if (RequiresContext || IsGenerated)
            {
                var map = _func ?? Compile();

                _objectMap = source => map((TSource)source, default);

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

            if (RequiresContext)
            {
                var contextFunc = _contextFunc ?? CompileWithContext();
                var mapper = _mapper;

                _func = (source, destination) => contextFunc(source, destination, new ResolutionContext(mapper));

                return _func;
            }

            var generated = TryGetGenerated(out var generatedObjectMap);

            if (generated is not null)
            {
                IsGenerated = true;

                var afterMap = _mapper.Builder.BuildAfterMapAction(Pair) is Expression<Action<TSource, TDestination>> afterMapExpression
                    ? afterMapExpression.Compile()
                    : null;

                if (afterMap is null)
                {
                    _generatedObjectMap = generatedObjectMap;
                }

                _func = afterMap is null
                    ? generated
                    : (source, destination) =>
                    {
                        var result = generated(source, destination);

                        if (source is not null && result is not null)
                        {
                            afterMap(source, result);
                        }

                        return result;
                    };

                return _func;
            }

            var lambda = (Expression<Func<TSource, TDestination?, TDestination>>)_mapper.Builder.BuildMap(Pair, withContext: false);

            _func = lambda.Compile();

            return _func;
        }
    }

    private Func<TSource, TDestination?, ResolutionContext, TDestination> CompileWithContext()
    {
        lock (_lock)
        {
            if (_contextFunc is not null)
            {
                return _contextFunc;
            }

            var lambda = (Expression<Func<TSource, TDestination?, ResolutionContext, TDestination>>)_mapper.Builder.BuildMap(Pair, withContext: true);

            _contextFunc = lambda.Compile();

            return _contextFunc;
        }
    }

    private Func<TSource, TDestination?, TDestination>? TryGetGenerated(out Func<object, TDestination>? objectMap)
    {
        objectMap = null;

        if (!_mapper.UseGeneratedMaps || !_mapper.Builder.CanUseGeneratedMaps)
        {
            return null;
        }

        _mapper.Configuration.TryGetTypeMap(Pair, out var typeMap);

        var fingerprint = TypeMapFingerprint.Compute(typeMap);

        if (fingerprint is null)
        {
            return null;
        }

        if (!GeneratedMapRegistry.TryGet<TSource, TDestination>(fingerprint, out var factory, out var objectFactory))
        {
            return null;
        }

        objectMap = objectFactory?.Invoke(_mapper);

        return factory(_mapper);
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