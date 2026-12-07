using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System;
using System.Collections.Generic;
using System.Linq;

namespace BiUM.BiMapper.Generators;

internal sealed class MemberSetting
{
    public MemberSetting(ISymbol member)
    {
        Member = member;
    }

    public ISymbol Member { get; }

    public string Name => Member.Name;

    public bool Ignore { get; set; }

    public LambdaExpressionSyntax? Source { get; set; }

    public bool ExplicitExpansion { get; set; }

    public bool Exempt { get; set; }

    public string Kind => Ignore ? "I" : Source is not null ? "M" : "C";
}

internal sealed class MapDefinition
{
    private readonly Dictionary<string, MemberSetting> _members = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<MemberSetting> _ordered = [];

    public MapDefinition(ITypeSymbol source, ITypeSymbol destination, Location location, SemanticModel? model)
    {
        Source = source;
        Destination = destination;
        Location = location;
        Model = model;
    }

    public ITypeSymbol Source { get; }

    public ITypeSymbol Destination { get; }

    public Location Location { get; }

    public SemanticModel? Model { get; }

    public bool CanGenerate { get; set; } = true;

    public bool CanAnalyze { get; set; } = true;

    public bool DefaultMemberList { get; set; } = true;

    public bool HasConstructUsing { get; set; }

    public bool HasReverseMap { get; set; }

    public HashSet<string> ExemptNames { get; } = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<MemberSetting> Members => _ordered;

    public string Fingerprint => "v1|" + string.Join(";", _ordered.OrderBy(m => m.Name, StringComparer.Ordinal).Select(m => m.Name + ":" + m.Kind));

    public MemberSetting GetOrAdd(ISymbol member)
    {
        if (!_members.TryGetValue(member.Name, out var setting))
        {
            setting = new MemberSetting(member);

            _members[member.Name] = setting;
            _ordered.Add(setting);
        }

        return setting;
    }

    public MemberSetting? Find(string name)
    {
        return _members.TryGetValue(name, out var setting) ? setting : null;
    }
}