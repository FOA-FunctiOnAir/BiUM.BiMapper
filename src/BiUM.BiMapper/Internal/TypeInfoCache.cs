using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace BiUM.BiMapper.Internal;

internal static class TypeInfoCache
{
    private static readonly ConcurrentDictionary<Type, Dictionary<string, MemberInfo>> ReadableMembers = new();
    private static readonly ConcurrentDictionary<Type, MemberInfo[]> WritableMembers = new();
    private static readonly ConcurrentDictionary<Type, MemberInfo[]> ReadableMembersByLength = new();

    public static IReadOnlyDictionary<string, MemberInfo> GetReadableMembers(Type type)
    {
        return ReadableMembers.GetOrAdd(type, static t =>
        {
            var members = new Dictionary<string, MemberInfo>(StringComparer.OrdinalIgnoreCase);

            foreach (var property in GetAllProperties(t))
            {
                if (property.GetMethod is { IsPublic: true, IsStatic: false } && property.GetIndexParameters().Length == 0)
                {
                    members.TryAdd(property.Name, property);
                }
            }

            foreach (var field in t.GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                members.TryAdd(field.Name, field);
            }

            return members;
        });
    }

    public static MemberInfo[] GetReadableMembersByNameLength(Type type)
    {
        return ReadableMembersByLength.GetOrAdd(type, static t =>
            [.. GetReadableMembers(t).Values.OrderByDescending(m => m.Name.Length)]);
    }

    public static MemberInfo[] GetWritableMembers(Type type)
    {
        return WritableMembers.GetOrAdd(type, static t =>
        {
            var members = new List<MemberInfo>();
            var names = new HashSet<string>(StringComparer.Ordinal);

            foreach (var property in GetAllProperties(t))
            {
                if (property.SetMethod is { IsStatic: false } && property.GetMethod is { IsPublic: true } && property.GetIndexParameters().Length == 0 && names.Add(property.Name))
                {
                    members.Add(property);
                }
            }

            foreach (var field in t.GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!field.IsInitOnly && names.Add(field.Name))
                {
                    members.Add(field);
                }
            }

            return [.. members];
        });
    }

    public static Type GetMemberType(MemberInfo member)
    {
        return member switch
        {
            PropertyInfo property => property.PropertyType,
            FieldInfo field => field.FieldType,
            _ => throw new NotSupportedException(member.GetType().Name)
        };
    }

    public static bool IsSimple(Type type)
    {
        var underlying = Nullable.GetUnderlyingType(type) ?? type;

        return underlying.IsPrimitive ||
               underlying.IsEnum ||
               underlying == typeof(string) ||
               underlying == typeof(decimal) ||
               underlying == typeof(DateTime) ||
               underlying == typeof(DateTimeOffset) ||
               underlying == typeof(DateOnly) ||
               underlying == typeof(TimeOnly) ||
               underlying == typeof(TimeSpan) ||
               underlying == typeof(Guid) ||
               underlying == typeof(Uri) ||
               underlying == typeof(object);
    }

    public static Type? GetEnumerableElementType(Type type)
    {
        if (type == typeof(string))
        {
            return null;
        }

        if (type.IsArray)
        {
            return type.GetElementType();
        }

        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>))
        {
            return type.GetGenericArguments()[0];
        }

        var enumerable = type.GetInterfaces().FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>));

        if (enumerable is not null)
        {
            return enumerable.GetGenericArguments()[0];
        }

        return typeof(IEnumerable).IsAssignableFrom(type) ? typeof(object) : null;
    }

    public static bool IsDictionary(Type type, out Type keyType, out Type valueType)
    {
        var dictionary = type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IDictionary<,>)
            ? type
            : type.GetInterfaces().FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IDictionary<,>));

        if (dictionary is null)
        {
            keyType = typeof(object);
            valueType = typeof(object);

            return false;
        }

        var arguments = dictionary.GetGenericArguments();

        keyType = arguments[0];
        valueType = arguments[1];

        return true;
    }

    private static IEnumerable<PropertyInfo> GetAllProperties(Type type)
    {
        if (!type.IsInterface)
        {
            return type.GetProperties(BindingFlags.Public | BindingFlags.Instance);
        }

        return new[] { type }.Concat(type.GetInterfaces()).SelectMany(i => i.GetProperties(BindingFlags.Public | BindingFlags.Instance));
    }
}