using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Dynamic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;

namespace BiUM.BiMapper.Internal;

internal enum PlanMode
{
    Map = 0,
    Project = 1
}

internal sealed class PlanState
{
    public PlanState(PlanMode mode, ParameterExpression? context, ISet<string>? expansions = null, HashSet<TypePair>? visiting = null)
    {
        Mode = mode;
        Context = context;
        Expansions = expansions;
        Visiting = visiting ?? [];
    }

    public PlanMode Mode { get; }

    public ParameterExpression? Context { get; }

    public ISet<string>? Expansions { get; }

    public HashSet<TypePair> Visiting { get; }
}

internal sealed class MapPlanBuilder
{
    private static readonly MethodInfo ToStringMethod = typeof(object).GetMethod(nameof(ToString), Type.EmptyTypes)!;
    private static readonly MethodInfo ToListHelper = typeof(CollectionHelpers).GetMethod(nameof(CollectionHelpers.ToList))!;
    private static readonly MethodInfo ToArrayHelper = typeof(CollectionHelpers).GetMethod(nameof(CollectionHelpers.ToArray))!;
    private static readonly MethodInfo ToHashSetHelper = typeof(CollectionHelpers).GetMethod(nameof(CollectionHelpers.ToHashSet))!;
    private static readonly MethodInfo ToCollectionHelper = typeof(CollectionHelpers).GetMethod(nameof(CollectionHelpers.ToCollection))!;
    private static readonly MethodInfo ToDictionaryHelper = typeof(CollectionHelpers).GetMethod(nameof(CollectionHelpers.ToDictionary))!;
    private static readonly MethodInfo MergeIntoHelper = typeof(ObjectConverter).GetMethod(nameof(ObjectConverter.MergeInto))!;
    private static readonly MethodInfo ObjectConvertMethod = typeof(ObjectConverter).GetMethod(nameof(ObjectConverter.Convert))!;
    private static readonly MethodInfo DictionaryTryGetMethod = typeof(ObjectConverter).GetMethod(nameof(ObjectConverter.TryGetValue))!;
    private static readonly MethodInfo ParseEnumMethod = typeof(StringParsers).GetMethod(nameof(StringParsers.ParseEnum))!;
    private static readonly MethodInfo ChangeTypeMethod = typeof(StringParsers).GetMethod(nameof(StringParsers.ChangeType))!;
    private static readonly MethodInfo EnumerableSelect = typeof(Enumerable).GetMethods().First(m => m.Name == nameof(Enumerable.Select) && m.GetParameters()[1].ParameterType.GetGenericArguments().Length == 2);
    private static readonly MethodInfo EnumerableToList = typeof(Enumerable).GetMethod(nameof(Enumerable.ToList))!;
    private static readonly MethodInfo EnumerableToArray = typeof(Enumerable).GetMethod(nameof(Enumerable.ToArray))!;
    private static readonly MethodInfo EnumerableToHashSet = typeof(Enumerable).GetMethods().First(m => m.Name == nameof(Enumerable.ToHashSet) && m.GetParameters().Length == 1);
    private static readonly MethodInfo StringIsNullOrEmpty = typeof(string).GetMethod(nameof(string.IsNullOrEmpty), [typeof(string)])!;
    private static readonly MethodInfo GetServiceMethod = typeof(ResolutionContext).GetMethod(nameof(ResolutionContext.GetService), [typeof(Type)])!;
    private static readonly MethodInfo TryGetReferenceMethod = typeof(ResolutionContext).GetMethod(nameof(ResolutionContext.TryGetReference))!;
    private static readonly MethodInfo AddReferenceMethod = typeof(ResolutionContext).GetMethod(nameof(ResolutionContext.AddReference))!;
    private static readonly MethodInfo EnterMethod = typeof(ResolutionContext).GetMethod(nameof(ResolutionContext.Enter))!;
    private static readonly MethodInfo ExitMethod = typeof(ResolutionContext).GetMethod(nameof(ResolutionContext.Exit))!;
    private static readonly PropertyInfo DictionaryIndexer = typeof(IDictionary<string, object?>).GetProperty("Item")!;

    private readonly Mapper _mapper;
    private readonly MapperConfiguration _configuration;
    private readonly MapperConfigurationOptions _options;
    private readonly NameMatcher _matcher;
    private readonly ConcurrentDictionary<TypePair, bool> _requiresContext = new();
    private readonly ConcurrentDictionary<Type, bool> _cyclic = new();

    public MapPlanBuilder(Mapper mapper)
    {
        _mapper = mapper;
        _configuration = mapper.Configuration;
        _options = _configuration.Options;
        _matcher = new NameMatcher(_options);
    }

    public bool CanUseGeneratedMaps =>
        _matcher.IsDefault &&
        _options.AllowNullDestinationValues &&
        !_options.AllowNullCollections &&
        _options.ValueTransformers.Count == 0 &&
        _options.GlobalAfterMaps.Count == 0;

    public Type? FindConfiguredSource(Type runtimeSourceType, Type destinationType)
    {
        for (var type = runtimeSourceType; type is not null; type = type.BaseType)
        {
            if (_configuration.TryGetTypeMap(new TypePair(type, destinationType), out _))
            {
                return type;
            }
        }

        foreach (var @interface in runtimeSourceType.GetInterfaces())
        {
            if (_configuration.TryGetTypeMap(new TypePair(@interface, destinationType), out _))
            {
                return @interface;
            }
        }

        return null;
    }

    public bool RequiresContext(TypePair pair)
    {
        return _requiresContext.GetOrAdd(pair, static (key, builder) =>
        {
            builder._configuration.TryGetTypeMap(key, out var typeMap);

            if (typeMap is null)
            {
                return !TypeInfoCache.IsSimple(key.Destination) && builder.IsCyclic(key.Destination);
            }

            return typeMap.ConverterType is not null ||
                   typeMap.MaxDepth > 0 ||
                   (typeMap.PreserveReferences ?? builder.IsCyclic(key.Destination)) ||
                   typeMap.Members.Values.Any(m => m.RequiresContext);
        }, this);
    }

