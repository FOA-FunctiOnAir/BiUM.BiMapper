using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;

namespace BiUM.BiMapper.Internal;

internal sealed class TypeMapConfig
{
    private readonly Dictionary<string, MemberConfig> _members = new(StringComparer.OrdinalIgnoreCase);

    public TypeMapConfig(Type sourceType, Type destinationType, MemberList memberList = MemberList.Destination)
    {
        SourceType = sourceType;
        DestinationType = destinationType;
        MemberList = memberList;
    }

    public Type SourceType { get; }

    public Type DestinationType { get; }

    public MemberList MemberList { get; set; }

    public bool IsOpenGeneric => SourceType.IsGenericTypeDefinition || DestinationType.IsGenericTypeDefinition;

    public IReadOnlyDictionary<string, MemberConfig> Members => _members;

    public List<PathConfig> Paths { get; } = [];

    public Dictionary<string, LambdaExpression> ConstructorParameters { get; } = new(StringComparer.OrdinalIgnoreCase);

    public List<Action<object, object>> BeforeMaps { get; } = [];

    public List<Action<object, object>> AfterMaps { get; } = [];

    public LambdaExpression? ConvertUsingExpression { get; set; }

    public Type? ConverterType { get; set; }

    public LambdaExpression? ConstructUsingExpression { get; set; }

    public List<TypePair> Includes { get; } = [];

    public List<TypePair> IncludeBases { get; } = [];

    public bool IncludeAllDerived { get; set; }

    public bool? PreserveReferences { get; set; }

    public int MaxDepth { get; set; }

    public List<LambdaExpression> IncludeMembers { get; } = [];

    public List<LambdaExpression> ValueTransformers { get; } = [];

    public Action<MemberConfig>? ForAllMembers { get; set; }

    public Action<MemberConfig>? ForAllOtherMembers { get; set; }

    public bool ReverseMapFromConfig { get; set; }

    public bool UsesUnsupportedGeneratorFeatures { get; set; }

    public MemberConfig GetOrAddMember(MemberInfo member)
    {
        if (!_members.TryGetValue(member.Name, out var config))
        {
            config = new MemberConfig(member);

            _members[member.Name] = config;
        }

        return config;
    }

    public MemberConfig GetOrAddMember(LambdaExpression destinationMember)
    {
        return GetOrAddMember(GetMember(destinationMember, DestinationType));
    }

    public void AddMember(LambdaExpression destinationMember, LambdaExpression? sourceExpression, bool ignore)
    {
        var member = GetOrAddMember(destinationMember);

        if (!ignore && sourceExpression is null)
        {
            throw new InvalidOperationException($"Member '{member.Member.Name}' of {DestinationType.Name} needs a source expression.");
        }

        member.Ignore = ignore;
        member.SourceExpression = sourceExpression;
    }

    public void AddPath(LambdaExpression destinationPath, LambdaExpression? sourceExpression, bool ignore)
    {
        var chain = GetMemberChain(destinationPath);

        if (chain.Count == 1)
        {
            AddMember(destinationPath, sourceExpression, ignore);

            return;
        }

        Paths.RemoveAll(p => p.Key == string.Join('.', chain.ConvertAll(m => m.Name)));
        Paths.Add(new PathConfig(chain, sourceExpression, ignore));
    }

    public static MemberInfo GetMember(LambdaExpression destinationMember, Type destinationType)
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

        throw new NotSupportedException($"Destination '{destinationMember}' of {destinationType.Name} must be a direct member access.");
    }

    private static List<MemberInfo> GetMemberChain(LambdaExpression destinationPath)
    {
        var chain = new List<MemberInfo>();
        var body = destinationPath.Body;

        if (body is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } unary)
        {
            body = unary.Operand;
        }

        while (body is MemberExpression member)
        {
            chain.Insert(0, member.Member);
            body = member.Expression!;
        }

        if (body != destinationPath.Parameters[0])
        {
            throw new NotSupportedException($"Destination path '{destinationPath}' must be a member chain.");
        }

        return chain;
    }
}

internal sealed class MemberConfig
{
    public MemberConfig(MemberInfo member)
    {
        Member = member;
    }

    public MemberInfo Member { get; }

    public bool Ignore { get; set; }

    public LambdaExpression? SourceExpression { get; set; }

    public string? SourceMemberName { get; set; }

    public Type? ResolverType { get; set; }

    public LambdaExpression? ResolverSourceMember { get; set; }

    public Delegate? ContextResolver { get; set; }

    public Type? ValueConverterType { get; set; }

    public LambdaExpression? ValueConverterSourceMember { get; set; }

    public LambdaExpression? Condition { get; set; }

    public LambdaExpression? PreCondition { get; set; }

    public object? NullSubstitute { get; set; }

    public bool HasNullSubstitute { get; set; }

    public bool UseDestinationValue { get; set; }

    public bool ExplicitExpansion { get; set; }

    public bool RequiresContext => ResolverType is not null || ContextResolver is not null || ValueConverterType is not null;

    public bool IsConfigured =>
        Ignore || SourceExpression is not null || SourceMemberName is not null || RequiresContext || Condition is not null ||
        PreCondition is not null || HasNullSubstitute || UseDestinationValue || ExplicitExpansion;

    public void CopyFrom(MemberConfig other)
    {
        Ignore = other.Ignore;
        SourceExpression = other.SourceExpression;
        SourceMemberName = other.SourceMemberName;
        ResolverType = other.ResolverType;
        ResolverSourceMember = other.ResolverSourceMember;
        ContextResolver = other.ContextResolver;
        ValueConverterType = other.ValueConverterType;
        ValueConverterSourceMember = other.ValueConverterSourceMember;
        Condition = other.Condition;
        PreCondition = other.PreCondition;
        NullSubstitute = other.NullSubstitute;
        HasNullSubstitute = other.HasNullSubstitute;
        UseDestinationValue = other.UseDestinationValue;
        ExplicitExpansion = other.ExplicitExpansion;
    }
}

internal sealed record PathConfig(List<MemberInfo> Chain, LambdaExpression? SourceExpression, bool Ignore)
{
    public string Key => string.Join('.', Chain.ConvertAll(m => m.Name));
}