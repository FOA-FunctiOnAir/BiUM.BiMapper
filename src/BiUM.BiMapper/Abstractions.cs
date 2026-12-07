using BiUM.BiMapper.Internal;
using System;
using System.Collections.Generic;

namespace BiUM.BiMapper;

public enum MemberList
{
    Destination = 0,
    Source = 1,
    None = 2
}

public interface IValueResolver<in TSource, in TDestination, TDestinationMember>
{
    TDestinationMember Resolve(TSource source, TDestination destination, TDestinationMember destinationMember, ResolutionContext context);
}

public interface IMemberValueResolver<in TSource, in TDestination, in TSourceMember, TDestinationMember>
{
    TDestinationMember Resolve(TSource source, TDestination destination, TSourceMember sourceMember, TDestinationMember destinationMember, ResolutionContext context);
}

public interface ITypeConverter<in TSource, TDestination>
{
    TDestination Convert(TSource source, TDestination destination, ResolutionContext context);
}

public interface IValueConverter<in TSourceMember, out TDestinationMember>
{
    TDestinationMember Convert(TSourceMember sourceMember, ResolutionContext context);
}

public interface IMappingOperationOptions
{
    IDictionary<string, object?> Items { get; }

    void BeforeMap(Action<object, object> beforeMap);

    void AfterMap(Action<object, object> afterMap);
}

public sealed class ResolutionContext : IMappingOperationOptions
{
    private Dictionary<string, object?>? _items;
    private Dictionary<(object Source, Type DestinationType), object>? _references;
    private List<Action<object, object>>? _beforeMaps;
    private List<Action<object, object>>? _afterMaps;

    internal ResolutionContext(Mapper mapper)
    {
        Mapper = mapper;
    }

    public IMapper Mapper { get; }

    public IDictionary<string, object?> Items => _items ??= new Dictionary<string, object?>(StringComparer.Ordinal);

    public int Depth { get; private set; }

    internal IReadOnlyList<Action<object, object>>? BeforeMaps => _beforeMaps;

    internal IReadOnlyList<Action<object, object>>? AfterMaps => _afterMaps;

    public void BeforeMap(Action<object, object> beforeMap)
    {
        ArgumentNullException.ThrowIfNull(beforeMap);

        (_beforeMaps ??= []).Add(beforeMap);
    }

    public void AfterMap(Action<object, object> afterMap)
    {
        ArgumentNullException.ThrowIfNull(afterMap);

        (_afterMaps ??= []).Add(afterMap);
    }

    public object? GetService(Type serviceType)
    {
        return ((Mapper)Mapper).CreateService(serviceType);
    }

    public T GetService<T>()
    {
        return (T)GetService(typeof(T))!;
    }

    public bool TryGetReference(object source, Type destinationType, out object? destination)
    {
        if (_references is not null && _references.TryGetValue((source, destinationType), out var cached))
        {
            destination = cached;

            return true;
        }

        destination = null;

        return false;
    }

    public void AddReference(object source, Type destinationType, object destination)
    {
        (_references ??= new Dictionary<(object, Type), object>(ReferenceTupleComparer.Instance))[(source, destinationType)] = destination;
    }

    public bool Enter(int maxDepth)
    {
        Depth++;

        return maxDepth <= 0 || Depth <= maxDepth;
    }

    public void Exit()
    {
        Depth--;
    }

    public void RunBeforeMaps(object source, object destination)
    {
        if (_beforeMaps is null)
        {
            return;
        }

        foreach (var beforeMap in _beforeMaps)
        {
            beforeMap(source, destination);
        }
    }

    public void RunAfterMaps(object source, object destination)
    {
        if (_afterMaps is null)
        {
            return;
        }

        foreach (var afterMap in _afterMaps)
        {
            afterMap(source, destination);
        }
    }
}

public interface INamingConvention
{
    string Normalize(string name);
}

public sealed class PascalCaseNamingConvention : INamingConvention
{
    public static readonly PascalCaseNamingConvention Instance = new();

    public string Normalize(string name)
    {
        return name;
    }
}

public sealed class LowerUnderscoreNamingConvention : INamingConvention
{
    public static readonly LowerUnderscoreNamingConvention Instance = new();

    public string Normalize(string name)
    {
        return name.Replace("_", string.Empty, StringComparison.Ordinal);
    }
}

public sealed class BiMapperConfigurationException : Exception
{
    public BiMapperConfigurationException(string message, IReadOnlyList<string> errors)
        : base(message + Environment.NewLine + string.Join(Environment.NewLine, errors))
    {
        Errors = errors;
    }

    public IReadOnlyList<string> Errors { get; }
}