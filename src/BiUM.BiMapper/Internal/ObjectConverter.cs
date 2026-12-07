using System;
using System.Collections.Generic;
using System.Globalization;

namespace BiUM.BiMapper.Internal;

internal static class ObjectConverter
{
    public static T Convert<T>(object? value)
    {
        if (value is null || value is DBNull)
        {
            return default!;
        }

        if (value is T typed)
        {
            return typed;
        }

        var targetType = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);

        if (targetType.IsEnum)
        {
            return value is string text
                ? (T)Enum.Parse(targetType, text, ignoreCase: true)
                : (T)Enum.ToObject(targetType, value);
        }

        if (targetType == typeof(Guid))
        {
            return (T)(object)(value is byte[] bytes ? new Guid(bytes) : Guid.Parse(value.ToString()!));
        }

        if (targetType == typeof(DateOnly))
        {
            return (T)(object)(value is DateTime dateTime ? DateOnly.FromDateTime(dateTime) : DateOnly.Parse(value.ToString()!, CultureInfo.CurrentCulture));
        }

        if (targetType == typeof(TimeOnly))
        {
            return (T)(object)(value is TimeSpan timeSpan ? TimeOnly.FromTimeSpan(timeSpan) : TimeOnly.Parse(value.ToString()!, CultureInfo.CurrentCulture));
        }

        if (targetType == typeof(string))
        {
            return (T)(object)value.ToString()!;
        }

        return (T)System.Convert.ChangeType(value, targetType, CultureInfo.CurrentCulture);
    }

    public static bool TryGetValue(IDictionary<string, object?> dictionary, string key, out object? value)
    {
        if (dictionary.TryGetValue(key, out value))
        {
            return true;
        }

        foreach (var pair in dictionary)
        {
            if (string.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                value = pair.Value;

                return true;
            }
        }

        value = null;

        return false;
    }

    public static TCollection MergeInto<TSource, TDestination, TCollection>(TCollection? existing, IEnumerable<TSource>? source, Func<TSource, TDestination> map, Func<TCollection> create)
        where TCollection : ICollection<TDestination>
    {
        var collection = existing is null || existing.IsReadOnly ? create() : existing;

        collection.Clear();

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
}