using System;
using System.Collections.Generic;
using System.Globalization;

namespace BiUM.BiMapper.Internal;

internal static class CollectionHelpers
{
    public static List<TDestination> ToList<TSource, TDestination>(IEnumerable<TSource>? source, Func<TSource, TDestination> map)
    {
        if (source is null)
        {
            return [];
        }

        var list = source is ICollection<TSource> collection ? new List<TDestination>(collection.Count) : [];

        foreach (var item in source)
        {
            list.Add(map(item));
        }

        return list;
    }

    public static TDestination[] ToArray<TSource, TDestination>(IEnumerable<TSource>? source, Func<TSource, TDestination> map)
    {
        if (source is null)
        {
            return [];
        }

        if (source is IList<TSource> list)
        {
            var array = new TDestination[list.Count];

            for (var i = 0; i < array.Length; i++)
            {
                array[i] = map(list[i]);
            }

            return array;
        }

        return [.. ToList(source, map)];
    }

    public static HashSet<TDestination> ToHashSet<TSource, TDestination>(IEnumerable<TSource>? source, Func<TSource, TDestination> map)
    {
        var set = new HashSet<TDestination>();

        if (source is null)
        {
            return set;
        }

        foreach (var item in source)
        {
            set.Add(map(item));
        }

        return set;
    }

    public static TCollection ToCollection<TSource, TDestination, TCollection>(IEnumerable<TSource>? source, Func<TSource, TDestination> map)
        where TCollection : ICollection<TDestination>, new()
    {
        var collection = new TCollection();

        if (source is null)
        {
            return collection;
        }

        foreach (var item in source)
        {
            collection.Add(map(item));
        }

        return collection;
    }

    public static Dictionary<TKey, TDestination> ToDictionary<TKey, TSource, TDestination>(IEnumerable<KeyValuePair<TKey, TSource>>? source, Func<TSource, TDestination> map)
        where TKey : notnull
    {
        var dictionary = new Dictionary<TKey, TDestination>();

        if (source is null)
        {
            return dictionary;
        }

        foreach (var pair in source)
        {
            dictionary[pair.Key] = map(pair.Value);
        }

        return dictionary;
    }
}

internal static class EnumConverter<TSource, TDestination>
    where TSource : struct, Enum
    where TDestination : struct, Enum
{
    private static readonly Dictionary<TSource, TDestination> Map = Build();

    public static TDestination Convert(TSource value)
    {
        if (Map.TryGetValue(value, out var mapped))
        {
            return mapped;
        }

        return (TDestination)Enum.ToObject(typeof(TDestination), System.Convert.ToInt64(value, CultureInfo.InvariantCulture));
    }

    private static Dictionary<TSource, TDestination> Build()
    {
        var map = new Dictionary<TSource, TDestination>();

        foreach (var value in Enum.GetValues<TSource>())
        {
            if (Enum.TryParse<TDestination>(value.ToString(), ignoreCase: true, out var byName))
            {
                map[value] = byName;
            }
        }

        return map;
    }
}

internal static class StringParsers
{
    public static TEnum ParseEnum<TEnum>(string? value)
        where TEnum : struct, Enum
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return default;
        }

        return Enum.Parse<TEnum>(value, ignoreCase: true);
    }

    public static object? ChangeType(object? value, Type destinationType)
    {
        if (value is null)
        {
            return null;
        }

        return System.Convert.ChangeType(value, destinationType, CultureInfo.CurrentCulture);
    }
}