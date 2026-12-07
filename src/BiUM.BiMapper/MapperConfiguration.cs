using BiUM.BiMapper.Internal;
using System;
using System.Collections.Generic;
using System.Linq.Expressions;

namespace BiUM.BiMapper;

public sealed class MapperConfigurationOptions
{
    internal List<Profile> Profiles { get; } = [];

    internal List<(Func<Type, Type, bool> Predicate, Action<object, object> AfterMap)> GlobalAfterMaps { get; } = [];

    internal List<Func<Type, Type, LambdaExpression?>> GlobalAfterMapExpressions { get; } = [];

    public bool AllowImplicitMaps { get; set; } = true;

    public MapperConfigurationOptions AddProfile(Profile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        Profiles.Add(profile);

        return this;
    }

    public MapperConfigurationOptions AddProfile<TProfile>()
        where TProfile : Profile, new()
    {
        return AddProfile(new TProfile());
    }

    public MapperConfigurationOptions AddProfiles(IEnumerable<Profile> profiles)
    {
        ArgumentNullException.ThrowIfNull(profiles);

        foreach (var profile in profiles)
        {
            AddProfile(profile);
        }

        return this;
    }

    public MapperConfigurationOptions ForAllMaps(Func<Type, Type, bool> predicate, Action<object, object> afterMap)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        ArgumentNullException.ThrowIfNull(afterMap);

        GlobalAfterMaps.Add((predicate, afterMap));

        return this;
    }

    public MapperConfigurationOptions ForAllMaps(Func<Type, Type, LambdaExpression?> afterMapExpression)
    {
        ArgumentNullException.ThrowIfNull(afterMapExpression);

        GlobalAfterMapExpressions.Add(afterMapExpression);

        return this;
    }
}

public sealed class MapperConfiguration
{
    public MapperConfiguration(Action<MapperConfigurationOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);

        var options = new MapperConfigurationOptions();

        configure(options);

        AllowImplicitMaps = options.AllowImplicitMaps;
        GlobalAfterMaps = [.. options.GlobalAfterMaps];
        GlobalAfterMapExpressions = [.. options.GlobalAfterMapExpressions];

        var typeMaps = new Dictionary<TypePair, TypeMapConfig>();

        foreach (var profile in options.Profiles)
        {
            foreach (var typeMap in profile.TypeMaps)
            {
                typeMaps[new TypePair(typeMap.SourceType, typeMap.DestinationType)] = typeMap;
            }
        }

        TypeMaps = typeMaps;
    }

    internal IReadOnlyDictionary<TypePair, TypeMapConfig> TypeMaps { get; }

    internal IReadOnlyList<(Func<Type, Type, bool> Predicate, Action<object, object> AfterMap)> GlobalAfterMaps { get; }

    internal IReadOnlyList<Func<Type, Type, LambdaExpression?>> GlobalAfterMapExpressions { get; }

    internal bool AllowImplicitMaps { get; }

    public IMapper CreateMapper()
    {
        return new Mapper(this);
    }

    public void AssertConfigurationIsValid()
    {
        var mapper = new Mapper(this);

        foreach (var pair in TypeMaps.Keys)
        {
            mapper.Compile(pair);
        }
    }
}