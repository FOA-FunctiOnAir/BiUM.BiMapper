using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;

namespace BiUM.BiMapper.Internal;

internal sealed class TypeMapConfig
{
    private readonly Dictionary<string, MemberConfig> _members = new(StringComparer.OrdinalIgnoreCase);

    public TypeMapConfig(Type sourceType, Type destinationType)
    {
        SourceType = sourceType;
        DestinationType = destinationType;
    }

    public Type SourceType { get; }

    public Type DestinationType { get; }

    public IReadOnlyDictionary<string, MemberConfig> Members => _members;

    public List<Action<object, object>> AfterMaps { get; } = [];

    public void AddMember(LambdaExpression destinationMember, LambdaExpression? sourceExpression, bool ignore)
    {
        var member = GetMember(destinationMember);

        if (!ignore && sourceExpression is null)
        {
            throw new InvalidOperationException($"Member '{member.Name}' of {DestinationType.Name} needs a source expression.");
        }

        _members[member.Name] = new MemberConfig(member, ignore, sourceExpression);
    }

    private MemberInfo GetMember(LambdaExpression destinationMember)
    {
        var body = destinationMember.Body;

        if (body is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } unary)
        {
            body = unary.Operand;
        }

        if (body is MemberExpression memberExpression && memberExpression.Expression == destinationMember.Parameters[0])
        {
            return memberExpression.Member;
        }

        throw new NotSupportedException($"Destination '{destinationMember}' of {DestinationType.Name} must be a direct member access.");
    }
}

internal sealed record MemberConfig(MemberInfo Member, bool Ignore, LambdaExpression? SourceExpression);