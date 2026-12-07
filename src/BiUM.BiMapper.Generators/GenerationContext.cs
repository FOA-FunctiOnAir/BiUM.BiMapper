using Microsoft.CodeAnalysis;
using System;
using System.Collections.Generic;

namespace BiUM.BiMapper.Generators;

internal sealed class GenerationContext
{
    private static readonly SymbolDisplayFormat KeyFormat = SymbolDisplayFormat.FullyQualifiedFormat;

    private readonly Dictionary<string, int> _pairs = new(StringComparer.Ordinal);
    private readonly HashSet<string> _openPairs = new(StringComparer.Ordinal);
    private readonly HashSet<string> _uncertainPairs = new(StringComparer.Ordinal);

    public GenerationContext(TypeRules rules)
    {
        Rules = rules;
        UnsafeAccessorAvailable = rules.Compilation.GetTypeByMetadataName("System.Runtime.CompilerServices.UnsafeAccessorAttribute") is not null;
    }

    public TypeRules Rules { get; }

    public bool UnsafeAccessorAvailable { get; }

    public void AddPair(ITypeSymbol source, ITypeSymbol destination)
    {
        if (TypeRules.ContainsTypeParameters(source) || TypeRules.ContainsTypeParameters(destination))
        {
            if (source is INamedTypeSymbol { IsGenericType: true } sourceNamed && destination is INamedTypeSymbol { IsGenericType: true } destinationNamed)
            {
                _uncertainPairs.Add(Key(sourceNamed.OriginalDefinition, destinationNamed.OriginalDefinition));
            }

            return;
        }

        var key = Key(source, destination);

        _pairs[key] = _pairs.TryGetValue(key, out var count) ? count + 1 : 1;
    }

    public void AddOpenPair(INamedTypeSymbol source, INamedTypeSymbol destination)
    {
        _openPairs.Add(Key(source.OriginalDefinition, destination.OriginalDefinition));
    }

    public int Count(ITypeSymbol source, ITypeSymbol destination)
    {
        return _pairs.TryGetValue(Key(source, destination), out var count) ? count : 0;
    }

    public bool IsConfigured(ITypeSymbol source, ITypeSymbol destination)
    {
        if (_pairs.ContainsKey(Key(source, destination)))
        {
            return true;
        }

        if (source is not INamedTypeSymbol { IsGenericType: true } sourceNamed || destination is not INamedTypeSymbol { IsGenericType: true } destinationNamed)
        {
            return false;
        }

        var definitionKey = Key(sourceNamed.OriginalDefinition, destinationNamed.OriginalDefinition);

        if (_openPairs.Contains(definitionKey))
        {
            return true;
        }

        if (_uncertainPairs.Contains(definitionKey))
        {
            throw new NotGeneratableException("A generic map with unknown type arguments may apply.");
        }

        return false;
    }

    private static string Key(ITypeSymbol source, ITypeSymbol destination)
    {
        return source.ToDisplayString(KeyFormat) + " => " + destination.ToDisplayString(KeyFormat);
    }
}