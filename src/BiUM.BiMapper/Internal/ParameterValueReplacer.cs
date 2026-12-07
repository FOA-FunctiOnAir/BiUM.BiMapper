using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace BiUM.BiMapper.Internal;

internal sealed class ProjectionPlan
{
    public ProjectionPlan(LambdaExpression lambda)
    {
        Lambda = lambda;
        ClosureMembers = ClosureMemberCollector.Collect(lambda);
    }

    public LambdaExpression Lambda { get; }

    public IReadOnlySet<string> ClosureMembers { get; }

    public LambdaExpression Apply(object? parameters)
    {
        if (parameters is null || ClosureMembers.Count == 0)
        {
            return Lambda;
        }

        var values = ParameterReader.Read(parameters, ClosureMembers);

        if (values.Count == 0)
        {
            return Lambda;
        }

        return (LambdaExpression)new ParameterValueReplacer(values).Visit(Lambda);
    }
}

internal static class ParameterReader
{
    private static readonly ConcurrentDictionary<Type, (string Name, Func<object, object?> Getter)[]> Getters = new();

    public static Dictionary<string, object?> Read(object parameters, IReadOnlySet<string> names)
    {
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);

        if (parameters is IDictionary<string, object?> dictionary)
        {
            foreach (var pair in dictionary)
            {
                if (names.Contains(pair.Key))
                {
                    values[pair.Key] = pair.Value;
                }
            }

            return values;
        }

        foreach (var (name, getter) in Getters.GetOrAdd(parameters.GetType(), BuildGetters))
        {
            if (names.Contains(name))
            {
                values[name] = getter(parameters);
            }
        }

        return values;
    }

    private static (string Name, Func<object, object?> Getter)[] BuildGetters(Type type)
    {
        return [.. type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetMethod is not null && p.GetIndexParameters().Length == 0)
            .Select(p => (p.Name, CompileGetter(type, p)))];
    }

    private static Func<object, object?> CompileGetter(Type type, PropertyInfo property)
    {
        var instance = Expression.Parameter(typeof(object), "instance");
        var body = Expression.Convert(Expression.Property(Expression.Convert(instance, type), property), typeof(object));

        return Expression.Lambda<Func<object, object?>>(body, instance).Compile();
    }
}

internal sealed class ClosureMemberCollector : ExpressionVisitor
{
    private readonly HashSet<string> _names = new(StringComparer.Ordinal);

    public static IReadOnlySet<string> Collect(Expression expression)
    {
        var collector = new ClosureMemberCollector();

        collector.Visit(expression);

        return collector._names;
    }

    protected override Expression VisitMember(MemberExpression node)
    {
        if (node.Expression is ConstantExpression)
        {
            _names.Add(node.Member.Name);
        }

        return base.VisitMember(node);
    }
}

internal sealed class ParameterValueReplacer : ExpressionVisitor
{
    private static readonly ConcurrentDictionary<Type, (Type BoxType, FieldInfo ValueField, Func<object?, object> Create)> Boxes = new();

    private readonly Dictionary<string, object?> _values;

    public ParameterValueReplacer(Dictionary<string, object?> values)
    {
        _values = values;
    }

    protected override Expression VisitMember(MemberExpression node)
    {
        if (node.Expression is ConstantExpression && _values.TryGetValue(node.Member.Name, out var value))
        {
            var box = Boxes.GetOrAdd(node.Type, CreateBox);

            return Expression.Field(Expression.Constant(box.Create(value), box.BoxType), box.ValueField);
        }

        return base.VisitMember(node);
    }

    private static (Type BoxType, FieldInfo ValueField, Func<object?, object> Create) CreateBox(Type valueType)
    {
        var boxType = typeof(StrongBox<>).MakeGenericType(valueType);
        var constructor = boxType.GetConstructor([valueType])!;
        var value = Expression.Parameter(typeof(object), "value");
        var create = Expression.Lambda<Func<object?, object>>(
            Expression.Convert(Expression.New(constructor, Expression.Convert(value, valueType)), typeof(object)),
            value).Compile();

        return (boxType, boxType.GetField(nameof(StrongBox<object>.Value))!, create);
    }
}

internal sealed class ParameterReplacer : ExpressionVisitor
{
    private readonly ParameterExpression _parameter;
    private readonly Expression _replacement;

    private ParameterReplacer(ParameterExpression parameter, Expression replacement)
    {
        _parameter = parameter;
        _replacement = replacement;
    }

    public static Expression Replace(LambdaExpression lambda, Expression replacement)
    {
        return new ParameterReplacer(lambda.Parameters[0], replacement).Visit(lambda.Body);
    }

    public static Expression Replace(LambdaExpression lambda, Expression first, Expression second)
    {
        var body = new ParameterReplacer(lambda.Parameters[0], EnsureType(first, lambda.Parameters[0].Type)).Visit(lambda.Body);

        return new ParameterReplacer(lambda.Parameters[1], EnsureType(second, lambda.Parameters[1].Type)).Visit(body);
    }

    private static Expression EnsureType(Expression expression, Type type)
    {
        return expression.Type == type ? expression : Expression.Convert(expression, type);
    }

    protected override Expression VisitParameter(ParameterExpression node)
    {
        return node == _parameter ? _replacement : base.VisitParameter(node);
    }
}