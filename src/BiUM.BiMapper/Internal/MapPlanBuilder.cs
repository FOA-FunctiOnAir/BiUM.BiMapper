using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;

namespace BiUM.BiMapper.Internal;

internal enum PlanMode
{
    Map = 0,
    Project = 1
}

internal sealed class MapPlanBuilder
{
    private static readonly ConcurrentDictionary<(Type Type, string Name), MemberInfo[]?> ChainCache = new();

    private static readonly MethodInfo ToStringMethod = typeof(object).GetMethod(nameof(ToString), Type.EmptyTypes)!;
    private static readonly MethodInfo ToListHelper = typeof(CollectionHelpers).GetMethod(nameof(CollectionHelpers.ToList))!;
    private static readonly MethodInfo ToArrayHelper = typeof(CollectionHelpers).GetMethod(nameof(CollectionHelpers.ToArray))!;
    private static readonly MethodInfo ToHashSetHelper = typeof(CollectionHelpers).GetMethod(nameof(CollectionHelpers.ToHashSet))!;
    private static readonly MethodInfo ToCollectionHelper = typeof(CollectionHelpers).GetMethod(nameof(CollectionHelpers.ToCollection))!;
    private static readonly MethodInfo ToDictionaryHelper = typeof(CollectionHelpers).GetMethod(nameof(CollectionHelpers.ToDictionary))!;
    private static readonly MethodInfo ParseEnumMethod = typeof(StringParsers).GetMethod(nameof(StringParsers.ParseEnum))!;
    private static readonly MethodInfo ChangeTypeMethod = typeof(StringParsers).GetMethod(nameof(StringParsers.ChangeType))!;
    private static readonly MethodInfo EnumerableSelect = typeof(Enumerable).GetMethods().First(m => m.Name == nameof(Enumerable.Select) && m.GetParameters()[1].ParameterType.GetGenericArguments().Length == 2);
    private static readonly MethodInfo EnumerableToList = typeof(Enumerable).GetMethod(nameof(Enumerable.ToList))!;
    private static readonly MethodInfo EnumerableToArray = typeof(Enumerable).GetMethod(nameof(Enumerable.ToArray))!;
    private static readonly MethodInfo EnumerableToHashSet = typeof(Enumerable).GetMethods().First(m => m.Name == nameof(Enumerable.ToHashSet) && m.GetParameters().Length == 1);
    private static readonly MethodInfo StringIsNullOrEmpty = typeof(string).GetMethod(nameof(string.IsNullOrEmpty), [typeof(string)])!;

    private readonly Mapper _mapper;
    private readonly MapperConfiguration _configuration;

    public MapPlanBuilder(Mapper mapper)
    {
        _mapper = mapper;
        _configuration = mapper.Configuration;
    }

    public Type? FindConfiguredSource(Type runtimeSourceType, Type destinationType)
    {
        for (var type = runtimeSourceType; type is not null; type = type.BaseType)
        {
            if (_configuration.TypeMaps.ContainsKey(new TypePair(type, destinationType)))
            {
                return type;
            }
        }

        foreach (var @interface in runtimeSourceType.GetInterfaces())
        {
            if (_configuration.TypeMaps.ContainsKey(new TypePair(@interface, destinationType)))
            {
                return @interface;
            }
        }

        return null;
    }

    public LambdaExpression BuildMap(TypePair pair)
    {
        var source = Expression.Parameter(pair.Source, "source");
        var destination = Expression.Parameter(pair.Destination, "destination");
        var delegateType = typeof(Func<,,>).MakeGenericType(pair.Source, pair.Destination, pair.Destination);

        _configuration.TypeMaps.TryGetValue(pair, out var typeMap);

        if (typeMap is null && IsCollectionPair(pair.Source, pair.Destination))
        {
            return Expression.Lambda(delegateType, ConvertValue(source, pair.Destination, null, PlanMode.Map, [pair]), source, destination);
        }

        EnsureMapAllowed(pair, typeMap);

        return Expression.Lambda(delegateType, BuildMapBlock(source, destination, pair, typeMap, [pair]), source, destination);
    }

