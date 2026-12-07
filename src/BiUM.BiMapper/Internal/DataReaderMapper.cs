using System;
using System.Collections.Generic;
using System.Data;
using System.Linq.Expressions;
using System.Reflection;

namespace BiUM.BiMapper.Internal;

internal static class DataReaderMapper
{
    private static readonly MethodInfo IsDbNullMethod = typeof(IDataRecord).GetMethod(nameof(IDataRecord.IsDBNull))!;
    private static readonly MethodInfo GetValueMethod = typeof(IDataRecord).GetMethod(nameof(IDataRecord.GetValue))!;
    private static readonly MethodInfo ConvertMethod = typeof(ObjectConverter).GetMethod(nameof(ObjectConverter.Convert))!;

    public static Func<IDataRecord, T> Build<T>(IDataRecord schema)
    {
        var record = Expression.Parameter(typeof(IDataRecord), "record");
        var ordinals = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < schema.FieldCount; i++)
        {
            ordinals.TryAdd(Normalize(schema.GetName(i)), i);
        }

        var constructor = typeof(T).GetConstructor(Type.EmptyTypes)
            ?? throw new BiMapperException($"{typeof(T).FullName} needs a parameterless constructor to be mapped from a data reader.");

        var bindings = new List<MemberBinding>();

        foreach (var member in TypeInfoCache.GetWritableMembers(typeof(T)))
        {
            if (!ordinals.TryGetValue(Normalize(member.Name), out var ordinal))
            {
                continue;
            }

            var memberType = TypeInfoCache.GetMemberType(member);
            var index = Expression.Constant(ordinal);

            var value = Expression.Condition(
                Expression.Call(record, IsDbNullMethod, index),
                Expression.Default(memberType),
                Expression.Call(ConvertMethod.MakeGenericMethod(memberType), Expression.Call(record, GetValueMethod, index)));

            bindings.Add(Expression.Bind(member, value));
        }

        return Expression.Lambda<Func<IDataRecord, T>>(Expression.MemberInit(Expression.New(constructor), bindings), record).Compile();
    }

    private static string Normalize(string name)
    {
        return name.Replace("_", string.Empty, StringComparison.Ordinal);
    }
}