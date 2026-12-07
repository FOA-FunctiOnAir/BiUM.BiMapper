using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;

namespace BiUM.BiMapper.Internal;

internal static class MemberLookup
{
    public static MemberInfo Find(Type type, string name)
    {
        return TypeInfoCache.GetWritableMembers(type).FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"Member '{name}' was not found on {type.FullName}.");
    }

    public static bool TryGetMemberChain(LambdaExpression lambda, out List<MemberInfo> chain)
    {
        chain = [];

        var body = lambda.Body;

        if (body is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } unary)
        {
            body = unary.Operand;
        }

        while (body is MemberExpression member)
        {
            chain.Insert(0, member.Member);
            body = member.Expression!;
        }

        return body == lambda.Parameters[0] && chain.Count > 0;
    }
}