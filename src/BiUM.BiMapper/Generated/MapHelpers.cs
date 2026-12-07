using BiUM.BiMapper.Internal;
using System;
using System.Collections.Generic;
using System.ComponentModel;

namespace BiUM.BiMapper.Generated;

[EditorBrowsable(EditorBrowsableState.Never)]
public static class MapHelpers
{
    public static List<TDestination> ToList<TSource, TDestination>(IEnumerable<TSource>? source, Func<TSource, TDestination> map)
    {
        return CollectionHelpers.ToList(source, map);
    }

    public static TDestination[] ToArray<TSource, TDestination>(IEnumerable<TSource>? source, Func<TSource, TDestination> map)
    {
        return CollectionHelpers.ToArray(source, map);
    }

    public static HashSet<TDestination> ToHashSet<TSource, TDestination>(IEnumerable<TSource>? source, Func<TSource, TDestination> map)
    {
        return CollectionHelpers.ToHashSet(source, map);
    }

    public static TCollection ToCollection<TSource, TDestination, TCollection>(IEnumerable<TSource>? source, Func<TSource, TDestination> map)
        where TCollection : ICollection<TDestination>, new()
    {
        return CollectionHelpers.ToCollection<TSource, TDestination, TCollection>(source, map);
    }

    public static Dictionary<TKey, TDestination> ToDictionary<TKey, TSource, TDestination>(IEnumerable<KeyValuePair<TKey, TSource>>? source, Func<TSource, TDestination> map)
        where TKey : notnull
    {
        return CollectionHelpers.ToDictionary(source, map);
    }

    public static TDestination EnumByName<TSource, TDestination>(TSource value)
        where TSource : struct, Enum
        where TDestination : struct, Enum
    {
        return EnumConverter<TSource, TDestination>.Convert(value);
    }

    public static TEnum ParseEnum<TEnum>(string? value)
        where TEnum : struct, Enum
    {
        return StringParsers.ParseEnum<TEnum>(value);
    }

    public static T ChangeType<T>(string? value)
    {
        return string.IsNullOrEmpty(value) ? default! : (T)StringParsers.ChangeType(value, typeof(T))!;
    }

    public static TDestination MapNested<TSource, TDestination>(IMapper mapper, TSource source, TDestination? existing)
    {
        if (mapper is Mapper concrete)
        {
            return concrete.GetEntry<TSource, TDestination>().Map(source, existing);
        }

        return existing is null ? mapper.Map<TSource, TDestination>(source) : mapper.Map(source, existing);
    }
}