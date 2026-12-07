using BiUM.BiMapper.Internal;
using System;
using System.Collections.Concurrent;
using System.Linq;

namespace BiUM.BiMapper;

public static class GeneratedMapRegistry
{
    private static readonly ConcurrentDictionary<(Type Source, Type Destination), (string Fingerprint, Delegate Factory, Delegate? ObjectFactory)> Maps = new();

    public static void Register<TSource, TDestination>(string fingerprint, Func<IMapper, Func<TSource, TDestination?, TDestination>> factory)
    {
        Register(fingerprint, factory, null);
    }

    public static void Register<TSource, TDestination>(
        string fingerprint,
        Func<IMapper, Func<TSource, TDestination?, TDestination>> factory,
        Func<IMapper, Func<object, TDestination>>? objectFactory)
    {
        ArgumentNullException.ThrowIfNull(fingerprint);
        ArgumentNullException.ThrowIfNull(factory);

        Maps[(typeof(TSource), typeof(TDestination))] = (fingerprint, factory, objectFactory);
    }

    public static bool IsRegistered(Type sourceType, Type destinationType)
    {
        return Maps.ContainsKey((sourceType, destinationType));
    }

    internal static bool TryGet<TSource, TDestination>(
        string fingerprint,
        out Func<IMapper, Func<TSource, TDestination?, TDestination>> factory,
        out Func<IMapper, Func<object, TDestination>>? objectFactory)
    {
        if (Maps.TryGetValue((typeof(TSource), typeof(TDestination)), out var registered) &&
            string.Equals(registered.Fingerprint, fingerprint, StringComparison.Ordinal) &&
            registered.Factory is Func<IMapper, Func<TSource, TDestination?, TDestination>> typed)
        {
            factory = typed;
            objectFactory = registered.ObjectFactory as Func<IMapper, Func<object, TDestination>>;

            return true;
        }

        factory = null!;
        objectFactory = null;

        return false;
    }
}

internal static class TypeMapFingerprint
{
    public static string? Compute(TypeMapConfig? typeMap)
    {
        if (typeMap is null)
        {
            return null;
        }

        if (typeMap.UsesUnsupportedGeneratorFeatures ||
            typeMap.ReverseMapFromConfig ||
            typeMap.Paths.Count > 0 ||
            typeMap.Includes.Count > 0 ||
            typeMap.PreserveReferences is not null ||
            typeMap.ConvertUsingExpression is not null ||
            typeMap.ConstructUsingExpression is not null)
        {
            return null;
        }

        var members = typeMap.Members.Values
            .OrderBy(m => m.Member.Name, StringComparer.Ordinal)
            .Select(m => $"{m.Member.Name}:{(m.Ignore ? "I" : m.SourceExpression is not null ? "M" : "C")}");

        return "v1|" + string.Join(";", members);
    }
}