using BiUM.BiMapper.Internal;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;

namespace BiUM.BiMapper;

public sealed class MapperConfigurationOptions
{
    private readonly Profile _defaultProfile = new();

    public MapperConfigurationOptions()
    {
        Profiles.Add(_defaultProfile);
    }

    internal List<Profile> Profiles { get; } = [];

    internal List<(Func<Type, Type, bool> Predicate, Action<object, object> AfterMap)> GlobalAfterMaps { get; } = [];

    internal List<Func<Type, Type, LambdaExpression?>> GlobalAfterMapExpressions { get; } = [];

    internal List<string> GlobalIgnores { get; } = [];

    internal List<string> SourcePrefixes { get; } = [];

    internal List<string> SourcePostfixes { get; } = [];

    internal List<string> DestinationPrefixes { get; } = [];

    internal List<string> DestinationPostfixes { get; } = [];

    internal List<(string Original, string Replacement)> MemberNameReplacements { get; } = [];

    internal List<LambdaExpression> ValueTransformers { get; } = [];

    public bool AllowImplicitMaps { get; set; } = true;

    public bool UseGeneratedMaps { get; set; } = true;

    public bool AllowNullCollections { get; set; }

    public bool AllowNullDestinationValues { get; set; } = true;

    public Func<PropertyInfo, bool>? ShouldMapProperty { get; set; }

    public Func<FieldInfo, bool>? ShouldMapField { get; set; }

    public INamingConvention SourceMemberNamingConvention { get; set; } = PascalCaseNamingConvention.Instance;

    public INamingConvention DestinationMemberNamingConvention { get; set; } = PascalCaseNamingConvention.Instance;

    public Func<Type, object?>? ServiceFactory { get; private set; }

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

    public ITypeMapExpression<TSource, TDestination> CreateMap<TSource, TDestination>(MemberList memberList = MemberList.Destination)
    {
        return _defaultProfile.CreateMap<TSource, TDestination>(memberList);
    }

    public ITypeMapExpression CreateMap(Type sourceType, Type destinationType, MemberList memberList = MemberList.Destination)
    {
        return _defaultProfile.CreateMap(sourceType, destinationType, memberList);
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

    public MapperConfigurationOptions AddGlobalIgnore(string destinationMemberPrefix)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationMemberPrefix);

        GlobalIgnores.Add(destinationMemberPrefix);

        return this;
    }

    public MapperConfigurationOptions RecognizePrefixes(params string[] prefixes)
    {
        SourcePrefixes.AddRange(prefixes);

        return this;
    }

    public MapperConfigurationOptions RecognizePostfixes(params string[] postfixes)
    {
        SourcePostfixes.AddRange(postfixes);

        return this;
    }

    public MapperConfigurationOptions RecognizeDestinationPrefixes(params string[] prefixes)
    {
        DestinationPrefixes.AddRange(prefixes);

        return this;
    }

    public MapperConfigurationOptions RecognizeDestinationPostfixes(params string[] postfixes)
    {
        DestinationPostfixes.AddRange(postfixes);

        return this;
    }

    public MapperConfigurationOptions ReplaceMemberName(string original, string replacement)
    {
        ArgumentException.ThrowIfNullOrEmpty(original);
        ArgumentNullException.ThrowIfNull(replacement);

        MemberNameReplacements.Add((original, replacement));

        return this;
    }

    public MapperConfigurationOptions AddTransform<TValue>(Expression<Func<TValue, TValue>> transformer)
    {
        ArgumentNullException.ThrowIfNull(transformer);

        ValueTransformers.Add(transformer);

        return this;
    }

    public MapperConfigurationOptions ConstructServicesUsing(Func<Type, object?> serviceFactory)
    {
        ServiceFactory = serviceFactory ?? throw new ArgumentNullException(nameof(serviceFactory));

        return this;
    }
}

public sealed class MapperConfiguration
{
    private readonly List<TypeMapConfig> _openGenericMaps = [];
    private readonly Dictionary<TypePair, TypeMapConfig> _typeMaps = [];
    private readonly object _closeLock = new();

    public MapperConfiguration(Action<MapperConfigurationOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);

        Options = new MapperConfigurationOptions();

        configure(Options);

        foreach (var profile in Options.Profiles)
        {
            foreach (var typeMap in profile.TypeMaps)
            {
                if (typeMap.IsOpenGeneric)
                {
                    _openGenericMaps.Add(typeMap);
                }
                else
                {
                    _typeMaps[new TypePair(typeMap.SourceType, typeMap.DestinationType)] = typeMap;
                }
            }
        }

