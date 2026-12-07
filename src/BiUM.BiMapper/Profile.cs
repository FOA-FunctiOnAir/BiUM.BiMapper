using BiUM.BiMapper.Internal;
using System;
using System.Collections.Generic;
using System.Linq.Expressions;

namespace BiUM.BiMapper;

public class Profile
{
    private readonly List<TypeMapConfig> _typeMaps = [];

    internal IReadOnlyList<TypeMapConfig> TypeMaps => _typeMaps;

    public ITypeMapExpression<TSource, TDestination> CreateMap<TSource, TDestination>(MemberList memberList = MemberList.Destination)
    {
        return new TypeMapExpression<TSource, TDestination>(this, AddTypeMap(typeof(TSource), typeof(TDestination), memberList));
    }

    public ITypeMapExpression CreateMap(Type sourceType, Type destinationType, MemberList memberList = MemberList.Destination)
    {
        ArgumentNullException.ThrowIfNull(sourceType);
        ArgumentNullException.ThrowIfNull(destinationType);

        return new TypeMapExpression(AddTypeMap(sourceType, destinationType, memberList));
    }

    internal TypeMapConfig AddTypeMap(Type sourceType, Type destinationType, MemberList memberList)
    {
        var config = new TypeMapConfig(sourceType, destinationType, memberList);

        _typeMaps.Add(config);

        return config;
    }
}

public interface ITypeMapExpression
{
    ITypeMapExpression ForMember(LambdaExpression destinationMember, LambdaExpression sourceExpression);

    ITypeMapExpression ForPath(LambdaExpression destinationMember, LambdaExpression sourceExpression);

    ITypeMapExpression Ignore(LambdaExpression destinationMember);

    ITypeMapExpression Ignore(string destinationMemberName);

    ITypeMapExpression AfterMap(Action<object, object> afterMap);

    ITypeMapExpression BeforeMap(Action<object, object> beforeMap);
}

public interface ITypeMapExpression<TSource, TDestination>
{
    ITypeMapExpression<TSource, TDestination> ForMember<TMember>(
        Expression<Func<TDestination, TMember>> destinationMember,
        Action<IMemberOptions<TSource, TDestination, TMember>> memberOptions);

    ITypeMapExpression<TSource, TDestination> ForMember(string destinationMemberName, Action<IMemberOptions<TSource, TDestination, object>> memberOptions);

    ITypeMapExpression<TSource, TDestination> ForPath<TMember>(
        Expression<Func<TDestination, TMember>> destinationPath,
        Action<IPathOptions<TSource>> pathOptions);

    ITypeMapExpression<TSource, TDestination> ForCtorParam(string parameterName, Action<ICtorParamOptions<TSource>> parameterOptions);

    ITypeMapExpression<TSource, TDestination> ForAllMembers(Action<IMemberOptions<TSource, TDestination, object>> memberOptions);

    ITypeMapExpression<TSource, TDestination> ForAllOtherMembers(Action<IMemberOptions<TSource, TDestination, object>> memberOptions);

    ITypeMapExpression<TSource, TDestination> Ignore<TMember>(Expression<Func<TDestination, TMember>> destinationMember);

    ITypeMapExpression<TSource, TDestination> BeforeMap(Action<TSource, TDestination> beforeMap);

    ITypeMapExpression<TSource, TDestination> AfterMap(Action<TSource, TDestination> afterMap);

    void ConvertUsing(Expression<Func<TSource, TDestination>> converter);

    void ConvertUsing<TTypeConverter>()
        where TTypeConverter : ITypeConverter<TSource, TDestination>;

    ITypeMapExpression<TSource, TDestination> ConstructUsing(Expression<Func<TSource, TDestination>> constructor);

    ITypeMapExpression<TSource, TDestination> Include<TDerivedSource, TDerivedDestination>()
        where TDerivedSource : TSource
        where TDerivedDestination : TDestination;

    ITypeMapExpression<TSource, TDestination> IncludeBase<TBaseSource, TBaseDestination>();

    ITypeMapExpression<TSource, TDestination> IncludeAllDerived();

    ITypeMapExpression<TSource, TDestination> IncludeMembers(params Expression<Func<TSource, object?>>[] memberExpressions);

