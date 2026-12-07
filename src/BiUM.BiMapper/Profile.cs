using BiUM.BiMapper.Internal;
using System;
using System.Collections.Generic;
using System.Linq.Expressions;

namespace BiUM.BiMapper;

public class Profile
{
    private readonly List<TypeMapConfig> _typeMaps = [];

    internal IReadOnlyList<TypeMapConfig> TypeMaps => _typeMaps;

    public ITypeMapExpression<TSource, TDestination> CreateMap<TSource, TDestination>()
    {
        return new TypeMapExpression<TSource, TDestination>(AddTypeMap(typeof(TSource), typeof(TDestination)));
    }

    public ITypeMapExpression CreateMap(Type sourceType, Type destinationType)
    {
        ArgumentNullException.ThrowIfNull(sourceType);
        ArgumentNullException.ThrowIfNull(destinationType);

        return new TypeMapExpression(AddTypeMap(sourceType, destinationType));
    }

    private TypeMapConfig AddTypeMap(Type sourceType, Type destinationType)
    {
        var config = new TypeMapConfig(sourceType, destinationType);

        _typeMaps.Add(config);

        return config;
    }
}

public interface ITypeMapExpression
{
    ITypeMapExpression ForMember(LambdaExpression destinationMember, LambdaExpression sourceExpression);

    ITypeMapExpression ForPath(LambdaExpression destinationMember, LambdaExpression sourceExpression);

    ITypeMapExpression Ignore(LambdaExpression destinationMember);

    ITypeMapExpression AfterMap(Action<object, object> afterMap);
}

public interface ITypeMapExpression<TSource, TDestination>
{
    ITypeMapExpression<TSource, TDestination> ForMember<TMember>(
        Expression<Func<TDestination, TMember>> destinationMember,
        Action<IMemberOptions<TSource>> memberOptions);

    ITypeMapExpression<TSource, TDestination> ForPath<TMember>(
        Expression<Func<TDestination, TMember>> destinationMember,
        Action<IMemberOptions<TSource>> memberOptions);

    ITypeMapExpression<TSource, TDestination> AfterMap(Action<TSource, TDestination> afterMap);
}

public interface IMemberOptions<TSource>
{
    void MapFrom<TSourceMember>(Expression<Func<TSource, TSourceMember>> sourceMember);

    void Ignore();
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
        _config.AddMember(destinationMember, sourceExpression, ignore: false);

        return this;
    }

    public ITypeMapExpression Ignore(LambdaExpression destinationMember)
    {
        _config.AddMember(destinationMember, null, ignore: true);

        return this;
    }

    public ITypeMapExpression AfterMap(Action<object, object> afterMap)
    {
        ArgumentNullException.ThrowIfNull(afterMap);

        _config.AfterMaps.Add(afterMap);

        return this;
    }
}

internal sealed class TypeMapExpression<TSource, TDestination> : ITypeMapExpression<TSource, TDestination>
{
    private readonly TypeMapConfig _config;

    public TypeMapExpression(TypeMapConfig config)
    {
        _config = config;
    }

    public ITypeMapExpression<TSource, TDestination> ForMember<TMember>(
        Expression<Func<TDestination, TMember>> destinationMember,
        Action<IMemberOptions<TSource>> memberOptions)
    {
        return Configure(destinationMember, memberOptions);
    }

    public ITypeMapExpression<TSource, TDestination> ForPath<TMember>(
        Expression<Func<TDestination, TMember>> destinationMember,
        Action<IMemberOptions<TSource>> memberOptions)
    {
        return Configure(destinationMember, memberOptions);
    }

    public ITypeMapExpression<TSource, TDestination> AfterMap(Action<TSource, TDestination> afterMap)
    {
        ArgumentNullException.ThrowIfNull(afterMap);

        _config.AfterMaps.Add((source, destination) => afterMap((TSource)source, (TDestination)destination));

        return this;
    }

    private TypeMapExpression<TSource, TDestination> Configure(LambdaExpression destinationMember, Action<IMemberOptions<TSource>> memberOptions)
    {
        ArgumentNullException.ThrowIfNull(destinationMember);
        ArgumentNullException.ThrowIfNull(memberOptions);

        var options = new MemberOptions<TSource>();

        memberOptions(options);

        if (!options.Configured)
        {
            throw new InvalidOperationException($"No MapFrom or Ignore configured for member '{destinationMember}' of {typeof(TDestination).Name}.");
        }

        _config.AddMember(destinationMember, options.SourceExpression, options.Ignored);

        return this;
    }
}

internal sealed class MemberOptions<TSource> : IMemberOptions<TSource>
{
    public bool Configured { get; private set; }

    public bool Ignored { get; private set; }

    public LambdaExpression? SourceExpression { get; private set; }

    public void MapFrom<TSourceMember>(Expression<Func<TSource, TSourceMember>> sourceMember)
    {
        ArgumentNullException.ThrowIfNull(sourceMember);

        Configured = true;
        Ignored = false;
        SourceExpression = sourceMember;
    }

    public void Ignore()
    {
        Configured = true;
        Ignored = true;
        SourceExpression = null;
    }
}