    public bool UsesPreserveReferences(TypePair pair, TypeMapConfig? typeMap)
    {
        if (typeMap is null)
        {
            return !TypeInfoCache.IsSimple(pair.Destination) && IsCyclic(pair.Destination);
        }

        return typeMap.PreserveReferences ?? IsCyclic(pair.Destination);
    }

    public LambdaExpression BuildMap(TypePair pair, bool withContext)
    {
        var source = Expression.Parameter(pair.Source, "source");
        var destination = Expression.Parameter(pair.Destination, "destination");
        var context = withContext ? Expression.Parameter(typeof(ResolutionContext), "context") : null;

        var state = new PlanState(PlanMode.Map, context);

        state.Visiting.Add(pair);

        var body = BuildMapBody(source, destination, pair, state);

        if (context is null)
        {
            return Expression.Lambda(typeof(Func<,,>).MakeGenericType(pair.Source, pair.Destination, pair.Destination), body, source, destination);
        }

        return Expression.Lambda(
            typeof(Func<,,,>).MakeGenericType(pair.Source, pair.Destination, typeof(ResolutionContext), pair.Destination),
            body,
            source,
            destination,
            context);
    }

    public LambdaExpression BuildObjectMap(TypePair pair)
    {
        var source = Expression.Parameter(typeof(object), "source");
        var state = new PlanState(PlanMode.Map, null);

        state.Visiting.Add(pair);

        var body = BuildMapBody(Expression.Convert(source, pair.Source), Expression.Default(pair.Destination), pair, state);

        return Expression.Lambda(typeof(Func<,>).MakeGenericType(typeof(object), pair.Destination), body, source);
    }

    public LambdaExpression? BuildAfterMapAction(TypePair pair)
    {
        _configuration.TryGetTypeMap(pair, out var typeMap);

        if (typeMap is null)
        {
            return null;
        }

        var source = Expression.Parameter(pair.Source, "source");
        var destination = Expression.Parameter(pair.Destination, "destination");
        var body = new List<Expression>();

        AddAfterMaps(body, pair, typeMap, source, destination);

        if (body.Count == 0)
        {
            return null;
        }

        return Expression.Lambda(typeof(Action<,>).MakeGenericType(pair.Source, pair.Destination), Expression.Block(body), source, destination);
    }

    public LambdaExpression BuildProjection(TypePair pair, ISet<string>? expansions)
    {
        var source = Expression.Parameter(pair.Source, "source");
        var state = new PlanState(PlanMode.Project, null, expansions);

        state.Visiting.Add(pair);

        _configuration.TryGetTypeMap(pair, out var typeMap);

        var body = BuildProjectionBody(source, pair.Destination, typeMap, state);

        return Expression.Lambda(typeof(Func<,>).MakeGenericType(pair.Source, pair.Destination), body, source);
    }

