using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace BiUM.BiMapper.Generators;

internal static class MapDiscovery
{
    public static bool IsCandidate(SyntaxNode node)
    {
        if (node is InvocationExpressionSyntax invocation)
        {
            return IsCreateMap(invocation, out _);
        }

        return node is ClassDeclarationSyntax { BaseList: not null } or RecordDeclarationSyntax { BaseList: not null, ClassOrStructKeyword.RawKind: not (int)SyntaxKind.StructKeyword };
    }

    public static bool IsCreateMap(InvocationExpressionSyntax invocation, out bool generic)
    {
        generic = false;

        var name = invocation.Expression switch
        {
            MemberAccessExpressionSyntax access => access.Name,
            SimpleNameSyntax simple => simple,
            _ => null
        };

        if (name is null || name.Identifier.ValueText != "CreateMap")
        {
            return false;
        }

        if (name is GenericNameSyntax genericName)
        {
            generic = genericName.TypeArgumentList.Arguments.Count == 2;

            return generic;
        }

        return invocation.ArgumentList.Arguments.Count >= 2;
    }

    public static MapDefinition? ParseCreateMap(InvocationExpressionSyntax invocation, SemanticModel model, CancellationToken cancellationToken)
    {
        if (model.GetSymbolInfo(invocation, cancellationToken).Symbol is not IMethodSymbol { Name: "CreateMap", TypeArguments.Length: 2 } method)
        {
            return null;
        }

        if (!IsSupportedReceiver(method.ContainingType))
        {
            return null;
        }

        var map = new MapDefinition(method.TypeArguments[0], method.TypeArguments[1], invocation.GetLocation(), model)
        {
            DefaultMemberList = IsDefaultMemberList(invocation, model, cancellationToken)
        };

        if (TypeRules.ContainsTypeParameters(map.Source) || TypeRules.ContainsTypeParameters(map.Destination))
        {
            map.CanGenerate = false;
            map.CanAnalyze = false;
        }

        ParseChain(map, invocation, model, cancellationToken);

        return map;
    }

    private static bool IsSupportedReceiver(INamedTypeSymbol? containingType)
    {
        for (var type = containingType; type is not null; type = type.BaseType)
        {
            var ns = type.ContainingNamespace?.ToDisplayString() ?? string.Empty;

            if (ns == "AutoMapper" || ns.StartsWith("AutoMapper.", System.StringComparison.Ordinal) ||
                ns == "Mapster" || ns.StartsWith("Mapster.", System.StringComparison.Ordinal))
            {
                return false;
            }

            if (type.Name is "Profile" or "MapperConfigurationOptions")
            {
                return true;
            }
        }

        return false;
    }

    public static bool TryGetTypeOfPair(InvocationExpressionSyntax invocation, SemanticModel model, CancellationToken cancellationToken, out ITypeSymbol source, out ITypeSymbol destination)
    {
        source = null!;
        destination = null!;

        var arguments = invocation.ArgumentList.Arguments;

        if (arguments.Count < 2 ||
            arguments[0].Expression is not TypeOfExpressionSyntax sourceTypeOf ||
            arguments[1].Expression is not TypeOfExpressionSyntax destinationTypeOf)
        {
            return false;
        }

        var sourceType = model.GetTypeInfo(sourceTypeOf.Type, cancellationToken).Type;
        var destinationType = model.GetTypeInfo(destinationTypeOf.Type, cancellationToken).Type;

        if (sourceType is null || destinationType is null)
        {
            return false;
        }

        source = sourceType;
        destination = destinationType;

        return true;
    }

    public static IEnumerable<MapDefinition> ParseMapFrom(INamedTypeSymbol type)
    {
        if (type.TypeKind != TypeKind.Class || type.IsAbstract || type.IsStatic || TypeRules.ContainsTypeParameters(type) || HasMappingMethod(type))
        {
            yield break;
        }

        var location = type.Locations.FirstOrDefault(l => l.IsInSource) ?? Location.None;

        foreach (var @interface in type.AllInterfaces)
        {
            if (@interface.Name != "IMapFrom" || @interface.TypeArguments.Length != 1)
            {
                continue;
            }

            var source = @interface.TypeArguments[0];

            if (TypeRules.ContainsTypeParameters(source))
            {
                continue;
            }

            yield return new MapDefinition(source, type, location, null);
        }
    }

