using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using System;
using System.Collections.Generic;
using System.Linq;

namespace BiUM.BiMapper.Generators;

internal sealed class NotGeneratableException : Exception
{
    public NotGeneratableException(string reason)
        : base(reason)
    {
    }
}

internal sealed class TypeRules
{
    private readonly Dictionary<ITypeSymbol, IReadOnlyList<ISymbol>> _readable = new(SymbolEqualityComparer.Default);
    private readonly Dictionary<ITypeSymbol, IReadOnlyList<ISymbol>> _writable = new(SymbolEqualityComparer.Default);
    private readonly Dictionary<ITypeSymbol, bool> _cyclic = new(SymbolEqualityComparer.Default);
    private readonly INamedTypeSymbol? _list;
    private readonly INamedTypeSymbol? _hashSet;
    private readonly INamedTypeSymbol? _set;
    private readonly INamedTypeSymbol? _dictionaryInterface;
    private readonly INamedTypeSymbol? _dictionary;
    private readonly INamedTypeSymbol? _convertible;
    private readonly INamedTypeSymbol? _expando;
    private readonly INamedTypeSymbol[] _simpleTypes;

    public TypeRules(Compilation compilation)
    {
        Compilation = compilation;
        _list = compilation.GetTypeByMetadataName("System.Collections.Generic.List`1");
        _hashSet = compilation.GetTypeByMetadataName("System.Collections.Generic.HashSet`1");
        _set = compilation.GetTypeByMetadataName("System.Collections.Generic.ISet`1");
        _dictionaryInterface = compilation.GetTypeByMetadataName("System.Collections.Generic.IDictionary`2");
        _dictionary = compilation.GetTypeByMetadataName("System.Collections.Generic.Dictionary`2");
        _convertible = compilation.GetTypeByMetadataName("System.IConvertible");
        _expando = compilation.GetTypeByMetadataName("System.Dynamic.ExpandoObject");
        _simpleTypes = new[] { "System.DateTimeOffset", "System.DateOnly", "System.TimeOnly", "System.TimeSpan", "System.Guid", "System.Uri" }
            .Select(compilation.GetTypeByMetadataName)
            .Where(t => t is not null)
            .Select(t => t!)
            .ToArray();
    }

    public Compilation Compilation { get; }

    public static bool Same(ITypeSymbol? left, ITypeSymbol? right)
    {
        return SymbolEqualityComparer.Default.Equals(left, right);
    }