    ITypeMapExpression<TSource, TDestination> PreserveReferences(bool enabled = true);

    ITypeMapExpression<TSource, TDestination> MaxDepth(int depth);

    ITypeMapExpression<TSource, TDestination> AddTransform<TValue>(Expression<Func<TValue, TValue>> transformer);

    ITypeMapExpression<TDestination, TSource> ReverseMap();
}

public interface IMemberOptions<TSource, TDestination, TMember>
{
    void MapFrom<TSourceMember>(Expression<Func<TSource, TSourceMember>> sourceMember);

    void MapFrom(string sourceMemberName);

    void MapFrom<TValueResolver>()
        where TValueResolver : IValueResolver<TSource, TDestination, TMember>;

    void MapFrom<TValueResolver, TSourceMember>(Expression<Func<TSource, TSourceMember>> sourceMember)
        where TValueResolver : IMemberValueResolver<TSource, TDestination, TSourceMember, TMember>;

    void MapFrom(Func<TSource, TDestination, TMember, ResolutionContext, TMember> resolver);

    void ConvertUsing<TValueConverter, TSourceMember>(Expression<Func<TSource, TSourceMember>> sourceMember)
        where TValueConverter : IValueConverter<TSourceMember, TMember>;

    void Ignore();

    void Condition(Expression<Func<TSource, bool>> condition);

    void Condition(Expression<Func<TSource, TDestination, bool>> condition);

    void PreCondition(Expression<Func<TSource, bool>> condition);

    void NullSubstitute(object? value);

    void UseDestinationValue();

    void ExplicitExpansion();
}

public interface IPathOptions<TSource>
{
    void MapFrom<TSourceMember>(Expression<Func<TSource, TSourceMember>> sourceMember);

    void Ignore();
}

public interface ICtorParamOptions<TSource>
{
    void MapFrom<TSourceMember>(Expression<Func<TSource, TSourceMember>> sourceMember);
}

internal sealed class TypeMapExpression : ITypeMapExpression
{
    private readonly TypeMapConfig _config;

    public TypeMapExpression(TypeMapConfig config)
    {
        _config = config;
    }

    public ITypeMapExpression ForMember(LambdaExpression destinationMember, LambdaExpression sourceExpression)
    {
        _config.AddMember(destinationMember, sourceExpression, ignore: false);

        return this;
    }

    public ITypeMapExpression ForPath(LambdaExpression destinationMember, LambdaExpression sourceExpression)
    {
        _config.AddPath(destinationMember, sourceExpression, ignore: false);

        return this;
    }

    public ITypeMapExpression Ignore(LambdaExpression destinationMember)
    {
        _config.AddMember(destinationMember, null, ignore: true);

        return this;
    }

    public ITypeMapExpression Ignore(string destinationMemberName)
    {
        var member = MemberLookup.Find(_config.DestinationType, destinationMemberName);

        _config.GetOrAddMember(member).Ignore = true;

        return this;
    }

    public ITypeMapExpression AfterMap(Action<object, object> afterMap)
    {
        ArgumentNullException.ThrowIfNull(afterMap);

        _config.AfterMaps.Add(afterMap);

        return this;
    }

    public ITypeMapExpression BeforeMap(Action<object, object> beforeMap)
    {
        ArgumentNullException.ThrowIfNull(beforeMap);

        _config.BeforeMaps.Add(beforeMap);
        _config.UsesUnsupportedGeneratorFeatures = true;

        return this;
    }
}

internal sealed class TypeMapExpression<TSource, TDestination> : ITypeMapExpression<TSource, TDestination>
{
    private readonly Profile _profile;
    private readonly TypeMapConfig _config;

    public TypeMapExpression(Profile profile, TypeMapConfig config)
    {
        _profile = profile;
        _config = config;
    }