    public LambdaExpression BuildObjectMap(TypePair pair)
    {
        var source = Expression.Parameter(typeof(object), "source");
        var typedSource = Expression.Convert(source, pair.Source);
        var delegateType = typeof(Func<,>).MakeGenericType(typeof(object), pair.Destination);

        _configuration.TypeMaps.TryGetValue(pair, out var typeMap);

        if (typeMap is null && IsCollectionPair(pair.Source, pair.Destination))
        {
            return Expression.Lambda(delegateType, ConvertValue(typedSource, pair.Destination, null, PlanMode.Map, [pair]), source);
        }

        EnsureMapAllowed(pair, typeMap);

        return Expression.Lambda(delegateType, BuildMapBlock(typedSource, Expression.Default(pair.Destination), pair, typeMap, [pair]), source);
    }

    private Expression BuildMapBlock(Expression sourceValue, Expression destinationValue, TypePair pair, TypeMapConfig? typeMap, HashSet<TypePair> visiting)
    {
        var variables = new List<ParameterExpression>();
        var body = new List<Expression>();

        if (sourceValue is not ParameterExpression source)
        {
            source = Expression.Variable(pair.Source, "nestedSource");

            variables.Add(source);
            body.Add(Expression.Assign(source, sourceValue));
        }

        var result = Expression.Variable(pair.Destination, "result");
        var returnLabel = Expression.Label(pair.Destination, "return");

        variables.Add(result);

        if (CanBeNull(pair.Source))
        {
            body.Add(Expression.IfThen(
                Expression.Equal(source, Expression.Constant(null, pair.Source)),
                Expression.Return(returnLabel, Expression.Default(pair.Destination))));
        }

        var construction = BuildConstruction(source, pair.Destination, typeMap, PlanMode.Map, visiting, out var constructorMembers);

        body.Add(Expression.Assign(
            result,
            pair.Destination.IsValueType || destinationValue is DefaultExpression ? construction : Expression.Coalesce(destinationValue, construction)));

        foreach (var member in TypeInfoCache.GetWritableMembers(pair.Destination))
        {
            if (constructorMembers.Contains(member.Name))
            {
                continue;
            }

            var value = ResolveMemberValue(source, member, typeMap, PlanMode.Map);

            if (value is null)
            {
                continue;
            }

            var memberType = TypeInfoCache.GetMemberType(member);
            var memberAccess = Expression.MakeMemberAccess(result, member);
            var existing = !TypeInfoCache.IsSimple(memberType) && CanRead(member) ? memberAccess : null;

            body.Add(Expression.Assign(memberAccess, ConvertValue(value, memberType, existing, PlanMode.Map, visiting)));
        }

        if (typeMap is not null)
        {
            foreach (var factory in _configuration.GlobalAfterMapExpressions)
            {
                var afterMapExpression = factory(pair.Source, pair.Destination);

                if (afterMapExpression is null)
                {
                    continue;
                }

                body.Add(ParameterReplacer.Replace(afterMapExpression, source, result));
            }
        }

        foreach (var afterMap in GetAfterMaps(pair, typeMap))
        {
            body.Add(Expression.Invoke(
                Expression.Constant(afterMap),
                Expression.Convert(source, typeof(object)),
                Expression.Convert(result, typeof(object))));
        }

        body.Add(Expression.Label(returnLabel, result));

        return Expression.Block(pair.Destination, variables, body);
    }

    public LambdaExpression BuildProjection(TypePair pair)
    {
        var source = Expression.Parameter(pair.Source, "source");
        var visiting = new HashSet<TypePair> { pair };

        _configuration.TypeMaps.TryGetValue(pair, out var typeMap);

        var body = BuildProjectionBody(source, pair.Destination, typeMap, visiting);

        return Expression.Lambda(typeof(Func<,>).MakeGenericType(pair.Source, pair.Destination), body, source);
    }

    private Expression BuildProjectionBody(Expression source, Type destinationType, TypeMapConfig? typeMap, HashSet<TypePair> visiting)
    {
        EnsureMapAllowed(new TypePair(source.Type, destinationType), typeMap);

        var construction = BuildConstruction(source, destinationType, typeMap, PlanMode.Project, visiting, out var constructorMembers);

        if (construction is not NewExpression newExpression)
        {
            return construction;
        }

        var bindings = new List<MemberBinding>();

        foreach (var member in TypeInfoCache.GetWritableMembers(destinationType))
        {
            if (constructorMembers.Contains(member.Name))
            {
                continue;
            }

            var value = ResolveMemberValue(source, member, typeMap, PlanMode.Project);

            if (value is null)
            {
                continue;
            }

            Expression converted;

            try
            {
                converted = ConvertValue(value, TypeInfoCache.GetMemberType(member), null, PlanMode.Project, visiting);
            }
            catch (BiMapperException)
            {
                continue;
            }

            bindings.Add(Expression.Bind(member, converted));
        }

        return bindings.Count == 0 ? newExpression : Expression.MemberInit(newExpression, bindings);
    }