    public static ITypeSymbol? NullableUnderlying(ITypeSymbol type)
    {
        return type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } named ? named.TypeArguments[0] : null;
    }

    public static bool CanBeNull(ITypeSymbol type)
    {
        return !type.IsValueType || NullableUnderlying(type) is not null;
    }

    public static bool IsEnum(ITypeSymbol type)
    {
        return type.TypeKind == TypeKind.Enum;
    }

    public static bool IsNumeric(ITypeSymbol type)
    {
        return type.TypeKind != TypeKind.Enum && type.SpecialType is SpecialType.System_SByte or SpecialType.System_Byte or SpecialType.System_Int16
            or SpecialType.System_UInt16 or SpecialType.System_Int32 or SpecialType.System_UInt32 or SpecialType.System_Int64 or SpecialType.System_UInt64
            or SpecialType.System_Single or SpecialType.System_Double or SpecialType.System_Decimal;
    }

    public static bool IsConvertiblePrimitive(ITypeSymbol type)
    {
        return IsNumeric(type) || (type.TypeKind != TypeKind.Enum && type.SpecialType is SpecialType.System_Boolean or SpecialType.System_Char);
    }

    public static bool ContainsTypeParameters(ITypeSymbol type)
    {
        return type switch
        {
            ITypeParameterSymbol => true,
            IArrayTypeSymbol array => ContainsTypeParameters(array.ElementType),
            INamedTypeSymbol named => named.IsUnboundGenericType || named.TypeArguments.Any(ContainsTypeParameters) || (named.ContainingType is not null && ContainsTypeParameters(named.ContainingType)),
            _ => false
        };
    }

    public static ITypeSymbol GetMemberType(ISymbol member)
    {
        return member switch
        {
            IPropertySymbol property => property.Type,
            IFieldSymbol field => field.Type,
            _ => throw new NotGeneratableException("Unsupported member kind.")
        };
    }

    public bool IsSimple(ITypeSymbol type)
    {
        var underlying = NullableUnderlying(type) ?? type;

        if (underlying.TypeKind == TypeKind.Enum)
        {
            return true;
        }

        switch (underlying.SpecialType)
        {
            case SpecialType.System_Boolean:
            case SpecialType.System_Char:
            case SpecialType.System_SByte:
            case SpecialType.System_Byte:
            case SpecialType.System_Int16:
            case SpecialType.System_UInt16:
            case SpecialType.System_Int32:
            case SpecialType.System_UInt32:
            case SpecialType.System_Int64:
            case SpecialType.System_UInt64:
            case SpecialType.System_Single:
            case SpecialType.System_Double:
            case SpecialType.System_IntPtr:
            case SpecialType.System_UIntPtr:
            case SpecialType.System_String:
            case SpecialType.System_Decimal:
            case SpecialType.System_DateTime:
            case SpecialType.System_Object:
                return true;
        }

        return _simpleTypes.Any(t => Same(t, underlying));
    }

    public ITypeSymbol? GetElementType(ITypeSymbol type)
    {
        if (type.SpecialType == SpecialType.System_String)
        {
            return null;
        }

        if (type is IArrayTypeSymbol array)
        {
            return array.ElementType;
        }

        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Collections_Generic_IEnumerable_T } enumerable)
        {
            return enumerable.TypeArguments[0];
        }

        var candidates = type.AllInterfaces.Where(i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T).ToList();

        if (candidates.Count > 1)
        {
            throw new NotGeneratableException("Type implements more than one IEnumerable<T>.");
        }

        if (candidates.Count == 1)
        {
            return candidates[0].TypeArguments[0];
        }

        if (type.SpecialType == SpecialType.System_Collections_IEnumerable || type.AllInterfaces.Any(i => i.SpecialType == SpecialType.System_Collections_IEnumerable))
        {
            return Compilation.GetSpecialType(SpecialType.System_Object);
        }

        return null;
    }

    public bool TryGetDictionary(ITypeSymbol type, out ITypeSymbol key, out ITypeSymbol value)
    {
        key = Compilation.GetSpecialType(SpecialType.System_Object);
        value = key;

        if (_dictionaryInterface is null)
        {
            return false;
        }

        var candidates = new List<INamedTypeSymbol>();

        if (type is INamedTypeSymbol named && Same(named.OriginalDefinition, _dictionaryInterface))
        {
            candidates.Add(named);
        }
        else
        {
            candidates.AddRange(type.AllInterfaces.Where(i => Same(i.OriginalDefinition, _dictionaryInterface)));
        }

        if (candidates.Count == 0)
        {
            return false;
        }

        if (candidates.Count > 1)
        {
            throw new NotGeneratableException("Type implements more than one IDictionary<TKey, TValue>.");
        }

        key = candidates[0].TypeArguments[0];
        value = candidates[0].TypeArguments[1];

        return true;
    }

    public bool IsStringObjectDictionary(ITypeSymbol type)
    {
        if (_dictionaryInterface is null)
        {
            return false;
        }

        var target = _dictionaryInterface.Construct(Compilation.GetSpecialType(SpecialType.System_String), Compilation.GetSpecialType(SpecialType.System_Object));

        return Same(type, target) || type.AllInterfaces.Any(i => Same(i, target));
    }

    public bool IsStringObjectDictionaryTarget(ITypeSymbol type)
    {
        if (_expando is not null && Same(type, _expando))
        {
            return true;
        }

        if (type is not INamedTypeSymbol { TypeArguments.Length: 2 } named ||
            named.TypeArguments[0].SpecialType != SpecialType.System_String ||
            named.TypeArguments[1].SpecialType != SpecialType.System_Object)
        {
            return false;
        }

        return Same(named.OriginalDefinition, _dictionary) || Same(named.OriginalDefinition, _dictionaryInterface);
    }

    public bool IsComplexObject(ITypeSymbol type)
    {
        return !IsSimple(type) && !type.IsValueType && GetElementType(type) is null;
    }

    public bool IsCollectionPair(ITypeSymbol source, ITypeSymbol destination)
    {
        return !IsSimple(destination) && GetElementType(destination) is not null && GetElementType(source) is not null;
    }

    public bool IsSetType(ITypeSymbol type, ITypeSymbol element)
    {
        return type is INamedTypeSymbol { TypeArguments.Length: 1 } named &&
               (Same(named.OriginalDefinition, _hashSet) || Same(named.OriginalDefinition, _set)) &&
               Same(named.TypeArguments[0], element);
    }

    public INamedTypeSymbol ConstructList(ITypeSymbol element)
    {
        return (_list ?? throw new NotGeneratableException("List<T> is not available.")).Construct(element);
    }

    public INamedTypeSymbol ConstructHashSet(ITypeSymbol element)
    {
        return (_hashSet ?? throw new NotGeneratableException("HashSet<T> is not available.")).Construct(element);
    }

    public INamedTypeSymbol ConstructDictionary(ITypeSymbol key, ITypeSymbol value)
    {
        return (_dictionary ?? throw new NotGeneratableException("Dictionary<TKey, TValue> is not available.")).Construct(key, value);
    }

    public bool ImplementsCollectionOf(ITypeSymbol type, ITypeSymbol element)
    {
        var collection = Compilation.GetSpecialType(SpecialType.System_Collections_Generic_ICollection_T).Construct(element);

        return Same(type, collection) || type.AllInterfaces.Any(i => Same(i, collection));
    }

    public bool ImplementsConvertible(ITypeSymbol type)
    {
        return _convertible is not null && (Same(type, _convertible) || type.AllInterfaces.Any(i => Same(i, _convertible)));
    }

    public bool IsAssignableFrom(ITypeSymbol destination, ITypeSymbol source)
    {
        if (Same(destination, source))
        {
            return true;
        }

        if (source is IPointerTypeSymbol or IFunctionPointerTypeSymbol || destination is IPointerTypeSymbol or IFunctionPointerTypeSymbol)
        {
            return false;
        }

        var conversion = ((CSharpCompilation)Compilation).ClassifyConversion(source, destination);

        if (!conversion.Exists || !conversion.IsImplicit || conversion.IsUserDefined)
        {
            return false;
        }

        if (conversion.IsIdentity || conversion.IsReference)
        {
            return true;
        }

        if (conversion.IsBoxing)
        {
            return NullableUnderlying(source) is null ||
                   destination.SpecialType is SpecialType.System_Object or SpecialType.System_ValueType;
        }

        if (conversion.IsNullable)
        {
            var underlying = NullableUnderlying(destination);

            return underlying is not null && Same(underlying, source);
        }

        return false;
    }

    public IReadOnlyList<ISymbol> GetReadableMembers(ITypeSymbol type)
    {
        if (_readable.TryGetValue(type, out var cached))
        {
            return cached;
        }

        var members = new List<ISymbol>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var property in GetPublicProperties(type))
        {
            if (property.GetMethod is { DeclaredAccessibility: Accessibility.Public } && names.Add(property.Name))
            {
                members.Add(property);
            }
        }

        foreach (var field in GetPublicFields(type))
        {
            if (names.Add(field.Name))
            {
                members.Add(field);
            }
        }

        _readable[type] = members;

        return members;
    }

    public IReadOnlyList<ISymbol> GetWritableMembers(ITypeSymbol type)
    {
        if (_writable.TryGetValue(type, out var cached))
        {
            return cached;
        }

        var members = new List<ISymbol>();
        var names = new HashSet<string>(StringComparer.Ordinal);

        foreach (var property in GetPublicProperties(type))
        {
            if (property.SetMethod is not null && property.GetMethod is { DeclaredAccessibility: Accessibility.Public } && !HasIgnoreMap(property) && names.Add(property.Name))
            {
                members.Add(property);
            }
        }

        foreach (var field in GetPublicFields(type))
        {
            if (!field.IsReadOnly && !HasIgnoreMap(field) && names.Add(field.Name))
            {
                members.Add(field);
            }
        }

        _writable[type] = members;

        return members;
    }

    private static bool HasIgnoreMap(ISymbol member)
    {
        for (var current = member; current is not null; current = (current as IPropertySymbol)?.OverriddenProperty)
        {
            foreach (var attribute in current.GetAttributes())
            {
                if (attribute.AttributeClass?.Name == "IgnoreMapAttribute")
                {
                    return true;
                }
            }
        }

        return false;
    }

    public IReadOnlyList<ISymbol>? ResolveChain(ITypeSymbol type, string name)
    {
        return ResolveChain(type, name, 0);
    }

    public bool IsCyclic(ITypeSymbol destination)
    {
        if (_cyclic.TryGetValue(destination, out var cached))
        {
            return cached;
        }

        var visited = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        var stack = new Stack<ITypeSymbol>();
        var result = false;

        foreach (var child in ComplexMemberTypes(destination))
        {
            stack.Push(child);
        }

        while (stack.Count > 0)
        {
            var current = stack.Pop();

            if (Same(current, destination))
            {
                result = true;

                break;
            }

            if (!visited.Add(current))
            {
                continue;
            }

            foreach (var child in ComplexMemberTypes(current))
            {
                stack.Push(child);
            }
        }

        _cyclic[destination] = result;

        return result;
    }

    private IReadOnlyList<ISymbol>? ResolveChain(ITypeSymbol type, string name, int depth)
    {
        var members = GetReadableMembers(type);
        var direct = members.FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase));

        if (direct is not null)
        {
            return new[] { direct };
        }

        if (depth >= 4)
        {
            return null;
        }

        foreach (var member in members.OrderByDescending(m => m.Name.Length))
        {
            if (name.Length <= member.Name.Length || !name.StartsWith(member.Name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var memberType = GetMemberType(member);

            if (IsSimple(memberType) && memberType.SpecialType != SpecialType.System_String)
            {
                continue;
            }

            var rest = ResolveChain(memberType, name.Substring(member.Name.Length), depth + 1);

            if (rest is not null)
            {
                return new[] { member }.Concat(rest).ToArray();
            }
        }

        return null;
    }

    private IEnumerable<ITypeSymbol> ComplexMemberTypes(ITypeSymbol type)
    {
        foreach (var member in GetWritableMembers(type))
        {
            var memberType = GetMemberType(member);
            var candidate = GetElementType(memberType) ?? memberType;

            if (!IsSimple(candidate) && !candidate.IsValueType)
            {
                yield return candidate;
            }
        }
    }

    private static IEnumerable<IPropertySymbol> GetPublicProperties(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol { IsTupleType: true })
        {
            throw new NotGeneratableException("Tuple types are not supported.");
        }

        if (type.TypeKind == TypeKind.Interface)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            var result = new List<IPropertySymbol>();

            foreach (var current in new[] { type }.Concat(type.AllInterfaces))
            {
                foreach (var property in DeclaredPublicProperties(current))
                {
                    if (!names.Add(property.Name))
                    {
                        throw new NotGeneratableException("Ambiguous interface property.");
                    }

                    result.Add(property);
                }
            }

            return result;
        }

        var seen = new Dictionary<string, IPropertySymbol>(StringComparer.Ordinal);
        var properties = new List<IPropertySymbol>();

        for (var current = type; current is not null; current = current.BaseType)
        {
            foreach (var property in DeclaredPublicProperties(current))
            {
                if (seen.TryGetValue(property.Name, out var derived))
                {
                    if (Overrides(derived, property))
                    {
                        continue;
                    }

                    throw new NotGeneratableException("Hidden property.");
                }

                seen[property.Name] = property;
                properties.Add(property);
            }
        }

        return properties;
    }

    private static IEnumerable<IPropertySymbol> DeclaredPublicProperties(ITypeSymbol type)
    {
        return type.GetMembers()
            .OfType<IPropertySymbol>()
            .Where(p => !p.IsStatic && !p.IsIndexer && p.DeclaredAccessibility == Accessibility.Public);
    }

    private static IEnumerable<IFieldSymbol> GetPublicFields(ITypeSymbol type)
    {
        if (type.TypeKind == TypeKind.Interface)
        {
            return Array.Empty<IFieldSymbol>();
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        var fields = new List<IFieldSymbol>();

        for (var current = type; current is not null; current = current.BaseType)
        {
            foreach (var field in current.GetMembers().OfType<IFieldSymbol>())
            {
                if (field.IsStatic || field.IsConst || field.DeclaredAccessibility != Accessibility.Public || field.IsImplicitlyDeclared)
                {
                    continue;
                }

                if (!names.Add(field.Name))
                {
                    throw new NotGeneratableException("Hidden field.");
                }

                fields.Add(field);
            }
        }

        return fields;
    }

    private static bool Overrides(IPropertySymbol derived, IPropertySymbol property)
    {
        for (var overridden = derived.OverriddenProperty; overridden is not null; overridden = overridden.OverriddenProperty)
        {
            if (SymbolEqualityComparer.Default.Equals(overridden.OriginalDefinition, property.OriginalDefinition))
            {
                return true;
            }
        }

        return false;
    }
}