        ApplyInheritance();
    }

    internal MapperConfigurationOptions Options { get; }

    internal IReadOnlyDictionary<TypePair, TypeMapConfig> TypeMaps => _typeMaps;

    internal IReadOnlyList<(Func<Type, Type, bool> Predicate, Action<object, object> AfterMap)> GlobalAfterMaps => Options.GlobalAfterMaps;

    internal IReadOnlyList<Func<Type, Type, LambdaExpression?>> GlobalAfterMapExpressions => Options.GlobalAfterMapExpressions;

    internal bool AllowImplicitMaps => Options.AllowImplicitMaps;

    public IMapper CreateMapper()
    {
        return new Mapper(this);
    }

    public IMapper CreateMapper(Func<Type, object?> serviceFactory)
    {
        return new Mapper(this, serviceFactory);
    }

    public void AssertConfigurationIsValid()
    {
        var mapper = new Mapper(this);
        var errors = new List<string>();

        foreach (var (pair, typeMap) in _typeMaps.ToList())
        {
            try
            {
                mapper.Compile(pair);
            }
            catch (Exception ex)
            {
                errors.Add($"{pair.Source.FullName} -> {pair.Destination.FullName}: {ex.Message}");

                continue;
            }

            foreach (var member in mapper.Builder.GetUnmappedMembers(pair, typeMap))
            {
                errors.Add($"{pair.Source.FullName} -> {pair.Destination.FullName}: unmapped member '{member}'");
            }
        }

        if (errors.Count > 0)
        {
            throw new BiMapperConfigurationException("BiMapper configuration is invalid.", errors);
        }
    }

    internal bool TryGetTypeMap(TypePair pair, out TypeMapConfig typeMap)
    {
        if (_typeMaps.TryGetValue(pair, out typeMap!))
        {
            return true;
        }

        if (_openGenericMaps.Count == 0 || !pair.Source.IsGenericType || !pair.Destination.IsGenericType)
        {
            return false;
        }

        var sourceDefinition = pair.Source.GetGenericTypeDefinition();
        var destinationDefinition = pair.Destination.GetGenericTypeDefinition();

        var open = _openGenericMaps.LastOrDefault(m => m.SourceType == sourceDefinition && m.DestinationType == destinationDefinition);

        if (open is null)
        {
            return false;
        }

        lock (_closeLock)
        {
            if (_typeMaps.TryGetValue(pair, out typeMap!))
            {
                return true;
            }

            var closed = new TypeMapConfig(pair.Source, pair.Destination, open.MemberList);

            foreach (var member in open.Members.Values)
            {
                if (!member.Ignore)
                {
                    continue;
                }

                closed.GetOrAddMember(MemberLookup.Find(pair.Destination, member.Member.Name)).Ignore = true;
            }

            closed.AfterMaps.AddRange(open.AfterMaps);
            closed.BeforeMaps.AddRange(open.BeforeMaps);

            _typeMaps[pair] = closed;
            typeMap = closed;

            return true;
        }
    }

    private void ApplyInheritance()
    {
        foreach (var typeMap in _typeMaps.Values.Where(t => t.IncludeAllDerived).ToList())
        {
            foreach (var candidate in _typeMaps.Values)
            {
                if (candidate == typeMap)
                {
                    continue;
                }

                if (candidate.SourceType.IsSubclassOf(typeMap.SourceType) && typeMap.DestinationType.IsAssignableFrom(candidate.DestinationType))
                {
                    typeMap.Includes.Add(new TypePair(candidate.SourceType, candidate.DestinationType));
                }
            }
        }

        foreach (var typeMap in _typeMaps.Values)
        {
            foreach (var basePair in typeMap.IncludeBases)
            {
                if (_typeMaps.TryGetValue(basePair, out var baseMap) && !baseMap.Includes.Contains(new TypePair(typeMap.SourceType, typeMap.DestinationType)))
                {
                    baseMap.Includes.Add(new TypePair(typeMap.SourceType, typeMap.DestinationType));
                }
            }
        }

        foreach (var baseMap in _typeMaps.Values)
        {
            foreach (var include in baseMap.Includes)
            {
                if (!_typeMaps.TryGetValue(include, out var derived))
                {
                    continue;
                }

                foreach (var baseMember in baseMap.Members.Values)
                {
                    if (derived.Members.ContainsKey(baseMember.Member.Name))
                    {
                        continue;
                    }

                    var derivedMember = TypeInfoCache.GetWritableMembers(derived.DestinationType)
                        .FirstOrDefault(m => string.Equals(m.Name, baseMember.Member.Name, StringComparison.OrdinalIgnoreCase));

                    if (derivedMember is null)
                    {
                        continue;
                    }

                    derived.GetOrAddMember(derivedMember).CopyFrom(baseMember);
                }

                if (baseMap.AfterMaps.Count > 0)
                {
                    derived.AfterMaps.InsertRange(0, baseMap.AfterMaps);
                }

                if (baseMap.BeforeMaps.Count > 0)
                {
                    derived.BeforeMaps.InsertRange(0, baseMap.BeforeMaps);
                }
            }
        }
    }
}