    public ITypeMapExpression<TSource, TDestination> ForMember<TMember>(
        Expression<Func<TDestination, TMember>> destinationMember,
        Action<IMemberOptions<TSource, TDestination, TMember>> memberOptions)
    {
        ArgumentNullException.ThrowIfNull(destinationMember);
        ArgumentNullException.ThrowIfNull(memberOptions);

        var member = _config.GetOrAddMember(destinationMember);

        memberOptions(new MemberOptions<TSource, TDestination, TMember>(member, _config));

        if (!member.IsConfigured)
        {
            throw new InvalidOperationException($"No option configured for member '{member.Member.Name}' of {typeof(TDestination).Name}.");
        }

        return this;
    }

    public ITypeMapExpression<TSource, TDestination> ForMember(string destinationMemberName, Action<IMemberOptions<TSource, TDestination, object>> memberOptions)
    {
        ArgumentNullException.ThrowIfNull(memberOptions);

        var member = _config.GetOrAddMember(MemberLookup.Find(typeof(TDestination), destinationMemberName));

        memberOptions(new MemberOptions<TSource, TDestination, object>(member, _config));

        return this;
    }

    public ITypeMapExpression<TSource, TDestination> ForPath<TMember>(Expression<Func<TDestination, TMember>> destinationPath, Action<IPathOptions<TSource>> pathOptions)
    {
        ArgumentNullException.ThrowIfNull(destinationPath);
        ArgumentNullException.ThrowIfNull(pathOptions);

        var options = new PathOptions<TSource>();

        pathOptions(options);

        _config.AddPath(destinationPath, options.SourceExpression, options.Ignored);

        return this;
    }

    public ITypeMapExpression<TSource, TDestination> ForCtorParam(string parameterName, Action<ICtorParamOptions<TSource>> parameterOptions)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(parameterName);
        ArgumentNullException.ThrowIfNull(parameterOptions);

        var options = new CtorParamOptions<TSource>();

        parameterOptions(options);

        if (options.SourceExpression is null)
        {
            throw new InvalidOperationException($"No MapFrom configured for constructor parameter '{parameterName}' of {typeof(TDestination).Name}.");
        }

        _config.ConstructorParameters[parameterName] = options.SourceExpression;
        _config.UsesUnsupportedGeneratorFeatures = true;