    public IEnumerable<string> GetUnmappedMembers(TypePair pair, TypeMapConfig typeMap)
    {
        if (typeMap.ConvertUsingExpression is not null || typeMap.ConverterType is not null || typeMap.MemberList == MemberList.None)
        {
            yield break;
        }

        var source = Expression.Parameter(pair.Source, "source");

        if (typeMap.MemberList == MemberList.Source)
        {
            var destinationNames = TypeInfoCache.GetWritableMembers(pair.Destination).Select(m => m.Name).ToList();

            foreach (var sourceMember in TypeInfoCache.GetReadableMembers(pair.Source).Values)
            {
                if (!destinationNames.Any(d => d.StartsWith(sourceMember.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    yield return sourceMember.Name;
                }
            }

            yield break;
        }

        var constructorMembers = GetConstructorMemberNames(pair, typeMap);

        foreach (var member in TypeInfoCache.GetWritableMembers(pair.Destination))
        {
            if (!_matcher.ShouldMapDestination(member) || constructorMembers.Contains(member.Name))
            {
                continue;
            }

            var config = GetMemberConfig(typeMap, member);

            if (config is not null && (config.Ignore || config.SourceExpression is not null || config.SourceMemberName is not null || config.RequiresContext))
            {
                continue;
            }

            if (typeMap.Paths.Any(p => string.Equals(p.Chain[0].Name, member.Name, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            if (ResolveByName(source, member.Name, typeMap, new PlanState(PlanMode.Project, null)) is not null)
            {
                continue;
            }

            if (typeMap.ReverseMapFromConfig && CanUnflatten(pair.Source, member))
            {
                continue;
            }

            yield return member.Name;
        }
    }

    private HashSet<string> GetConstructorMemberNames(TypePair pair, TypeMapConfig typeMap)
    {
        try
        {
            BuildConstruction(Expression.Parameter(pair.Source, "source"), pair.Destination, typeMap, new PlanState(PlanMode.Project, null), out var members);

            return members;
        }
        catch (BiMapperException)
        {
            return [];
        }
    }

    private Expression BuildMapBody(Expression sourceValue, Expression destinationValue, TypePair pair, PlanState state)
    {
        _configuration.TryGetTypeMap(pair, out var typeMap);

        var isDictionaryPair =
            (IsStringObjectDictionary(pair.Source) && IsComplexObject(pair.Destination)) ||
            (IsComplexObject(pair.Source) && IsStringObjectDictionaryTarget(pair.Destination));

        if (typeMap is null && (isDictionaryPair || IsCollectionPair(pair.Source, pair.Destination)))
        {
            return ConvertValue(sourceValue, pair.Destination, destinationValue is DefaultExpression ? null : destinationValue, state, null);
        }

        EnsureMapAllowed(pair, typeMap);

        return BuildMapBlock(sourceValue, destinationValue, pair, typeMap, state);
    }

    private Expression BuildMapBlock(Expression sourceValue, Expression destinationValue, TypePair pair, TypeMapConfig? typeMap, PlanState state)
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
            Expression nullResult = Expression.Default(pair.Destination);

            if (!_options.AllowNullDestinationValues && !pair.Destination.IsValueType && pair.Destination.GetConstructor(Type.EmptyTypes) is not null)
            {
                nullResult = Expression.New(pair.Destination);
            }

            body.Add(Expression.IfThen(
                Expression.Equal(source, Expression.Constant(null, pair.Source)),
                Expression.Return(returnLabel, nullResult)));
        }

        if (typeMap is not null)
        {
            foreach (var include in typeMap.Includes.OrderByDescending(i => InheritanceDepth(i.Source)))
            {
                var derivedDestination = Expression.TypeAs(destinationValue, include.Destination);

                body.Add(Expression.IfThen(
                    Expression.TypeIs(source, include.Source),
                    Expression.Return(
                        returnLabel,
                        Expression.Convert(
                            EntryCall(Expression.Convert(source, include.Source), include, derivedDestination, state),
                            pair.Destination))));
            }

            if (typeMap.ConvertUsingExpression is not null)
            {
                body.Add(Expression.Return(returnLabel, ParameterReplacer.Replace(typeMap.ConvertUsingExpression, source)));
                body.Add(Expression.Label(returnLabel, Expression.Default(pair.Destination)));

                return Expression.Block(pair.Destination, variables, body);
            }

            if (typeMap.ConverterType is not null && state.Context is not null)
            {
                var converterInterface = typeof(ITypeConverter<,>).MakeGenericType(pair.Source, pair.Destination);
                var converter = Expression.Convert(Expression.Call(state.Context, GetServiceMethod, Expression.Constant(typeMap.ConverterType)), converterInterface);

                body.Add(Expression.Return(
                    returnLabel,
                    Expression.Call(converter, converterInterface.GetMethod("Convert")!, source, EnsureType(destinationValue, pair.Destination), state.Context)));
                body.Add(Expression.Label(returnLabel, Expression.Default(pair.Destination)));

                return Expression.Block(pair.Destination, variables, body);
            }
        }

        var preserveReferences = state.Context is not null && !pair.Source.IsValueType && UsesPreserveReferences(pair, typeMap);

        if (preserveReferences)
        {
            var cached = Expression.Variable(typeof(object), "cached");

            variables.Add(cached);
            body.Add(Expression.IfThen(
                Expression.Call(state.Context!, TryGetReferenceMethod, source, Expression.Constant(pair.Destination), cached),
                Expression.Return(returnLabel, Expression.Convert(cached, pair.Destination))));
        }

        var maxDepth = typeMap?.MaxDepth ?? 0;

        if (maxDepth > 0 && state.Context is not null)
        {
            body.Add(Expression.IfThen(
                Expression.Not(Expression.Call(state.Context, EnterMethod, Expression.Constant(maxDepth))),
                Expression.Block(
                    Expression.Call(state.Context, ExitMethod),
                    Expression.Return(returnLabel, Expression.Default(pair.Destination)))));
        }

        var construction = BuildConstruction(source, pair.Destination, typeMap, state, out var constructorMembers);

        body.Add(Expression.Assign(
            result,
            pair.Destination.IsValueType || destinationValue is DefaultExpression ? construction : Expression.Coalesce(destinationValue, construction)));

        if (preserveReferences)
        {
            body.Add(Expression.Call(state.Context!, AddReferenceMethod, source, Expression.Constant(pair.Destination), Expression.Convert(result, typeof(object))));
        }

        if (typeMap is not null)
        {
            foreach (var beforeMap in typeMap.BeforeMaps)
            {
                body.Add(Expression.Invoke(Expression.Constant(beforeMap), Expression.Convert(source, typeof(object)), Expression.Convert(result, typeof(object))));
            }
        }

        foreach (var member in TypeInfoCache.GetWritableMembers(pair.Destination))
        {
            if (constructorMembers.Contains(member.Name) || !_matcher.ShouldMapDestination(member))
            {
                continue;
            }

            var assignment = BuildMemberAssignment(source, result, member, pair, typeMap, state);

            if (assignment is not null)
            {
                body.Add(assignment);
            }
        }

        if (typeMap is not null)
        {
            foreach (var path in typeMap.Paths)
            {
                if (!path.Ignore && path.SourceExpression is not null)
                {
                    body.Add(BuildPathAssignment(source, result, path, state));
                }
            }

            AddAfterMaps(body, pair, typeMap, source, result);
        }

        if (maxDepth > 0 && state.Context is not null)
        {
            body.Add(Expression.Call(state.Context, ExitMethod));
        }

        body.Add(Expression.Label(returnLabel, result));

        return Expression.Block(pair.Destination, variables, body);
    }

    private void AddAfterMaps(List<Expression> body, TypePair pair, TypeMapConfig typeMap, Expression source, Expression result)
    {
        foreach (var factory in _configuration.GlobalAfterMapExpressions)
        {
            var afterMapExpression = factory(pair.Source, pair.Destination);

            if (afterMapExpression is not null)
            {
                body.Add(ParameterReplacer.Replace(afterMapExpression, source, result));
            }
        }

        foreach (var (predicate, afterMap) in _configuration.GlobalAfterMaps)
        {
            if (predicate(pair.Source, pair.Destination))
            {
                body.Add(Expression.Invoke(Expression.Constant(afterMap), Expression.Convert(source, typeof(object)), Expression.Convert(result, typeof(object))));
            }
        }

        foreach (var afterMap in typeMap.AfterMaps)
        {
            body.Add(Expression.Invoke(Expression.Constant(afterMap), Expression.Convert(source, typeof(object)), Expression.Convert(result, typeof(object))));
        }
    }

    private Expression? BuildMemberAssignment(ParameterExpression source, ParameterExpression result, MemberInfo member, TypePair pair, TypeMapConfig? typeMap, PlanState state)
    {
        var config = GetMemberConfig(typeMap, member);

        if (config?.Ignore == true)
        {
            return null;
        }

        var memberType = TypeInfoCache.GetMemberType(member);
        var memberAccess = Expression.MakeMemberAccess(result, member);
        var canRead = CanRead(member);
        Expression? converted;

        if (config?.ContextResolver is not null)
        {
            if (state.Context is null)
            {
                return null;
            }

            converted = Expression.Invoke(
                Expression.Constant(config.ContextResolver),
                source,
                result,
                canRead ? memberAccess : Expression.Default(memberType),
                state.Context);
        }
        else if (config?.ResolverType is not null)
        {
            if (state.Context is null)
            {
                return null;
            }

            converted = BuildResolverCall(source, result, memberAccess, memberType, canRead, config, state.Context);
        }
        else if (config?.ValueConverterType is not null && config.ValueConverterSourceMember is not null)
        {
            if (state.Context is null)
            {
                return null;
            }

            var sourceMember = InlineMapFrom(config.ValueConverterSourceMember, source, state);
            var converterInterface = typeof(IValueConverter<,>).MakeGenericType(sourceMember.Type, memberType);
            var converter = Expression.Convert(Expression.Call(state.Context, GetServiceMethod, Expression.Constant(config.ValueConverterType)), converterInterface);

            converted = Expression.Call(converter, converterInterface.GetMethod("Convert")!, sourceMember, state.Context);
        }
        else
        {
            var value = ResolveSourceValue(source, member, typeMap, config, state);

            if (value is null)
            {
                if (typeMap?.ReverseMapFromConfig == true)
                {
                    return BuildUnflattenAssignment(source, result, member, state);
                }

                return null;
            }

            var existing = (config?.UseDestinationValue == true || !TypeInfoCache.IsSimple(memberType)) && canRead ? memberAccess : null;

            if (config?.UseDestinationValue == true && existing is not null && TryBuildMergeInto(value, existing, memberType, out var merged))
            {
                converted = merged;
            }
            else
            {
                converted = ConvertValue(value, memberType, existing, state, typeMap);
            }

            if (config?.HasNullSubstitute == true && CanBeNull(value.Type))
            {
                converted = Expression.Condition(
                    Expression.Equal(value, Expression.Constant(null, value.Type)),
                    Expression.Convert(Expression.Constant(config.NullSubstitute, typeof(object)), memberType),
                    converted);
            }
        }

        converted = ApplyTransforms(converted, memberType, typeMap);

        Expression assignment = Expression.Assign(memberAccess, EnsureType(converted, memberType));

        if (config?.Condition is not null)
        {
            assignment = Expression.IfThen(InlineCondition(config.Condition, source, result), assignment);
        }

        if (config?.PreCondition is not null)
        {
            assignment = Expression.IfThen(ParameterReplacer.Replace(config.PreCondition, source), assignment);
        }

        return assignment;
    }

    private static Expression InlineCondition(LambdaExpression condition, Expression source, Expression result)
    {
        return condition.Parameters.Count == 1
            ? ParameterReplacer.Replace(condition, source)
            : ParameterReplacer.Replace(condition, source, result);
    }

    private static Expression BuildResolverCall(
        Expression source,
        Expression result,
        Expression memberAccess,
        Type memberType,
        bool canRead,
        MemberConfig config,
        ParameterExpression context)
    {
        var resolverType = config.ResolverType!;
        var currentValue = canRead ? memberAccess : Expression.Default(memberType);

        if (config.ResolverSourceMember is not null)
        {
            var sourceMember = ParameterReplacer.Replace(config.ResolverSourceMember, source);
            var memberResolver = resolverType.GetInterfaces().First(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IMemberValueResolver<,,,>));
            var instance = Expression.Convert(Expression.Call(context, GetServiceMethod, Expression.Constant(resolverType)), memberResolver);
            var arguments = memberResolver.GetGenericArguments();

            return Expression.Call(
                instance,
                memberResolver.GetMethod("Resolve")!,
                EnsureType(source, arguments[0]),
                EnsureType(result, arguments[1]),
                EnsureType(sourceMember, arguments[2]),
                EnsureType(currentValue, arguments[3]),
                context);
        }

        var valueResolver = resolverType.GetInterfaces().First(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IValueResolver<,,>));
        var resolver = Expression.Convert(Expression.Call(context, GetServiceMethod, Expression.Constant(resolverType)), valueResolver);
        var resolverArguments = valueResolver.GetGenericArguments();

        return Expression.Call(
            resolver,
            valueResolver.GetMethod("Resolve")!,
            EnsureType(source, resolverArguments[0]),
            EnsureType(result, resolverArguments[1]),
            EnsureType(currentValue, resolverArguments[2]),
            context);
    }

    private Expression? ResolveSourceValue(Expression source, MemberInfo member, TypeMapConfig? typeMap, MemberConfig? config, PlanState state)
    {
        if (config?.SourceExpression is not null)
        {
            return InlineMapFrom(config.SourceExpression, source, state);
        }

        if (config?.SourceMemberName is not null)
        {
            return ResolveByName(source, config.SourceMemberName, typeMap, state);
        }

        return ResolveByName(source, member.Name, typeMap, state);
    }

    private static Expression InlineMapFrom(LambdaExpression lambda, Expression source, PlanState state)
    {
        var mapped = ParameterReplacer.Replace(lambda, source);

        if (state.Mode == PlanMode.Project)
        {
            return mapped;
        }

        var nullSafe = NullSafeVisitor.Apply(mapped, source);

        return Expression.TryCatch(nullSafe, Expression.Catch(typeof(NullReferenceException), Expression.Default(nullSafe.Type)));
    }

    private Expression? ResolveByName(Expression source, string name, TypeMapConfig? typeMap, PlanState state)
    {
        if (IsStringObjectDictionary(source.Type))
        {
            return null;
        }

        var chain = _matcher.ResolveChain(source.Type, name);

        if (chain is not null)
        {
            return BuildChainAccess(source, chain, 0, state.Mode);
        }

        if (typeMap is null)
        {
            return null;
        }

        foreach (var includeMember in typeMap.IncludeMembers)
        {
            var child = ParameterReplacer.Replace(includeMember, source);

            if (child is UnaryExpression { NodeType: ExpressionType.Convert } unary && unary.Type == typeof(object))
            {
                child = unary.Operand;
            }

            var childChain = _matcher.ResolveChain(child.Type, name);

            if (childChain is null)
            {
                continue;
            }

            var access = BuildChainAccess(child, childChain, 0, state.Mode);

            if (state.Mode == PlanMode.Project || !CanBeNull(child.Type))
            {
                return access;
            }

            return Expression.Condition(Expression.Equal(child, Expression.Constant(null, child.Type)), Expression.Default(access.Type), access);
        }

        return null;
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

    private static bool CanUnflatten(Type sourceType, MemberInfo member)
    {
        var memberType = TypeInfoCache.GetMemberType(member);

        if (TypeInfoCache.IsSimple(memberType) || TypeInfoCache.GetEnumerableElementType(memberType) is not null)
        {
            return false;
        }

        var sourceMembers = TypeInfoCache.GetReadableMembers(sourceType);

        return TypeInfoCache.GetWritableMembers(memberType).Any(m => sourceMembers.ContainsKey(member.Name + m.Name));
    }

    private Expression? BuildUnflattenAssignment(ParameterExpression source, ParameterExpression result, MemberInfo member, PlanState state)
    {
        if (state.Mode != PlanMode.Map || !CanUnflatten(source.Type, member))
        {
            return null;
        }

        var memberType = TypeInfoCache.GetMemberType(member);
        var parameterless = memberType.GetConstructor(Type.EmptyTypes);

        if (parameterless is null)
        {
            return null;
        }

        var nested = Expression.Variable(memberType, "unflattened");
        var memberAccess = Expression.MakeMemberAccess(result, member);
        var sourceMembers = TypeInfoCache.GetReadableMembers(source.Type);
        var statements = new List<Expression>
        {
            Expression.Assign(nested, CanRead(member) ? Expression.Coalesce(memberAccess, Expression.New(parameterless)) : Expression.New(parameterless))
        };

        foreach (var nestedMember in TypeInfoCache.GetWritableMembers(memberType))
        {
            if (!sourceMembers.TryGetValue(member.Name + nestedMember.Name, out var sourceMember))
            {
                continue;
            }

            statements.Add(Expression.Assign(
                Expression.MakeMemberAccess(nested, nestedMember),
                EnsureType(ConvertValue(Expression.MakeMemberAccess(source, sourceMember), TypeInfoCache.GetMemberType(nestedMember), null, state, null), TypeInfoCache.GetMemberType(nestedMember))));
        }

        statements.Add(Expression.Assign(memberAccess, nested));

        return Expression.Block([nested], statements);
    }

    private Expression BuildPathAssignment(ParameterExpression source, ParameterExpression result, PathConfig path, PlanState state)
    {
        var statements = new List<Expression>();
        Expression current = result;

        for (var i = 0; i < path.Chain.Count - 1; i++)
        {
            var link = path.Chain[i];
            var linkType = TypeInfoCache.GetMemberType(link);
            var access = Expression.MakeMemberAccess(current, link);
            var constructor = linkType.GetConstructor(Type.EmptyTypes)
                ?? throw new BiMapperException($"Path member '{path.Key}' needs a parameterless constructor on {linkType.FullName}.");

            statements.Add(Expression.IfThen(Expression.Equal(access, Expression.Constant(null, linkType)), Expression.Assign(access, Expression.New(constructor))));

            current = access;
        }

        var last = path.Chain[^1];
        var lastType = TypeInfoCache.GetMemberType(last);
        var value = InlineMapFrom(path.SourceExpression!, source, state);

        statements.Add(Expression.Assign(Expression.MakeMemberAccess(current, last), EnsureType(ConvertValue(value, lastType, null, state, null), lastType)));

        return Expression.Block(statements);
    }

    private Expression BuildProjectionBody(Expression source, Type destinationType, TypeMapConfig? typeMap, PlanState state)
    {
        EnsureMapAllowed(new TypePair(source.Type, destinationType), typeMap);

        if (typeMap?.ConvertUsingExpression is not null)
        {
            return ParameterReplacer.Replace(typeMap.ConvertUsingExpression, source);
        }

        var construction = BuildConstruction(source, destinationType, typeMap, state, out var constructorMembers);
        NewExpression newExpression;
        var bindings = new List<MemberBinding>();

        if (construction is NewExpression constructed)
        {
            newExpression = constructed;
        }
        else if (construction is MemberInitExpression memberInit)
        {
            newExpression = memberInit.NewExpression;
            bindings.AddRange(memberInit.Bindings);
        }
        else
        {
            return construction;
        }

        foreach (var member in TypeInfoCache.GetWritableMembers(destinationType))
        {
            if (constructorMembers.Contains(member.Name) || !_matcher.ShouldMapDestination(member) || bindings.Any(b => b.Member.Name == member.Name))
            {
                continue;
            }

            var config = GetMemberConfig(typeMap, member);

            if (config?.Ignore == true || config?.RequiresContext == true)
            {
                continue;
            }

            if (config?.ExplicitExpansion == true && (state.Expansions is null || !state.Expansions.Contains(member.Name)))
            {
                continue;
            }

            var value = ResolveSourceValue(source, member, typeMap, config, state);

            if (value is null)
            {
                continue;
            }

            var memberType = TypeInfoCache.GetMemberType(member);
            Expression converted;

            try
            {
                converted = EnsureType(ConvertValue(value, memberType, null, state, typeMap), memberType);
            }
            catch (BiMapperException)
            {
                continue;
            }

            if (config?.HasNullSubstitute == true && CanBeNull(value.Type))
            {
                converted = Expression.Condition(
                    Expression.Equal(value, Expression.Constant(null, value.Type)),
                    Expression.Convert(Expression.Constant(config.NullSubstitute, typeof(object)), memberType),
                    converted);
            }

            converted = EnsureType(ApplyTransforms(converted, memberType, typeMap), memberType);

            var condition = config?.PreCondition is not null
                ? ParameterReplacer.Replace(config.PreCondition, source)
                : config?.Condition is { Parameters.Count: 1 }
                    ? ParameterReplacer.Replace(config.Condition, source)
                    : null;

            if (condition is not null)
            {
                converted = Expression.Condition(condition, converted, Expression.Default(memberType));
            }

            bindings.Add(Expression.Bind(member, converted));
        }

        Expression body = bindings.Count == 0 ? newExpression : Expression.MemberInit(newExpression, bindings);

        if (typeMap is null)
        {
            return body;
        }

        foreach (var include in typeMap.Includes.OrderBy(i => InheritanceDepth(i.Source)))
        {
            if (!state.Visiting.Add(include))
            {
                continue;
            }

            _configuration.TryGetTypeMap(include, out var derivedMap);

            var derivedBody = BuildProjectionBody(Expression.Convert(source, include.Source), include.Destination, derivedMap, state);

            state.Visiting.Remove(include);

            body = Expression.Condition(Expression.TypeIs(source, include.Source), Expression.Convert(derivedBody, destinationType), body);
        }

        return body;
    }

    private Expression BuildConstruction(Expression source, Type destinationType, TypeMapConfig? typeMap, PlanState state, out HashSet<string> constructorMembers)
    {
        constructorMembers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (typeMap?.ConstructUsingExpression is not null)
        {
            return ParameterReplacer.Replace(typeMap.ConstructUsingExpression, source);
        }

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
                var value = ResolveConstructorArgument(source, parameter, typeMap, state);

                if (value is null)
                {
                    break;
                }

                arguments.Add(EnsureType(ConvertValue(value, parameter.ParameterType, null, state, typeMap), parameter.ParameterType));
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

    private Expression? ResolveConstructorArgument(Expression source, ParameterInfo parameter, TypeMapConfig? typeMap, PlanState state)
    {
        if (parameter.Name is null)
        {
            return null;
        }

        if (typeMap is not null && typeMap.ConstructorParameters.TryGetValue(parameter.Name, out var parameterSource))
        {
            return InlineMapFrom(parameterSource, source, state);
        }

        if (typeMap is not null && typeMap.Members.TryGetValue(parameter.Name, out var memberConfig) && !memberConfig.Ignore)
        {
            return ResolveSourceValue(source, memberConfig.Member, typeMap, memberConfig, state);
        }

        return ResolveByName(source, parameter.Name, typeMap, state);
    }

    private Expression ConvertValue(Expression value, Type destinationType, Expression? existing, PlanState state, TypeMapConfig? owner)
    {
        var sourceType = value.Type;
        var mode = state.Mode;

        if (sourceType == destinationType && TypeInfoCache.IsSimple(sourceType))
        {
            return value;
        }

        var pair = new TypePair(sourceType, destinationType);

        if (_configuration.TryGetTypeMap(pair, out _))
        {
            return NestedMap(value, destinationType, existing, state);
        }

        if (mode == PlanMode.Project && destinationType.IsAssignableFrom(sourceType))
        {
            return EnsureType(value, destinationType);
        }

        if (mode == PlanMode.Map && IsStringObjectDictionary(sourceType) && IsComplexObject(destinationType))
        {
            return BuildFromDictionary(value, destinationType, state);
        }

        if (mode == PlanMode.Map && IsComplexObject(sourceType) && IsStringObjectDictionaryTarget(destinationType))
        {
            return BuildToDictionary(value, destinationType, state);
        }

        if (IsCollectionPair(sourceType, destinationType))
        {
            return ConvertCollection(value, destinationType, state);
        }

        if (destinationType.IsAssignableFrom(sourceType))
        {
            return sourceType == destinationType ? value : Expression.Convert(value, destinationType);
        }

        var destinationUnderlying = Nullable.GetUnderlyingType(destinationType);
        var sourceUnderlying = Nullable.GetUnderlyingType(sourceType);

        if (sourceUnderlying is not null)
        {
            var inner = ConvertValue(Expression.Property(value, "Value"), destinationUnderlying ?? destinationType, null, state, owner);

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
            var inner = EnsureType(ConvertValue(value, destinationUnderlying, null, state, owner), destinationType);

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

        if (sourceType == typeof(object) && mode == PlanMode.Map)
        {
            return Expression.Call(ObjectConvertMethod.MakeGenericMethod(destinationType), value);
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
            return NestedMap(value, destinationType, existing, state);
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

    private Expression ApplyTransforms(Expression value, Type memberType, TypeMapConfig? typeMap)
    {
        var result = value;

        if (typeMap is not null)
        {
            foreach (var transformer in typeMap.ValueTransformers)
            {
                if (transformer.Parameters[0].Type == memberType)
                {
                    result = ParameterReplacer.Replace(transformer, EnsureType(result, memberType));
                }
            }
        }

        foreach (var transformer in _options.ValueTransformers)
        {
            if (transformer.Parameters[0].Type == memberType)
            {
                result = ParameterReplacer.Replace(transformer, EnsureType(result, memberType));
            }
        }

        return result;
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

    private Expression NestedMap(Expression value, Type destinationType, Expression? existing, PlanState state)
    {
        var pair = new TypePair(value.Type, destinationType);

        _configuration.TryGetTypeMap(pair, out var typeMap);

        EnsureMapAllowed(pair, typeMap);

        if (state.Mode == PlanMode.Map)
        {
            var canInline = state.Visiting.Count < 6 &&
                            !state.Visiting.Contains(pair) &&
                            (state.Context is not null || !RequiresContext(pair)) &&
                            !(state.Context is not null && UsesPreserveReferences(pair, typeMap));

            if (canInline)
            {
                state.Visiting.Add(pair);

                var block = BuildMapBlock(value, existing ?? Expression.Default(destinationType), pair, typeMap, state);

                state.Visiting.Remove(pair);

                return block;
            }

            return EntryCall(value, pair, existing ?? Expression.Default(destinationType), state);
        }

        if (!state.Visiting.Add(pair))
        {
            return Expression.Default(destinationType);
        }

        var body = BuildProjectionBody(value, destinationType, typeMap, state);

        state.Visiting.Remove(pair);

        if (!CanBeNull(value.Type))
        {
            return body;
        }

        return Expression.Condition(
            Expression.Equal(value, Expression.Constant(null, value.Type)),
            Expression.Default(destinationType),
            EnsureType(body, destinationType));
    }

    private Expression EntryCall(Expression value, TypePair pair, Expression existing, PlanState state)
    {
        var entry = _mapper.GetEntry(pair);
        var entryType = entry.GetType();

        if (state.Context is not null)
        {
            return Expression.Call(Expression.Constant(entry), entryType.GetMethod("MapWithContext")!, value, EnsureType(existing, pair.Destination), state.Context);
        }

        return Expression.Call(Expression.Constant(entry), entryType.GetMethod("Map")!, value, EnsureType(existing, pair.Destination));
    }

    private static Expression BuildFromDictionary(Expression value, Type destinationType, PlanState state)
    {
        var dictionary = Expression.Variable(typeof(IDictionary<string, object?>), "dictionary");
        var result = Expression.Variable(destinationType, "fromDictionary");
        var slot = Expression.Variable(typeof(object), "slot");
        var constructor = destinationType.GetConstructor(Type.EmptyTypes)
            ?? throw new BiMapperException($"{destinationType.FullName} needs a parameterless constructor to be mapped from a dictionary.");

        var statements = new List<Expression>
        {
            Expression.Assign(dictionary, Expression.Convert(value, typeof(IDictionary<string, object?>))),
            Expression.Assign(result, Expression.New(constructor))
        };

        foreach (var member in TypeInfoCache.GetWritableMembers(destinationType))
        {
            var memberType = TypeInfoCache.GetMemberType(member);

            statements.Add(Expression.IfThen(
                Expression.Call(DictionaryTryGetMethod, dictionary, Expression.Constant(member.Name), slot),
                Expression.Assign(Expression.MakeMemberAccess(result, member), Expression.Call(ObjectConvertMethod.MakeGenericMethod(memberType), slot))));
        }

        statements.Add(result);

        var block = Expression.Block(destinationType, [dictionary, result, slot], statements);

        return Expression.Condition(Expression.Equal(value, Expression.Constant(null, value.Type)), Expression.Default(destinationType), block);
    }

    private static Expression BuildToDictionary(Expression value, Type destinationType, PlanState state)
    {
        var concreteType = destinationType == typeof(ExpandoObject) ? typeof(ExpandoObject) : typeof(Dictionary<string, object?>);
        var dictionary = Expression.Variable(typeof(IDictionary<string, object?>), "toDictionary");
        var source = Expression.Variable(value.Type, "dictionarySource");

        var statements = new List<Expression>
        {
            Expression.Assign(source, value),
            Expression.Assign(dictionary, Expression.Convert(Expression.New(concreteType), typeof(IDictionary<string, object?>)))
        };

        foreach (var member in TypeInfoCache.GetReadableMembers(value.Type).Values)
        {
            statements.Add(Expression.Assign(
                Expression.Property(dictionary, DictionaryIndexer, Expression.Constant(member.Name)),
                Expression.Convert(Expression.MakeMemberAccess(source, member), typeof(object))));
        }

        statements.Add(Expression.Convert(dictionary, destinationType));

        var block = Expression.Block(destinationType, [dictionary, source], statements);

        return Expression.Condition(Expression.Equal(value, Expression.Constant(null, value.Type)), Expression.Default(destinationType), block);
    }

    private bool TryBuildMergeInto(Expression value, Expression existing, Type memberType, out Expression merged)
    {
        merged = null!;

        var sourceElement = TypeInfoCache.GetEnumerableElementType(value.Type);
        var destinationElement = TypeInfoCache.GetEnumerableElementType(memberType);

        if (sourceElement is null || destinationElement is null || memberType.IsArray || TypeInfoCache.IsSimple(memberType))
        {
            return false;
        }

        var collectionInterface = typeof(ICollection<>).MakeGenericType(destinationElement);

        if (!collectionInterface.IsAssignableFrom(memberType))
        {
            return false;
        }

        var concrete = memberType.IsInterface || memberType.IsAbstract ? typeof(List<>).MakeGenericType(destinationElement) : memberType;
        var constructor = concrete.GetConstructor(Type.EmptyTypes);

        if (constructor is null)
        {
            return false;
        }

        var create = Expression.Lambda(typeof(Func<>).MakeGenericType(memberType), Expression.Convert(Expression.New(constructor), memberType));
        var enumerableType = typeof(IEnumerable<>).MakeGenericType(sourceElement);

        merged = Expression.Call(
            MergeIntoHelper.MakeGenericMethod(sourceElement, destinationElement, memberType),
            existing,
            EnsureType(value, enumerableType),
            CompileElementMap(sourceElement, destinationElement),
            Expression.Constant(create.Compile()));

        return true;
    }

    private Expression ConvertCollection(Expression value, Type destinationType, PlanState state)
    {
        var sourceType = value.Type;
        var mode = state.Mode;

        if (TypeInfoCache.IsDictionary(destinationType, out var destinationKey, out var destinationValue) &&
            TypeInfoCache.IsDictionary(sourceType, out var sourceKey, out var sourceValue) &&
            mode == PlanMode.Map &&
            destinationKey == sourceKey &&
            destinationType.IsAssignableFrom(typeof(Dictionary<,>).MakeGenericType(destinationKey, destinationValue)))
        {
            var valueMap = CompileElementMap(sourceValue, destinationValue);
            var pairsType = typeof(IEnumerable<>).MakeGenericType(typeof(KeyValuePair<,>).MakeGenericType(sourceKey, sourceValue));

            return WrapNullCollection(value, destinationType, EnsureType(
                Expression.Call(ToDictionaryHelper.MakeGenericMethod(sourceKey, sourceValue, destinationValue), Expression.Convert(value, pairsType), valueMap),
                destinationType));
        }

        var sourceElement = TypeInfoCache.GetEnumerableElementType(sourceType)!;
        var destinationElement = TypeInfoCache.GetEnumerableElementType(destinationType)!;
        var enumerableType = typeof(IEnumerable<>).MakeGenericType(sourceElement);
        var enumerable = sourceType == enumerableType ? value : Expression.Convert(value, enumerableType);

        if (mode == PlanMode.Project || state.Context is not null)
        {
            var element = Expression.Parameter(sourceElement, "item");
            var elementState = mode == PlanMode.Project ? state : new PlanState(PlanMode.Map, state.Context, null, state.Visiting);
            var selector = Expression.Lambda(EnsureType(ConvertValue(element, destinationElement, null, elementState, null), destinationElement), element);
            var selected = Expression.Call(EnumerableSelect.MakeGenericMethod(sourceElement, destinationElement), enumerable, selector);

            if (mode == PlanMode.Map)
            {
                return WrapNullSource(value, destinationType, MaterializeSelected(selected, destinationType, destinationElement));
            }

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
        Expression converted;

        if (destinationType.IsArray)
        {
            converted = Expression.Call(ToArrayHelper.MakeGenericMethod(sourceElement, destinationElement), enumerable, map);
        }
        else if (IsSetType(destinationType, destinationElement))
        {
            converted = EnsureType(Expression.Call(ToHashSetHelper.MakeGenericMethod(sourceElement, destinationElement), enumerable, map), destinationType);
        }
        else if (destinationType.IsAssignableFrom(typeof(List<>).MakeGenericType(destinationElement)))
        {
            converted = EnsureType(Expression.Call(ToListHelper.MakeGenericMethod(sourceElement, destinationElement), enumerable, map), destinationType);
        }
        else if (!destinationType.IsAbstract &&
                 destinationType.GetConstructor(Type.EmptyTypes) is not null &&
                 typeof(ICollection<>).MakeGenericType(destinationElement).IsAssignableFrom(destinationType))
        {
            converted = Expression.Call(ToCollectionHelper.MakeGenericMethod(sourceElement, destinationElement, destinationType), enumerable, map);
        }
        else
        {
            throw new BiMapperException($"Cannot map collection {sourceType.FullName} to {destinationType.FullName}.");
        }

        return WrapNullCollection(value, destinationType, converted);
    }

    private static Expression MaterializeSelected(Expression selected, Type destinationType, Type destinationElement)
    {
        if (destinationType.IsArray)
        {
            return Expression.Call(EnumerableToArray.MakeGenericMethod(destinationElement), selected);
        }

        if (IsSetType(destinationType, destinationElement))
        {
            return EnsureType(Expression.Call(EnumerableToHashSet.MakeGenericMethod(destinationElement), selected), destinationType);
        }

        if (destinationType.IsAssignableFrom(typeof(List<>).MakeGenericType(destinationElement)))
        {
            return EnsureType(Expression.Call(EnumerableToList.MakeGenericMethod(destinationElement), selected), destinationType);
        }

        var constructor = destinationType.GetConstructor([typeof(IEnumerable<>).MakeGenericType(destinationElement)])
            ?? throw new BiMapperException($"Cannot create collection {destinationType.FullName}.");

        return Expression.New(constructor, selected);
    }

    private Expression WrapNullSource(Expression value, Type destinationType, Expression converted)
    {
        if (!CanBeNull(value.Type))
        {
            return converted;
        }

        Expression empty = _options.AllowNullCollections
            ? Expression.Default(destinationType)
            : MaterializeSelected(Expression.Call(typeof(Enumerable), nameof(Enumerable.Empty), [TypeInfoCache.GetEnumerableElementType(destinationType)!]), destinationType, TypeInfoCache.GetEnumerableElementType(destinationType)!);

        return Expression.Condition(Expression.Equal(value, Expression.Constant(null, value.Type)), EnsureType(empty, destinationType), EnsureType(converted, destinationType));
    }

    private Expression WrapNullCollection(Expression value, Type destinationType, Expression converted)
    {
        if (!_options.AllowNullCollections || !CanBeNull(value.Type))
        {
            return converted;
        }

        return Expression.Condition(Expression.Equal(value, Expression.Constant(null, value.Type)), Expression.Default(destinationType), EnsureType(converted, destinationType));
    }

    private ConstantExpression CompileElementMap(Type sourceElement, Type destinationElement)
    {
        var element = Expression.Parameter(sourceElement, "item");
        var body = EnsureType(ConvertValue(element, destinationElement, null, new PlanState(PlanMode.Map, null), null), destinationElement);
        var lambda = Expression.Lambda(typeof(Func<,>).MakeGenericType(sourceElement, destinationElement), body, element);

        return Expression.Constant(lambda.Compile());
    }

    private static MemberConfig? GetMemberConfig(TypeMapConfig? typeMap, MemberInfo member)
    {
        if (typeMap is null)
        {
            return null;
        }

        typeMap.Members.TryGetValue(member.Name, out var configured);

        if (typeMap.ForAllMembers is null && (typeMap.ForAllOtherMembers is null || configured is not null))
        {
            return configured;
        }

        var effective = new MemberConfig(member);

        if (configured is not null)
        {
            effective.CopyFrom(configured);
        }
        else
        {
            typeMap.ForAllOtherMembers?.Invoke(effective);
        }

        typeMap.ForAllMembers?.Invoke(effective);

        return effective;
    }

    private bool IsCyclic(Type destinationType)
    {
        return _cyclic.GetOrAdd(destinationType, static type =>
        {
            var visited = new HashSet<Type>();
            var stack = new Stack<Type>();

            foreach (var child in ComplexMemberTypes(type))
            {
                stack.Push(child);
            }

            while (stack.Count > 0)
            {
                var current = stack.Pop();

                if (current == type)
                {
                    return true;
                }

                if (!visited.Add(current))
                {
                    continue;
                }

                foreach (var child in ComplexMemberTypes(current))
                {
                    stack.Push(child);
                }
            }

            return false;
        });
    }

    private static IEnumerable<Type> ComplexMemberTypes(Type type)
    {
        foreach (var member in TypeInfoCache.GetWritableMembers(type))
        {
            var memberType = TypeInfoCache.GetMemberType(member);
            var elementType = TypeInfoCache.GetEnumerableElementType(memberType);
            var candidate = elementType ?? memberType;

            if (!TypeInfoCache.IsSimple(candidate) && !candidate.IsValueType)
            {
                yield return candidate;
            }
        }
    }

    private static int InheritanceDepth(Type type)
    {
        var depth = 0;

        for (var current = type.BaseType; current is not null; current = current.BaseType)
        {
            depth++;
        }

        return depth;
    }

    private void EnsureMapAllowed(TypePair pair, TypeMapConfig? typeMap)
    {
        if (typeMap is null && !_configuration.AllowImplicitMaps)
        {
            throw new BiMapperException($"Missing map configuration for {pair.Source.FullName} -> {pair.Destination.FullName}.");
        }
    }

    private static bool IsStringObjectDictionary(Type type)
    {
        return typeof(IDictionary<string, object?>).IsAssignableFrom(type);
    }

    private static bool IsStringObjectDictionaryTarget(Type type)
    {
        return type == typeof(ExpandoObject) ||
               type == typeof(Dictionary<string, object?>) ||
               type == typeof(IDictionary<string, object?>);
    }

    private static bool IsComplexObject(Type type)
    {
        return !TypeInfoCache.IsSimple(type) && !type.IsValueType && TypeInfoCache.GetEnumerableElementType(type) is null;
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