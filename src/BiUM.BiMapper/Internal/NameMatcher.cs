using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace BiUM.BiMapper.Internal;

internal sealed class NameMatcher
{
    private static readonly ConcurrentDictionary<MemberInfo, bool> IgnoreMapCache = new();

    private readonly MapperConfigurationOptions _options;
    private readonly ConcurrentDictionary<Type, (Dictionary<string, MemberInfo> ByName, (string Key, MemberInfo Member)[] ByLength)> _sourceMembers = new();
    private readonly ConcurrentDictionary<(Type Type, string Name), MemberInfo[]?> _chains = new();

    public NameMatcher(MapperConfigurationOptions options)
    {
        _options = options;

        IsDefault =
            options.SourceMemberNamingConvention is PascalCaseNamingConvention &&
            options.DestinationMemberNamingConvention is PascalCaseNamingConvention &&
            options.SourcePrefixes.Count == 0 &&
            options.SourcePostfixes.Count == 0 &&
            options.DestinationPrefixes.Count == 0 &&
            options.DestinationPostfixes.Count == 0 &&
            options.MemberNameReplacements.Count == 0 &&
            options.ShouldMapProperty is null &&
            options.ShouldMapField is null &&
            options.GlobalIgnores.Count == 0;
    }

    public bool IsDefault { get; }

    public bool ShouldMapDestination(MemberInfo member)
    {
        if (HasIgnoreMap(member))
        {
            return false;
        }

        foreach (var prefix in _options.GlobalIgnores)
        {
            if (member.Name.StartsWith(prefix, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return member switch
        {
            PropertyInfo property => _options.ShouldMapProperty?.Invoke(property) ?? true,
            FieldInfo field => _options.ShouldMapField?.Invoke(field) ?? true,
            _ => true
        };
    }

    private static bool HasIgnoreMap(MemberInfo member)
    {
        return IgnoreMapCache.GetOrAdd(member, static m => m.GetCustomAttributes(inherit: true).Any(a => a.GetType().Name == "IgnoreMapAttribute"));
    }

    public MemberInfo[]? ResolveChain(Type sourceType, string destinationName)
    {
        return _chains.GetOrAdd((sourceType, destinationName), static (key, matcher) =>
        {
            foreach (var candidate in matcher.DestinationNames(key.Name))
            {
                var chain = matcher.ResolveChain(key.Type, candidate, 0);

                if (chain is not null)
                {
                    return chain;
                }
            }

            return null;
        }, this);
    }

    private IEnumerable<string> DestinationNames(string name)
    {
        var normalized = _options.DestinationMemberNamingConvention.Normalize(name);

        yield return normalized;

        foreach (var prefix in _options.DestinationPrefixes)
        {
            if (normalized.Length > prefix.Length && normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                yield return normalized[prefix.Length..];
            }
        }

        foreach (var postfix in _options.DestinationPostfixes)
        {
            if (normalized.Length > postfix.Length && normalized.EndsWith(postfix, StringComparison.OrdinalIgnoreCase))
            {
                yield return normalized[..^postfix.Length];
            }
        }
    }

    private MemberInfo[]? ResolveChain(Type type, string name, int depth)
    {
        var members = GetSourceMembers(type);

        if (members.ByName.TryGetValue(name, out var direct))
        {
            return [direct];
        }

        if (depth >= 4)
        {
            return null;
        }

        foreach (var (key, member) in members.ByLength)
        {
            if (name.Length <= key.Length || !name.StartsWith(key, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var memberType = TypeInfoCache.GetMemberType(member);

            if (TypeInfoCache.IsSimple(memberType) && memberType != typeof(string))
            {
                continue;
            }

            var rest = ResolveChain(memberType, name[key.Length..], depth + 1);

            if (rest is not null)
            {
                return [member, .. rest];
            }
        }

        return null;
    }

    private (Dictionary<string, MemberInfo> ByName, (string Key, MemberInfo Member)[] ByLength) GetSourceMembers(Type type)
    {
        return _sourceMembers.GetOrAdd(type, static (t, matcher) =>
        {
            var byName = new Dictionary<string, MemberInfo>(StringComparer.OrdinalIgnoreCase);

            foreach (var member in TypeInfoCache.GetReadableMembers(t).Values)
            {
                foreach (var key in matcher.SourceKeys(member.Name))
                {
                    byName.TryAdd(key, member);
                }
            }

            var byLength = byName.Select(p => (p.Key, p.Value)).OrderByDescending(p => p.Key.Length).ToArray();

            return (byName, byLength);
        }, this);
    }

    private IEnumerable<string> SourceKeys(string name)
    {
        foreach (var (original, replacement) in _options.MemberNameReplacements)
        {
            name = name.Replace(original, replacement, StringComparison.Ordinal);
        }

        var normalized = _options.SourceMemberNamingConvention.Normalize(name);

        yield return normalized;

        foreach (var prefix in _options.SourcePrefixes)
        {
            if (normalized.Length > prefix.Length && normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                yield return normalized[prefix.Length..];
            }
        }

        foreach (var postfix in _options.SourcePostfixes)
        {
            if (normalized.Length > postfix.Length && normalized.EndsWith(postfix, StringComparison.OrdinalIgnoreCase))
            {
                yield return normalized[..^postfix.Length];
            }
        }
    }
}