        return this;
    }

    public ITypeMapExpression<TSource, TDestination> ForAllMembers(Action<IMemberOptions<TSource, TDestination, object>> memberOptions)
    {
        ArgumentNullException.ThrowIfNull(memberOptions);

        _config.ForAllMembers = member => memberOptions(new MemberOptions<TSource, TDestination, object>(member, _config));
        _config.UsesUnsupportedGeneratorFeatures = true;

        return this;
    }

    public ITypeMapExpression<TSource, TDestination> ForAllOtherMembers(Action<IMemberOptions<TSource, TDestination, object>> memberOptions)
    {
        ArgumentNullException.ThrowIfNull(memberOptions);

        _config.ForAllOtherMembers = member => memberOptions(new MemberOptions<TSource, TDestination, object>(member, _config));
        _config.UsesUnsupportedGeneratorFeatures = true;

        return this;
    }

    public ITypeMapExpression<TSource, TDestination> Ignore<TMember>(Expression<Func<TDestination, TMember>> destinationMember)
    {
        return ForMember(destinationMember, o => o.Ignore());
    }

    public ITypeMapExpression<TSource, TDestination> BeforeMap(Action<TSource, TDestination> beforeMap)
    {
        ArgumentNullException.ThrowIfNull(beforeMap);

        _config.BeforeMaps.Add((source, destination) => beforeMap((TSource)source, (TDestination)destination));
        _config.UsesUnsupportedGeneratorFeatures = true;

        return this;
    }

    public ITypeMapExpression<TSource, TDestination> AfterMap(Action<TSource, TDestination> afterMap)
    {
        ArgumentNullException.ThrowIfNull(afterMap);

        _config.AfterMaps.Add((source, destination) => afterMap((TSource)source, (TDestination)destination));
        _config.UsesUnsupportedGeneratorFeatures = true;

        return this;
    }

    public void ConvertUsing(Expression<Func<TSource, TDestination>> converter)
    {
        ArgumentNullException.ThrowIfNull(converter);

        _config.ConvertUsingExpression = converter;
        _config.UsesUnsupportedGeneratorFeatures = true;
    }

    public void ConvertUsing<TTypeConverter>()
        where TTypeConverter : ITypeConverter<TSource, TDestination>
    {
        _config.ConverterType = typeof(TTypeConverter);
        _config.UsesUnsupportedGeneratorFeatures = true;
    }

    public ITypeMapExpression<TSource, TDestination> ConstructUsing(Expression<Func<TSource, TDestination>> constructor)
    {
        ArgumentNullException.ThrowIfNull(constructor);

        _config.ConstructUsingExpression = constructor;
        _config.UsesUnsupportedGeneratorFeatures = true;

        return this;
    }

    public ITypeMapExpression<TSource, TDestination> Include<TDerivedSource, TDerivedDestination>()
        where TDerivedSource : TSource
        where TDerivedDestination : TDestination
    {
        _config.Includes.Add(new TypePair(typeof(TDerivedSource), typeof(TDerivedDestination)));
        _config.UsesUnsupportedGeneratorFeatures = true;

        return this;
    }

    public ITypeMapExpression<TSource, TDestination> IncludeBase<TBaseSource, TBaseDestination>()
    {
        _config.IncludeBases.Add(new TypePair(typeof(TBaseSource), typeof(TBaseDestination)));
        _config.UsesUnsupportedGeneratorFeatures = true;

        return this;
    }

    public ITypeMapExpression<TSource, TDestination> IncludeAllDerived()
    {
        _config.IncludeAllDerived = true;
        _config.UsesUnsupportedGeneratorFeatures = true;

        return this;
    }

    public ITypeMapExpression<TSource, TDestination> IncludeMembers(params Expression<Func<TSource, object?>>[] memberExpressions)
    {
        ArgumentNullException.ThrowIfNull(memberExpressions);

        foreach (var memberExpression in memberExpressions)
        {
            _config.IncludeMembers.Add(memberExpression);
        }

        _config.UsesUnsupportedGeneratorFeatures = true;

        return this;
    }

    public ITypeMapExpression<TSource, TDestination> PreserveReferences(bool enabled = true)
    {
        _config.PreserveReferences = enabled;
        _config.UsesUnsupportedGeneratorFeatures = true;

        return this;
    }

    public ITypeMapExpression<TSource, TDestination> MaxDepth(int depth)
    {
        _config.MaxDepth = depth;
        _config.UsesUnsupportedGeneratorFeatures = true;

        return this;
    }

    public ITypeMapExpression<TSource, TDestination> AddTransform<TValue>(Expression<Func<TValue, TValue>> transformer)
    {
        ArgumentNullException.ThrowIfNull(transformer);

        _config.ValueTransformers.Add(transformer);
        _config.UsesUnsupportedGeneratorFeatures = true;

        return this;
    }

    public ITypeMapExpression<TDestination, TSource> ReverseMap()
    {
        var reverse = _profile.AddTypeMap(typeof(TDestination), typeof(TSource), MemberList.None);

        reverse.ReverseMapFromConfig = true;

        foreach (var member in _config.Members.Values)
        {
            if (member.SourceExpression is null || !MemberLookup.TryGetMemberChain(member.SourceExpression, out var chain) || chain.Count < 2)
            {
                continue;
            }

            var destination = Expression.Parameter(typeof(TSource), "destination");
            Expression path = destination;

            foreach (var link in chain)
            {
                path = Expression.MakeMemberAccess(path, link);
            }

            var source = Expression.Parameter(typeof(TDestination), "source");
            var value = Expression.MakeMemberAccess(source, member.Member);

            reverse.AddPath(Expression.Lambda(path, destination), Expression.Lambda(value, source), ignore: false);
        }

        return new TypeMapExpression<TDestination, TSource>(_profile, reverse);
    }
}

internal sealed class MemberOptions<TSource, TDestination, TMember> : IMemberOptions<TSource, TDestination, TMember>
{
    private readonly MemberConfig _member;
    private readonly TypeMapConfig _typeMap;

    public MemberOptions(MemberConfig member, TypeMapConfig typeMap)
    {
        _member = member;
        _typeMap = typeMap;
    }

    public void MapFrom<TSourceMember>(Expression<Func<TSource, TSourceMember>> sourceMember)
    {
        ArgumentNullException.ThrowIfNull(sourceMember);

        _member.Ignore = false;
        _member.SourceExpression = sourceMember;
    }