    private static Expression? ResolveMemberValue(Expression source, MemberInfo member, TypeMapConfig? typeMap, PlanMode mode)
    {
        if (typeMap is not null && typeMap.Members.TryGetValue(member.Name, out var memberConfig))
        {
            if (memberConfig.Ignore || memberConfig.SourceExpression is null)
            {
                return null;
            }

            var mapped = ParameterReplacer.Replace(memberConfig.SourceExpression, source);

            if (mode == PlanMode.Project)
            {
                return mapped;
            }

            var nullSafe = NullSafeVisitor.Apply(mapped, source);

            return Expression.TryCatch(nullSafe, Expression.Catch(typeof(NullReferenceException), Expression.Default(nullSafe.Type)));
        }

        return ResolveByName(source, member.Name, mode);
    }

    private static Expression? ResolveByName(Expression source, string name, PlanMode mode)
    {
        var chain = ChainCache.GetOrAdd((source.Type, name), static key => ResolveChain(key.Type, key.Name, 0));

        if (chain is null)
        {
            return null;
        }

        return BuildChainAccess(source, chain, 0, mode);
    }

    private static Expression BuildChainAccess(Expression current, MemberInfo[] chain, int index, PlanMode mode)
    {
        var access = Expression.MakeMemberAccess(current, chain[index]);

        if (index == chain.Length - 1)
        {
            return access;
        }

        var inner = BuildChainAccess(access, chain, index + 1, mode);

        if (mode == PlanMode.Project || !CanBeNull(access.Type))
        {
            return inner;
        }

        return Expression.Condition(
            Expression.Equal(access, Expression.Constant(null, access.Type)),
            Expression.Default(inner.Type),
            inner);
    }