    private static bool HasMappingMethod(INamedTypeSymbol type)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            foreach (var method in current.GetMembers().OfType<IMethodSymbol>())
            {
                if (method.Name == "Mapping" || method.ExplicitInterfaceImplementations.Any(i => i.Name == "Mapping"))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsDefaultMemberList(InvocationExpressionSyntax invocation, SemanticModel model, CancellationToken cancellationToken)
    {
        var arguments = invocation.ArgumentList.Arguments;

        if (arguments.Count == 0)
        {
            return true;
        }

        var value = model.GetConstantValue(arguments[0].Expression, cancellationToken);

        return value.HasValue && value.Value is int number && number == 0;
    }

    private static void ParseChain(MapDefinition map, InvocationExpressionSyntax invocation, SemanticModel model, CancellationToken cancellationToken)
    {
        var calls = new List<(string Name, InvocationExpressionSyntax Invocation)>();
        ExpressionSyntax current = invocation;

        while (current.Parent is MemberAccessExpressionSyntax access &&
               access.Expression == current &&
               access.Parent is InvocationExpressionSyntax next &&
               next.Expression == access)
        {
            calls.Add((access.Name.Identifier.ValueText, next));
            current = next;
        }

        if (!IsDiscarded(current, model, cancellationToken))
        {
            map.CanGenerate = false;
            map.CanAnalyze = false;
        }

        var afterReverse = false;

        foreach (var (name, call) in calls)
        {
            if (afterReverse)
            {
                map.CanGenerate = false;

                continue;
            }

            switch (name)
            {
                case "ForMember":
                    ParseMember(map, call, model, cancellationToken, path: false);

                    break;
                case "ForPath":
                    ParseMember(map, call, model, cancellationToken, path: true);

                    break;
                case "Ignore":
                    ParseIgnore(map, call, model, cancellationToken);

                    break;
                case "ReverseMap":
                    map.HasReverseMap = true;
                    afterReverse = true;

                    break;
                case "ConstructUsing":
                    map.CanGenerate = false;
                    map.HasConstructUsing = true;

                    break;
                case "AfterMap":
                case "BeforeMap":
                case "PreserveReferences":
                case "MaxDepth":
                case "AddTransform":
                    map.CanGenerate = false;

                    break;
                default:
                    map.CanGenerate = false;
                    map.CanAnalyze = false;

                    break;
            }
        }
    }

    private static bool IsDiscarded(ExpressionSyntax expression, SemanticModel model, CancellationToken cancellationToken)
    {
        var parent = expression.Parent;

        while (parent is ParenthesizedExpressionSyntax)
        {
            parent = parent.Parent;
        }

        switch (parent)
        {
            case ExpressionStatementSyntax:
                return true;
            case LambdaExpressionSyntax lambda when lambda.Body is ExpressionSyntax:
                return model.GetSymbolInfo(lambda, cancellationToken).Symbol is IMethodSymbol { ReturnsVoid: true };
            case ArrowExpressionClauseSyntax arrow when arrow.Parent is not null:
                return model.GetDeclaredSymbol(arrow.Parent, cancellationToken) is IMethodSymbol { ReturnsVoid: true };
            default:
                return false;
        }
    }

    private static void ParseIgnore(MapDefinition map, InvocationExpressionSyntax call, SemanticModel model, CancellationToken cancellationToken)
    {
        var arguments = call.ArgumentList.Arguments;
        var chain = arguments.Count == 1 ? GetMemberChain(arguments[0].Expression, model, cancellationToken) : null;

        if (chain is not { Count: 1 })
        {
            map.CanGenerate = false;
            map.CanAnalyze = false;

            return;
        }

        var setting = map.GetOrAdd(chain[0]);

        setting.Ignore = true;
        setting.Exempt = true;
    }

    private static void ParseMember(MapDefinition map, InvocationExpressionSyntax call, SemanticModel model, CancellationToken cancellationToken, bool path)
    {
        var arguments = call.ArgumentList.Arguments;

        if (arguments.Count != 2)
        {
            map.CanGenerate = false;
            map.CanAnalyze = false;

            return;
        }

        var destination = arguments[0].Expression;

        if (!path && destination is LiteralExpressionSyntax && model.GetConstantValue(destination, cancellationToken).Value is string memberName)
        {
            map.CanGenerate = false;
            map.ExemptNames.Add(memberName);

            return;
        }

        var chain = GetMemberChain(destination, model, cancellationToken);

        if (chain is null || chain.Count == 0 || (!path && chain.Count > 1))
        {
            map.CanGenerate = false;
            map.CanAnalyze = false;

            return;
        }

        if (chain.Count > 1)
        {
            map.CanGenerate = false;
            map.ExemptNames.Add(chain[0].Name);

            return;
        }

        if (arguments[1].Expression is not LambdaExpressionSyntax options || GetSingleParameter(options) is not { } optionsParameter)
        {
            map.CanGenerate = false;
            map.CanAnalyze = false;

            return;
        }

        var statements = GetStatements(options);

        if (statements is null)
        {
            map.CanGenerate = false;
            map.CanAnalyze = false;

            return;
        }

        var setting = path ? null : map.GetOrAdd(chain[0]);
        LambdaExpressionSyntax? pathSource = null;
        var pathIgnored = false;
        var configured = false;
        var exempt = false;

        foreach (var statement in statements)
        {
            if (statement is not InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax receiver } access } invocation ||
                receiver.Identifier.ValueText != optionsParameter)
            {
                map.CanGenerate = false;
                map.CanAnalyze = false;

                return;
            }

            switch (access.Name.Identifier.ValueText)
            {
                case "MapFrom":
                    configured = true;
                    exempt = true;

                    if (TryGetSourceLambda(invocation, model, cancellationToken, out var source))
                    {
                        if (setting is null)
                        {
                            pathSource = source;
                            pathIgnored = false;
                        }
                        else
                        {
                            setting.Ignore = false;
                            setting.Source = source;
                        }
                    }
                    else
                    {
                        map.CanGenerate = false;
                    }

                    break;
                case "Ignore":
                    configured = true;
                    exempt = true;

                    if (setting is null)
                    {
                        pathIgnored = true;
                        pathSource = null;
                    }
                    else
                    {
                        setting.Ignore = true;
                    }

                    break;
                case "ExplicitExpansion" when setting is not null:
                    configured = true;
                    setting.ExplicitExpansion = true;

                    break;
                case "ConvertUsing" when setting is not null:
                    configured = true;
                    exempt = true;
                    map.CanGenerate = false;

                    break;
                case "Condition" when setting is not null:
                case "PreCondition" when setting is not null:
                case "NullSubstitute" when setting is not null:
                case "UseDestinationValue" when setting is not null:
                    configured = true;
                    map.CanGenerate = false;

                    break;
                default:
                    map.CanGenerate = false;
                    map.CanAnalyze = false;

                    return;
            }
        }