    public void MapFrom(string sourceMemberName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceMemberName);

        _member.Ignore = false;
        _member.SourceMemberName = sourceMemberName;
        _typeMap.UsesUnsupportedGeneratorFeatures = true;
    }

    public void MapFrom<TValueResolver>()
        where TValueResolver : IValueResolver<TSource, TDestination, TMember>
    {
        _member.Ignore = false;
        _member.ResolverType = typeof(TValueResolver);
        _typeMap.UsesUnsupportedGeneratorFeatures = true;
    }

    public void MapFrom<TValueResolver, TSourceMember>(Expression<Func<TSource, TSourceMember>> sourceMember)
        where TValueResolver : IMemberValueResolver<TSource, TDestination, TSourceMember, TMember>
    {
        ArgumentNullException.ThrowIfNull(sourceMember);

        _member.Ignore = false;
        _member.ResolverType = typeof(TValueResolver);
        _member.ResolverSourceMember = sourceMember;
        _typeMap.UsesUnsupportedGeneratorFeatures = true;
    }

    public void MapFrom(Func<TSource, TDestination, TMember, ResolutionContext, TMember> resolver)
    {
        ArgumentNullException.ThrowIfNull(resolver);

        _member.Ignore = false;
        _member.ContextResolver = resolver;
        _typeMap.UsesUnsupportedGeneratorFeatures = true;
    }

    public void ConvertUsing<TValueConverter, TSourceMember>(Expression<Func<TSource, TSourceMember>> sourceMember)
        where TValueConverter : IValueConverter<TSourceMember, TMember>
    {
        ArgumentNullException.ThrowIfNull(sourceMember);

        _member.Ignore = false;
        _member.ValueConverterType = typeof(TValueConverter);
        _member.ValueConverterSourceMember = sourceMember;
        _typeMap.UsesUnsupportedGeneratorFeatures = true;
    }

    public void Ignore()
    {
        _member.Ignore = true;
    }

    public void Condition(Expression<Func<TSource, bool>> condition)
    {
        ArgumentNullException.ThrowIfNull(condition);

        _member.Condition = condition;
        _typeMap.UsesUnsupportedGeneratorFeatures = true;
    }

    public void Condition(Expression<Func<TSource, TDestination, bool>> condition)
    {
        ArgumentNullException.ThrowIfNull(condition);

        _member.Condition = condition;
        _typeMap.UsesUnsupportedGeneratorFeatures = true;
    }

    public void PreCondition(Expression<Func<TSource, bool>> condition)
    {
        ArgumentNullException.ThrowIfNull(condition);

        _member.PreCondition = condition;
        _typeMap.UsesUnsupportedGeneratorFeatures = true;
    }

    public void NullSubstitute(object? value)
    {
        _member.NullSubstitute = value;
        _member.HasNullSubstitute = true;
        _typeMap.UsesUnsupportedGeneratorFeatures = true;
    }

    public void UseDestinationValue()
    {
        _member.UseDestinationValue = true;
        _typeMap.UsesUnsupportedGeneratorFeatures = true;
    }

    public void ExplicitExpansion()
    {
        _member.ExplicitExpansion = true;
    }
}

internal sealed class PathOptions<TSource> : IPathOptions<TSource>
{
    public LambdaExpression? SourceExpression { get; private set; }

    public bool Ignored { get; private set; }

    public void MapFrom<TSourceMember>(Expression<Func<TSource, TSourceMember>> sourceMember)
    {
        ArgumentNullException.ThrowIfNull(sourceMember);

        SourceExpression = sourceMember;
        Ignored = false;
    }

    public void Ignore()
    {
        Ignored = true;
        SourceExpression = null;
    }
}

internal sealed class CtorParamOptions<TSource> : ICtorParamOptions<TSource>
{
    public LambdaExpression? SourceExpression { get; private set; }

    public void MapFrom<TSourceMember>(Expression<Func<TSource, TSourceMember>> sourceMember)
    {
        ArgumentNullException.ThrowIfNull(sourceMember);

        SourceExpression = sourceMember;
    }
}