    private static MemberInfo[]? ResolveChain(Type type, string name, int depth)
    {
        var members = TypeInfoCache.GetReadableMembers(type);

        if (members.TryGetValue(name, out var direct))
        {
            return [direct];
        }

        if (depth >= 4)
        {
            return null;
        }

        foreach (var member in TypeInfoCache.GetReadableMembersByNameLength(type))
        {
            if (name.Length <= member.Name.Length || !name.StartsWith(member.Name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var memberType = TypeInfoCache.GetMemberType(member);

            if (TypeInfoCache.IsSimple(memberType) && memberType != typeof(string))
            {
                continue;
            }

            var rest = ResolveChain(memberType, name[member.Name.Length..], depth + 1);

            if (rest is not null)
            {
                return [member, .. rest];
            }
        }

        return null;
    }

    private Expression BuildConstruction(
        Expression source,
        Type destinationType,
        TypeMapConfig? typeMap,
        PlanMode mode,
        HashSet<TypePair>? visiting,
        out HashSet<string> constructorMembers)
    {
        constructorMembers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (destinationType.IsAbstract || destinationType.IsInterface)
        {
            throw new BiMapperException($"Cannot create an instance of abstract type or interface {destinationType.FullName}.");
        }

        var parameterless = destinationType.GetConstructor(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, Type.EmptyTypes);

        if (parameterless is not null || destinationType.IsValueType)
        {
            return parameterless is null ? Expression.New(destinationType) : Expression.New(parameterless);
        }

        foreach (var constructor in destinationType.GetConstructors().OrderByDescending(c => c.GetParameters().Length))
        {
            var arguments = new List<Expression>();

            foreach (var parameter in constructor.GetParameters())
            {
                var value = ResolveConstructorArgument(source, parameter, typeMap, mode);

                if (value is null)
                {
                    break;
                }

                arguments.Add(ConvertValue(value, parameter.ParameterType, null, mode, visiting));
            }

            if (arguments.Count != constructor.GetParameters().Length)
            {
                continue;
            }

            foreach (var parameter in constructor.GetParameters())
            {
                constructorMembers.Add(parameter.Name!);
            }

            return Expression.New(constructor, arguments);
        }

        throw new BiMapperException($"No usable constructor found for {destinationType.FullName}.");
    }

    private static Expression? ResolveConstructorArgument(Expression source, ParameterInfo parameter, TypeMapConfig? typeMap, PlanMode mode)
    {
        if (parameter.Name is null)
        {
            return null;
        }

        if (typeMap is not null && typeMap.Members.TryGetValue(parameter.Name, out var memberConfig))
        {
            return ResolveMemberValue(source, memberConfig.Member, typeMap, mode);
        }

        return ResolveByName(source, parameter.Name, mode);
    }

    private Expression ConvertValue(Expression value, Type destinationType, Expression? existing, PlanMode mode, HashSet<TypePair>? visiting)
    {
        var sourceType = value.Type;

        if (sourceType == destinationType && TypeInfoCache.IsSimple(sourceType))
        {
            return value;
        }

        var pair = new TypePair(sourceType, destinationType);

        if (_configuration.TypeMaps.ContainsKey(pair))
        {
            return NestedMap(value, destinationType, existing, mode, visiting);
        }

        if (mode == PlanMode.Project && destinationType.IsAssignableFrom(sourceType))
        {
            return EnsureType(value, destinationType);
        }

        if (IsCollectionPair(sourceType, destinationType))
        {
            return ConvertCollection(value, destinationType, mode, visiting);
        }

        if (destinationType.IsAssignableFrom(sourceType))
        {
            return sourceType == destinationType ? value : Expression.Convert(value, destinationType);
        }

        var destinationUnderlying = Nullable.GetUnderlyingType(destinationType);
        var sourceUnderlying = Nullable.GetUnderlyingType(sourceType);

        if (sourceUnderlying is not null)
        {
            var inner = ConvertValue(Expression.Property(value, "Value"), destinationUnderlying ?? destinationType, null, mode, visiting);

            if (mode == PlanMode.Project)
            {
                return Expression.Convert(inner, destinationType);
            }

            return Expression.Condition(
                Expression.Property(value, "HasValue"),
                EnsureType(inner, destinationType),
                Expression.Default(destinationType));
        }

        if (destinationUnderlying is not null)
        {
            var inner = EnsureType(ConvertValue(value, destinationUnderlying, null, mode, visiting), destinationType);

            if (mode == PlanMode.Map && CanBeNull(sourceType))
            {
                return Expression.Condition(
                    Expression.Equal(value, Expression.Constant(null, sourceType)),
                    Expression.Default(destinationType),
                    inner);
            }

            return inner;
        }

        if (destinationType == typeof(string))
        {
            var toString = Expression.Call(value, ToStringMethod);

            if (mode == PlanMode.Project || sourceType.IsValueType)
            {
                return toString;
            }

            return Expression.Condition(
                Expression.Equal(value, Expression.Constant(null, sourceType)),
                Expression.Constant(null, typeof(string)),
                toString);
        }

        if (sourceType.IsEnum && destinationType.IsEnum)
        {
            if (mode == PlanMode.Project || EnumsShareNamesAndValues(sourceType, destinationType))
            {
                return Expression.Convert(Expression.Convert(value, Enum.GetUnderlyingType(sourceType)), destinationType);
            }

            var converter = typeof(EnumConverter<,>).MakeGenericType(sourceType, destinationType).GetMethod("Convert")!;

            return Expression.Call(converter, value);
        }

        if (sourceType.IsEnum && IsNumeric(destinationType))
        {
            return Expression.Convert(Expression.Convert(value, Enum.GetUnderlyingType(sourceType)), destinationType);
        }

        if (IsNumeric(sourceType) && destinationType.IsEnum)
        {
            return Expression.Convert(Expression.Convert(value, Enum.GetUnderlyingType(destinationType)), destinationType);
        }

        if (sourceType == typeof(string) && mode == PlanMode.Map)
        {
            return ConvertFromString(value, destinationType);
        }

        if ((IsNumeric(sourceType) || sourceType == typeof(bool) || sourceType == typeof(char)) &&
            (IsNumeric(destinationType) || destinationType == typeof(bool) || destinationType == typeof(char)))
        {
            if (mode == PlanMode.Map)
            {
                var convertMethod = typeof(Convert).GetMethod("To" + destinationType.Name, [sourceType]);

                if (convertMethod is not null)
                {
                    return Expression.Call(convertMethod, value);
                }
            }

            return Expression.Convert(value, destinationType);
        }

        if (!TypeInfoCache.IsSimple(sourceType) && !TypeInfoCache.IsSimple(destinationType))
        {
            return NestedMap(value, destinationType, existing, mode, visiting);
        }

        try
        {
            return Expression.Convert(value, destinationType);
        }
        catch (InvalidOperationException ex)
        {
            throw new BiMapperException($"Cannot map {sourceType.FullName} to {destinationType.FullName}.", ex);
        }
    }

    private static Expression ConvertFromString(Expression value, Type destinationType)
    {
        if (destinationType.IsEnum)
        {
            return Expression.Call(ParseEnumMethod.MakeGenericMethod(destinationType), value);
        }

        Expression parsed;

        if (typeof(IConvertible).IsAssignableFrom(destinationType))
        {
            parsed = Expression.Convert(Expression.Call(ChangeTypeMethod, value, Expression.Constant(destinationType)), destinationType);
        }
        else
        {
            var parse = destinationType.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static, [typeof(string)])
                ?? throw new BiMapperException($"Cannot map {typeof(string).FullName} to {destinationType.FullName}.");

            parsed = Expression.Call(parse, value);
        }

        return Expression.Condition(
            Expression.Call(StringIsNullOrEmpty, value),
            Expression.Default(destinationType),
            parsed);
    }

    private Expression NestedMap(Expression value, Type destinationType, Expression? existing, PlanMode mode, HashSet<TypePair>? visiting)
    {
        var pair = new TypePair(value.Type, destinationType);

        _configuration.TypeMaps.TryGetValue(pair, out var typeMap);

        EnsureMapAllowed(pair, typeMap);

        if (mode == PlanMode.Map && visiting is not null && visiting.Count < 6 && visiting.Add(pair))
        {
            var block = BuildMapBlock(value, existing ?? Expression.Default(destinationType), pair, typeMap, visiting);

            visiting.Remove(pair);

            return block;
        }

        if (mode == PlanMode.Map)
        {
            var entry = _mapper.GetEntry(pair);

            return Expression.Call(
                Expression.Constant(entry),
                entry.GetType().GetMethod("Map")!,
                value,
                existing ?? Expression.Default(destinationType));
        }

        if (visiting is null || !visiting.Add(pair))
        {
            return Expression.Default(destinationType);
        }

        var body = BuildProjectionBody(value, destinationType, typeMap, visiting);

        visiting.Remove(pair);

        if (!CanBeNull(value.Type))
        {
            return body;
        }

        return Expression.Condition(
            Expression.Equal(value, Expression.Constant(null, value.Type)),
            Expression.Default(destinationType),
            EnsureType(body, destinationType));
    }

    private Expression ConvertCollection(Expression value, Type destinationType, PlanMode mode, HashSet<TypePair>? visiting)
    {
        var sourceType = value.Type;

        if (TypeInfoCache.IsDictionary(destinationType, out var destinationKey, out var destinationValue) &&
            TypeInfoCache.IsDictionary(sourceType, out var sourceKey, out var sourceValue) &&
            mode == PlanMode.Map &&
            destinationKey == sourceKey &&
            destinationType.IsAssignableFrom(typeof(Dictionary<,>).MakeGenericType(destinationKey, destinationValue)))
        {
            var valueMap = CompileElementMap(sourceValue, destinationValue);
            var pairsType = typeof(IEnumerable<>).MakeGenericType(typeof(KeyValuePair<,>).MakeGenericType(sourceKey, sourceValue));

            return EnsureType(
                Expression.Call(ToDictionaryHelper.MakeGenericMethod(sourceKey, sourceValue, destinationValue), Expression.Convert(value, pairsType), valueMap),
                destinationType);
        }

        var sourceElement = TypeInfoCache.GetEnumerableElementType(sourceType)!;
        var destinationElement = TypeInfoCache.GetEnumerableElementType(destinationType)!;
        var enumerableType = typeof(IEnumerable<>).MakeGenericType(sourceElement);
        var enumerable = sourceType == enumerableType ? value : Expression.Convert(value, enumerableType);

        if (mode == PlanMode.Project)
        {
            var element = Expression.Parameter(sourceElement, "item");
            var selector = Expression.Lambda(ConvertValue(element, destinationElement, null, PlanMode.Project, visiting), element);
            var selected = Expression.Call(EnumerableSelect.MakeGenericMethod(sourceElement, destinationElement), enumerable, selector);

            if (destinationType.IsArray)
            {
                return Expression.Call(EnumerableToArray.MakeGenericMethod(destinationElement), selected);
            }

            if (IsSetType(destinationType, destinationElement))
            {
                return EnsureType(Expression.Call(EnumerableToHashSet.MakeGenericMethod(destinationElement), selected), destinationType);
            }

            return EnsureType(Expression.Call(EnumerableToList.MakeGenericMethod(destinationElement), selected), destinationType);
        }

        var map = CompileElementMap(sourceElement, destinationElement);

        if (destinationType.IsArray)
        {
            return Expression.Call(ToArrayHelper.MakeGenericMethod(sourceElement, destinationElement), enumerable, map);
        }

        if (IsSetType(destinationType, destinationElement))
        {
            return EnsureType(Expression.Call(ToHashSetHelper.MakeGenericMethod(sourceElement, destinationElement), enumerable, map), destinationType);
        }

        if (destinationType.IsAssignableFrom(typeof(List<>).MakeGenericType(destinationElement)))
        {
            return EnsureType(Expression.Call(ToListHelper.MakeGenericMethod(sourceElement, destinationElement), enumerable, map), destinationType);
        }

        if (!destinationType.IsAbstract &&
            destinationType.GetConstructor(Type.EmptyTypes) is not null &&
            typeof(ICollection<>).MakeGenericType(destinationElement).IsAssignableFrom(destinationType))
        {
            return Expression.Call(ToCollectionHelper.MakeGenericMethod(sourceElement, destinationElement, destinationType), enumerable, map);
        }

        throw new BiMapperException($"Cannot map collection {sourceType.FullName} to {destinationType.FullName}.");
    }

    private ConstantExpression CompileElementMap(Type sourceElement, Type destinationElement)
    {
        var element = Expression.Parameter(sourceElement, "item");
        var body = ConvertValue(element, destinationElement, null, PlanMode.Map, []);
        var lambda = Expression.Lambda(typeof(Func<,>).MakeGenericType(sourceElement, destinationElement), body, element);

        return Expression.Constant(lambda.Compile());
    }

    private IEnumerable<Action<object, object>> GetAfterMaps(TypePair pair, TypeMapConfig? typeMap)
    {
        if (typeMap is null)
        {
            yield break;
        }

        foreach (var (predicate, afterMap) in _configuration.GlobalAfterMaps)
        {
            if (predicate(pair.Source, pair.Destination))
            {
                yield return afterMap;
            }
        }

        foreach (var afterMap in typeMap.AfterMaps)
        {
            yield return afterMap;
        }
    }

    private void EnsureMapAllowed(TypePair pair, TypeMapConfig? typeMap)
    {
        if (typeMap is null && !_configuration.AllowImplicitMaps)
        {
            throw new BiMapperException($"Missing map configuration for {pair.Source.FullName} -> {pair.Destination.FullName}.");
        }
    }

    private static bool IsCollectionPair(Type sourceType, Type destinationType)
    {
        return !TypeInfoCache.IsSimple(destinationType) &&
               TypeInfoCache.GetEnumerableElementType(destinationType) is not null &&
               TypeInfoCache.GetEnumerableElementType(sourceType) is not null;
    }

    private static bool EnumsShareNamesAndValues(Type sourceType, Type destinationType)
    {
        foreach (var name in Enum.GetNames(sourceType))
        {
            if (!Enum.IsDefined(destinationType, name))
            {
                return false;
            }

            var sourceValue = Convert.ToInt64(Enum.Parse(sourceType, name), System.Globalization.CultureInfo.InvariantCulture);
            var destinationValue = Convert.ToInt64(Enum.Parse(destinationType, name), System.Globalization.CultureInfo.InvariantCulture);

            if (sourceValue != destinationValue)
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsSetType(Type destinationType, Type element)
    {
        return destinationType == typeof(HashSet<>).MakeGenericType(element) || destinationType == typeof(ISet<>).MakeGenericType(element);
    }

    private static bool CanRead(MemberInfo member)
    {
        return member is FieldInfo || (member is PropertyInfo property && property.GetMethod is { IsPublic: true });
    }

    private static bool CanBeNull(Type type)
    {
        return !type.IsValueType || Nullable.GetUnderlyingType(type) is not null;
    }

    private static bool IsNumeric(Type type)
    {
        return Type.GetTypeCode(type) is TypeCode.Byte or TypeCode.SByte or TypeCode.Int16 or TypeCode.UInt16 or TypeCode.Int32 or TypeCode.UInt32
            or TypeCode.Int64 or TypeCode.UInt64 or TypeCode.Single or TypeCode.Double or TypeCode.Decimal;
    }

    private static Expression EnsureType(Expression expression, Type type)
    {
        return expression.Type == type ? expression : Expression.Convert(expression, type);
    }
}