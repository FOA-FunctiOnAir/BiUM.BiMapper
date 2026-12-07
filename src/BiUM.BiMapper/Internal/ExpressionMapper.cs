using System;
using System.Linq;
using System.Linq.Expressions;

namespace BiUM.BiMapper.Internal;

internal static class ExpressionMapper
{
    public static Expression<Func<TSource, TResult>> Map<TSource, TDestination, TResult>(
        Expression<Func<TDestination, TResult>> expression,
        Expression<Func<TSource, TDestination>> projection)
    {
        var source = Expression.Parameter(typeof(TSource), "source");
        var projected = ParameterReplacer.Replace(projection, source);
        var replaced = new DestinationParameterReplacer(expression.Parameters[0], projected).Visit(expression.Body);
        var simplified = new MemberInitSimplifier().Visit(replaced);

        return Expression.Lambda<Func<TSource, TResult>>(simplified, source);
    }

    private sealed class DestinationParameterReplacer : ExpressionVisitor
    {
        private readonly ParameterExpression _parameter;
        private readonly Expression _replacement;

        public DestinationParameterReplacer(ParameterExpression parameter, Expression replacement)
        {
            _parameter = parameter;
            _replacement = replacement;
        }

        protected override Expression VisitParameter(ParameterExpression node)
        {
            return node == _parameter ? _replacement : base.VisitParameter(node);
        }
    }

    private sealed class MemberInitSimplifier : ExpressionVisitor
    {
        protected override Expression VisitMember(MemberExpression node)
        {
            var inner = node.Expression is null ? null : Visit(node.Expression);

            return Simplify(inner, node) ?? node.Update(inner);
        }

        private Expression? Simplify(Expression? inner, MemberExpression node)
        {
            switch (inner)
            {
                case MemberInitExpression memberInit:
                    {
                        var binding = memberInit.Bindings.OfType<MemberAssignment>().FirstOrDefault(b => b.Member.Name == node.Member.Name);

                        if (binding is not null)
                        {
                            return Visit(binding.Expression);
                        }

                        var parameterIndex = Array.FindIndex(
                            memberInit.NewExpression.Constructor?.GetParameters() ?? [],
                            p => string.Equals(p.Name, node.Member.Name, StringComparison.OrdinalIgnoreCase));

                        return parameterIndex >= 0 ? Visit(memberInit.NewExpression.Arguments[parameterIndex]) : null;
                    }
                case NewExpression newExpression when newExpression.Constructor is not null:
                    {
                        var parameterIndex = Array.FindIndex(
                            newExpression.Constructor.GetParameters(),
                            p => string.Equals(p.Name, node.Member.Name, StringComparison.OrdinalIgnoreCase));

                        return parameterIndex >= 0 ? Visit(newExpression.Arguments[parameterIndex]) : null;
                    }
                case ConditionalExpression conditional when IsNullDefault(conditional.IfTrue):
                    {
                        var member = Simplify(conditional.IfFalse, node);

                        if (member is null)
                        {
                            return null;
                        }

                        return Expression.Condition(conditional.Test, Expression.Default(member.Type), member);
                    }
                case UnaryExpression { NodeType: ExpressionType.Convert } unary:
                    return Simplify(unary.Operand, node);
                default:
                    return null;
            }
        }

        private static bool IsNullDefault(Expression expression)
        {
            return expression is DefaultExpression || expression is ConstantExpression { Value: null };
        }
    }
}