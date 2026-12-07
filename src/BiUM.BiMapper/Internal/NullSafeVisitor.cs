using System;
using System.Collections.Generic;
using System.Linq.Expressions;

namespace BiUM.BiMapper.Internal;

internal sealed class NullSafeVisitor : ExpressionVisitor
{
    private readonly Expression _root;
    private readonly List<Expression> _targets = [];
    private readonly HashSet<string> _keys = new(StringComparer.Ordinal);

    private NullSafeVisitor(Expression root)
    {
        _root = root;
    }

    public static Expression Apply(Expression expression, Expression root)
    {
        var visitor = new NullSafeVisitor(root);

        visitor.Visit(expression);

        if (visitor._targets.Count == 0)
        {
            return expression;
        }

        Expression? anyNull = null;

        foreach (var target in visitor._targets)
        {
            var isNull = Expression.Equal(target, Expression.Constant(null, target.Type));

            anyNull = anyNull is null ? isNull : Expression.OrElse(anyNull, isNull);
        }

        return Expression.Condition(anyNull!, Expression.Default(expression.Type), expression);
    }

    protected override Expression VisitLambda<T>(Expression<T> node)
    {
        return node;
    }

    protected override Expression VisitConditional(ConditionalExpression node)
    {
        return node;
    }

    protected override Expression VisitMember(MemberExpression node)
    {
        if (node.Expression is not null)
        {
            Visit(node.Expression);
            AddTarget(node.Expression);
        }

        return node;
    }

    protected override Expression VisitMethodCall(MethodCallExpression node)
    {
        if (node.Object is not null)
        {
            Visit(node.Object);
            AddTarget(node.Object);
        }

        Visit(node.Arguments);

        return node;
    }

    private void AddTarget(Expression target)
    {
        if (target == _root || target is ParameterExpression || target is ConstantExpression)
        {
            return;
        }

        if (target.Type.IsValueType && Nullable.GetUnderlyingType(target.Type) is null)
        {
            return;
        }

        if (_keys.Add(target.ToString()))
        {
            _targets.Add(target);
        }
    }
}