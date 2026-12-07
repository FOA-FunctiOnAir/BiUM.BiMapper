using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace BiUM.BiMapper.Generators;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class MapAnalyzer : DiagnosticAnalyzer
{
    public const string MissingSourceId = "BIM001";

    public static readonly DiagnosticDescriptor MissingSource = new(
        MissingSourceId,
        "Destination member has no source",
        "'{0}.{1}' has no matching source member on '{2}'",
        "BiMapper",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(MissingSource);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var assigned = new ConcurrentDictionary<ISymbol, byte>(SymbolEqualityComparer.Default);
            var candidates = new ConcurrentBag<(Location Location, string Destination, ISymbol Member, string Source)>();

            start.RegisterOperationAction(
                operation => CollectAssignment(operation, assigned),
                OperationKind.SimpleAssignment,
                OperationKind.CompoundAssignment,
                OperationKind.CoalesceAssignment);
            start.RegisterSyntaxNodeAction(node => AnalyzeInvocation(node, candidates), SyntaxKind.InvocationExpression);
            start.RegisterSymbolAction(symbol => AnalyzeType(symbol, candidates), SymbolKind.NamedType);
            start.RegisterCompilationEndAction(end =>
            {
                foreach (var candidate in candidates)
                {
                    if (assigned.ContainsKey(candidate.Member.OriginalDefinition))
                    {
                        continue;
                    }

                    end.ReportDiagnostic(Diagnostic.Create(MissingSource, candidate.Location, candidate.Destination, candidate.Member.Name, candidate.Source));
                }
            });
        });
    }

    internal static IReadOnlyList<ISymbol> GetUnmappedMembers(MapDefinition map, TypeRules rules)
    {
        if (!map.CanAnalyze || !map.DefaultMemberList)
        {
            return Array.Empty<ISymbol>();
        }

        try
        {
            var source = map.Source;
            var destination = map.Destination;

            if (TypeRules.ContainsTypeParameters(source) ||
                TypeRules.ContainsTypeParameters(destination) ||
                destination is not INamedTypeSymbol { TypeKind: TypeKind.Class or TypeKind.Struct, IsAbstract: false } named)
            {
                return Array.Empty<ISymbol>();
            }

            var sourceIsDictionary = rules.IsStringObjectDictionary(source);
            var constructorMembers = map.HasConstructUsing ? new HashSet<string>() : GetConstructorMembers(map, named, rules, sourceIsDictionary);
            var unmapped = new List<ISymbol>();

            foreach (var member in rules.GetWritableMembers(destination))
            {
                if (constructorMembers.Contains(member.Name) || map.ExemptNames.Contains(member.Name) || map.Find(member.Name) is { Exempt: true })
                {
                    continue;
                }

                if (!sourceIsDictionary && rules.ResolveChain(source, member.Name) is not null)
                {
                    continue;
                }

                unmapped.Add(member);
            }

            return unmapped;
        }
        catch (NotGeneratableException)
        {
            return Array.Empty<ISymbol>();
        }
    }

    private static HashSet<string> GetConstructorMembers(MapDefinition map, INamedTypeSymbol destination, TypeRules rules, bool sourceIsDictionary)
    {
        var members = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (destination.TypeKind == TypeKind.Struct || destination.InstanceConstructors.Any(c => c.Parameters.Length == 0))
        {
            return members;
        }

        foreach (var constructor in destination.InstanceConstructors.Where(c => c.DeclaredAccessibility == Accessibility.Public).OrderByDescending(c => c.Parameters.Length))
        {
            if (!constructor.Parameters.All(p => CanResolveParameter(map, p, rules, sourceIsDictionary)))
            {
                continue;
            }

            foreach (var parameter in constructor.Parameters)
            {
                members.Add(parameter.Name);
            }

            break;
        }

        return members;
    }

    private static bool CanResolveParameter(MapDefinition map, IParameterSymbol parameter, TypeRules rules, bool sourceIsDictionary)
    {
        var setting = map.Find(parameter.Name);

        if (setting is { Ignore: false })
        {
            if (setting.Exempt)
            {
                return true;
            }

            return !sourceIsDictionary && rules.ResolveChain(map.Source, setting.Member.Name) is not null;
        }

        return !sourceIsDictionary && rules.ResolveChain(map.Source, parameter.Name) is not null;
    }

    private static void Collect(ConcurrentBag<(Location Location, string Destination, ISymbol Member, string Source)> candidates, MapDefinition map, TypeRules rules)
    {
        foreach (var member in GetUnmappedMembers(map, rules))
        {
            candidates.Add((map.Location, map.Destination.Name, member, map.Source.Name));
        }
    }

    private static void CollectAssignment(OperationAnalysisContext context, ConcurrentDictionary<ISymbol, byte> assigned)
    {
        if (context.Operation is not IAssignmentOperation assignment)
        {
            return;
        }

        ISymbol? member = assignment.Target switch
        {
            IPropertyReferenceOperation property => property.Property,
            IFieldReferenceOperation field => field.Field,
            _ => null
        };

        if (member is null)
        {
            return;
        }

        if (context.ContainingSymbol is IMethodSymbol { MethodKind: MethodKind.Constructor } constructor &&
            InheritsFrom(constructor.ContainingType, member.ContainingType))
        {
            return;
        }

        assigned.TryAdd(member.OriginalDefinition, 0);
    }

    private static bool InheritsFrom(INamedTypeSymbol? type, INamedTypeSymbol? baseType)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, baseType?.OriginalDefinition))
            {
                return true;
            }
        }

        return false;
    }

    private static void AnalyzeInvocation(SyntaxNodeAnalysisContext context, ConcurrentBag<(Location Location, string Destination, ISymbol Member, string Source)> candidates)
    {
        var invocation = (InvocationExpressionSyntax)context.Node;

        if (!MapDiscovery.IsCreateMap(invocation, out var generic) || !generic)
        {
            return;
        }

        var map = MapDiscovery.ParseCreateMap(invocation, context.SemanticModel, context.CancellationToken);

        if (map is not null)
        {
            Collect(candidates, map, new TypeRules(context.SemanticModel.Compilation));
        }
    }

    private static void AnalyzeType(SymbolAnalysisContext context, ConcurrentBag<(Location Location, string Destination, ISymbol Member, string Source)> candidates)
    {
        if (context.Symbol is not INamedTypeSymbol type)
        {
            return;
        }

        TypeRules? rules = null;

        foreach (var map in MapDiscovery.ParseMapFrom(type))
        {
            rules ??= new TypeRules(context.Compilation);

            Collect(candidates, map, rules);
        }
    }
}