        if (setting is null)
        {
            if (!pathIgnored && pathSource is null)
            {
                map.CanGenerate = false;
                map.CanAnalyze = false;

                return;
            }

            setting = map.GetOrAdd(chain[0]);
            setting.Ignore = pathIgnored;
            setting.Source = pathSource;
            setting.Exempt = true;

            return;
        }

        if (!configured)
        {
            map.CanGenerate = false;
            map.CanAnalyze = false;

            return;
        }

        setting.Exempt |= exempt;
    }

    private static bool TryGetSourceLambda(InvocationExpressionSyntax invocation, SemanticModel model, CancellationToken cancellationToken, out LambdaExpressionSyntax lambda)
    {
        lambda = null!;

        var arguments = invocation.ArgumentList.Arguments;

        if (arguments.Count != 1 ||
            arguments[0].Expression is not LambdaExpressionSyntax candidate ||
            GetSingleParameter(candidate) is null ||
            candidate.Body is not ExpressionSyntax ||
            model.GetSymbolInfo(invocation, cancellationToken).Symbol is not IMethodSymbol { TypeArguments.Length: 1, Parameters.Length: 1 } method ||
            !IsExpressionType(method.Parameters[0].Type))
        {
            return false;
        }

        lambda = candidate;

        return true;
    }

    private static bool IsExpressionType(ITypeSymbol type)
    {
        return type is INamedTypeSymbol { Name: "Expression", Arity: 1 } named &&
               named.ContainingNamespace.ToDisplayString() == "System.Linq.Expressions";
    }

    private static string? GetSingleParameter(LambdaExpressionSyntax lambda)
    {
        return lambda switch
        {
            SimpleLambdaExpressionSyntax simple => simple.Parameter.Identifier.ValueText,
            ParenthesizedLambdaExpressionSyntax { ParameterList.Parameters.Count: 1 } parenthesized => parenthesized.ParameterList.Parameters[0].Identifier.ValueText,
            _ => null
        };
    }

    private static IReadOnlyList<ExpressionSyntax>? GetStatements(LambdaExpressionSyntax lambda)
    {
        if (lambda.Body is ExpressionSyntax expression)
        {
            return new[] { expression };
        }

        if (lambda.Body is not BlockSyntax block)
        {
            return null;
        }

        var statements = new List<ExpressionSyntax>();

        foreach (var statement in block.Statements)
        {
            if (statement is not ExpressionStatementSyntax expressionStatement)
            {
                return null;
            }

            statements.Add(expressionStatement.Expression);
        }

        return statements;
    }

    private static IReadOnlyList<ISymbol>? GetMemberChain(ExpressionSyntax expression, SemanticModel model, CancellationToken cancellationToken)
    {
        if (expression is not LambdaExpressionSyntax lambda || GetSingleParameter(lambda) is not { } parameter || lambda.Body is not ExpressionSyntax body)
        {
            return null;
        }

        while (body is ParenthesizedExpressionSyntax parenthesized)
        {
            body = parenthesized.Expression;
        }

        if (body is CastExpressionSyntax cast)
        {
            body = cast.Expression;

            while (body is ParenthesizedExpressionSyntax inner)
            {
                body = inner.Expression;
            }
        }

        var chain = new List<ISymbol>();

        while (body is MemberAccessExpressionSyntax access && access.IsKind(SyntaxKind.SimpleMemberAccessExpression))
        {
            var symbol = model.GetSymbolInfo(access, cancellationToken).Symbol;

            if (symbol is not (IPropertySymbol or IFieldSymbol) || symbol.IsStatic)
            {
                return null;
            }

            chain.Insert(0, symbol);
            body = access.Expression;

            while (body is ParenthesizedExpressionSyntax parenthesized)
            {
                body = parenthesized.Expression;
            }
        }

        return body is IdentifierNameSyntax identifier && identifier.Identifier.ValueText == parameter ? chain : null;
    }
}