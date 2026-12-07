using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace BiUM.BiMapper.Generators;

internal sealed class Expr
{
    public Expr(string code, ITypeSymbol type)
    {
        Code = code;
        Type = type;
    }

    public string Code { get; }

    public ITypeSymbol Type { get; }
}

internal sealed class MapEmitter
{
    private const string Helpers = "global::BiUM.BiMapper.Generated.MapHelpers";
    private const string Indent = "            ";
    private static readonly SymbolDisplayFormat TypeFormat = SymbolDisplayFormat.FullyQualifiedFormat;

    private readonly GenerationContext _context;
    private readonly TypeRules _rules;
    private readonly MapDefinition _map;
    private readonly int _index;
    private readonly List<string> _declarations = [];
    private readonly Dictionary<MemberSetting, Expr> _helpers = [];
    private int _lambdaCounter;
    private int _declarationCounter;

    public MapEmitter(GenerationContext context, MapDefinition map, int index)
    {
        _context = context;
        _rules = context.Rules;
        _map = map;
        _index = index;
    }

    public bool TryEmit(out string registration, out string members)
    {
        try
        {
            var method = EmitMap();

            registration = "global::BiUM.BiMapper.GeneratedMapRegistry.Register<" + Name(_map.Source) + ", " + Name(_map.Destination) + ">(" +
                           SymbolDisplay.FormatLiteral(_map.Fingerprint, quote: true) + ", static mapper => (source, destination) => Map" + _index + "(mapper, source, destination)" +
                           ", static mapper => source => Map" + _index + "(mapper, (" + Name(_map.Source) + ")source, null));";
            members = string.Join("\n\n", new[] { method }.Concat(_declarations));

            return true;
        }
        catch (NotGeneratableException)
        {
            registration = string.Empty;
            members = string.Empty;

            return false;
        }
    }

    private static NotGeneratableException Unsupported(string reason)
    {
        return new NotGeneratableException(reason);
    }

    private string EmitMap()
    {
        var source = _map.Source;
        var destination = _map.Destination;

        Validate(source, destination);

        var sourceName = Name(source);
        var destinationName = Name(destination);
        var construction = BuildConstruction((INamedTypeSymbol)destination, out var constructorMembers);
        var result = new Expr("result", destination);
        var assignments = new List<string>();

        foreach (var member in _rules.GetWritableMembers(destination))
        {
            if (constructorMembers.Contains(member.Name))
            {
                continue;
            }

            var setting = _map.Find(member.Name);

            if (setting is { Ignore: true })
            {
                continue;
            }

            var value = setting?.Source is not null ? Helper(setting) : ResolveByName(member.Name);

            if (value is null)
            {
                continue;
            }

            var memberType = TypeRules.GetMemberType(member);
            var existing = _rules.IsSimple(memberType) ? null : Access(result, member);
            var converted = Cast(Convert(value, memberType, existing), memberType);

            assignments.Add(Assign(member, converted));
        }

        var builder = new StringBuilder();

        builder.Append("        private static ").Append(destinationName).Append(" Map").Append(_index).Append("(global::BiUM.BiMapper.IMapper mapper, ")
            .Append(sourceName).Append(" source, ").Append(destinationName).Append("? destination)\n");
        builder.Append("        {\n");

        if (TypeRules.CanBeNull(source))
        {
            builder.Append(Indent).Append("if (").Append(NullCheck(new Expr("source", source))).Append(")\n");
            builder.Append(Indent).Append("{\n");
            builder.Append(Indent).Append("    return default!;\n");
            builder.Append(Indent).Append("}\n\n");
        }

        builder.Append(Indent).Append("var result = destination ?? ").Append(construction).Append(";\n\n");

        foreach (var assignment in assignments)
        {
            builder.Append(Indent).Append(assignment).Append('\n');
        }

        if (assignments.Count > 0)
        {
            builder.Append('\n');
        }

        builder.Append(Indent).Append("return result;\n");
        builder.Append("        }");

        return builder.ToString();
    }

    private void Validate(ITypeSymbol source, ITypeSymbol destination)
    {
        if (TypeRules.ContainsTypeParameters(source) || TypeRules.ContainsTypeParameters(destination))
        {
            throw Unsupported("Open generic map.");
        }

        if (destination is not INamedTypeSymbol { TypeKind: TypeKind.Class, IsAbstract: false, IsStatic: false })
        {
            throw Unsupported("Destination must be a concrete class.");
        }

        if (source is not INamedTypeSymbol || TypeRules.NullableUnderlying(source) is not null)
        {
            throw Unsupported("Unsupported source type.");
        }

        if (_rules.IsSimple(source) || _rules.IsSimple(destination))
        {
            throw Unsupported("Simple type map.");
        }

        if (_rules.IsStringObjectDictionary(source) || _rules.IsStringObjectDictionaryTarget(destination))
        {
            throw Unsupported("Dictionary map.");
        }

        if (_rules.GetElementType(source) is not null || _rules.GetElementType(destination) is not null)
        {
            throw Unsupported("Collection type map.");
        }

        if (_rules.IsCyclic(destination))
        {
            throw Unsupported("Cyclic destination graph.");
        }
    }

    private string BuildConstruction(INamedTypeSymbol destination, out HashSet<string> constructorMembers)
    {
        constructorMembers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var parameterless = destination.InstanceConstructors.FirstOrDefault(c => c.Parameters.Length == 0);

        if (parameterless is not null)
        {
            return CreateInstance(destination, parameterless, []);
        }

        var candidates = destination.InstanceConstructors
            .Where(c => c.DeclaredAccessibility == Accessibility.Public)
            .OrderByDescending(c => c.Parameters.Length)
            .ToList();

        for (var i = 0; i < candidates.Count; i++)
        {
            var constructor = candidates[i];
            var arguments = ResolveArguments(constructor);

            if (arguments is null)
            {
                continue;
            }

            for (var j = i + 1; j < candidates.Count && candidates[j].Parameters.Length == constructor.Parameters.Length; j++)
            {
                if (candidates[j].Parameters.All(p => ResolveConstructorArgument(p) is not null))
                {
                    throw Unsupported("Ambiguous constructor.");
                }
            }

            foreach (var parameter in constructor.Parameters)
            {
                constructorMembers.Add(parameter.Name);
            }

            return CreateInstance(destination, constructor, arguments);
        }

        throw Unsupported("No usable constructor.");
    }

    private List<Expr>? ResolveArguments(IMethodSymbol constructor)
    {
        var arguments = new List<Expr>();

        foreach (var parameter in constructor.Parameters)
        {
            var value = ResolveConstructorArgument(parameter);

            if (value is null)
            {
                return null;
            }

            if (parameter.RefKind != RefKind.None)
            {
                throw Unsupported("By-ref constructor parameter.");
            }

            arguments.Add(Cast(Convert(value, parameter.Type, null), parameter.Type));
        }

        return arguments;
    }

    private Expr? ResolveConstructorArgument(IParameterSymbol parameter)
    {
        var setting = _map.Find(parameter.Name);

        if (setting is { Ignore: false })
        {
            return setting.Source is not null ? Helper(setting) : ResolveByName(setting.Member.Name);
        }

        return ResolveByName(parameter.Name);
    }

    private string CreateInstance(INamedTypeSymbol type, IMethodSymbol constructor, IReadOnlyList<Expr> arguments)
    {
        CheckObsolete(constructor);

        var argumentList = string.Join(", ", arguments.Select(Bang));

        if (IsAccessible(constructor) && !HasRequiredMembers(type))
        {
            return "new " + Name(type) + "(" + argumentList + ")";
        }

        RequireAccessor(type);

        var name = "Create" + _index + "_" + _declarationCounter++;
        var parameters = string.Join(", ", constructor.Parameters.Select((p, i) => Name(p.Type) + " p" + i));

        _declarations.Add(
            "        [global::System.Runtime.CompilerServices.UnsafeAccessor(global::System.Runtime.CompilerServices.UnsafeAccessorKind.Constructor)]\n" +
            "        private static extern " + Name(type) + " " + name + "(" + parameters + ");");

        return name + "(" + argumentList + ")";
    }

    private string Assign(ISymbol member, Expr value)
    {
        CheckObsolete(member);

        if (member is IPropertySymbol property && property.SetMethod is { } setter && (setter.IsInitOnly || !IsAccessible(setter)))
        {
            CheckObsolete(setter);
            RequireAccessor(property.ContainingType);

            var name = "Set" + _index + "_" + _declarationCounter++;

            _declarations.Add(
                "        [global::System.Runtime.CompilerServices.UnsafeAccessor(global::System.Runtime.CompilerServices.UnsafeAccessorKind.Method, Name = " +
                SymbolDisplay.FormatLiteral(setter.Name, quote: true) + ")]\n" +
                "        private static extern void " + name + "(" + Name(property.ContainingType) + " target, " + Name(property.Type) + " value);");

            return name + "(result, " + Bang(value) + ");";
        }

        return Access(new Expr("result", _map.Destination), member) + " = " + Bang(value) + ";";
    }

    private void RequireAccessor(INamedTypeSymbol type)
    {
        if (!_context.UnsafeAccessorAvailable || type.TypeKind != TypeKind.Class || TypeRules.ContainsTypeParameters(type) || IsInGenericType(type))
        {
            throw Unsupported("Member is not accessible from generated code.");
        }
    }

    private static bool IsInGenericType(INamedTypeSymbol type)
    {
        for (var current = type; current is not null; current = current.ContainingType)
        {
            if (current.IsGenericType)
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasRequiredMembers(INamedTypeSymbol type)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (current.GetMembers().Any(m => m is IPropertySymbol { IsRequired: true } or IFieldSymbol { IsRequired: true }))
            {
                return true;
            }
        }

        return false;
    }

    private Expr Helper(MemberSetting setting)
    {
        if (_helpers.TryGetValue(setting, out var cached))
        {
            return cached;
        }

        var model = _map.Model ?? throw Unsupported("No semantic model.");
        var translation = LambdaTranslator.Translate(setting.Source!, model, Name);

        if (!TypeRules.Same(translation.ParameterType, _map.Source))
        {
            throw Unsupported("MapFrom parameter type differs from the source type.");
        }

        var name = "MapFrom" + _index + "_" + _declarationCounter++;
        var returnType = Name(translation.ReturnType);
        var builder = new StringBuilder();

        builder.Append("#nullable disable\n");
        builder.Append("        private static ").Append(returnType).Append(' ').Append(name).Append('(').Append(Name(_map.Source)).Append(' ').Append(translation.ParameterName).Append(")\n");
        builder.Append("        {\n");
        builder.Append(Indent).Append("try\n");
        builder.Append(Indent).Append("{\n");

        if (translation.Targets.Count > 0)
        {
            builder.Append(Indent).Append("    if (").Append(string.Join(" || ", translation.Targets.Select(t => NullCheck(new Expr(t.Code, t.Type))))).Append(")\n");
            builder.Append(Indent).Append("    {\n");
            builder.Append(Indent).Append("        return default(").Append(returnType).Append(");\n");
            builder.Append(Indent).Append("    }\n\n");
        }

        builder.Append(Indent).Append("    return ").Append(translation.Body).Append(";\n");
        builder.Append(Indent).Append("}\n");
        builder.Append(Indent).Append("catch (global::System.NullReferenceException)\n");
        builder.Append(Indent).Append("{\n");
        builder.Append(Indent).Append("    return default(").Append(returnType).Append(");\n");
        builder.Append(Indent).Append("}\n");
        builder.Append("        }\n");
        builder.Append("#nullable enable");

        _declarations.Add(builder.ToString());

        var expression = new Expr(name + "(source)", translation.ReturnType);

        _helpers[setting] = expression;

        return expression;
    }

    private Expr? ResolveByName(string name)
    {
        var chain = _rules.ResolveChain(_map.Source, name);

        return chain is null ? null : ChainAccess(new Expr("source", _map.Source), chain, 0);
    }

    private Expr ChainAccess(Expr current, IReadOnlyList<ISymbol> chain, int index)
    {
        var member = chain[index];
        var access = new Expr(Access(current, member), TypeRules.GetMemberType(member));

        if (index == chain.Count - 1)
        {
            return access;
        }

        var inner = ChainAccess(access, chain, index + 1);

        if (!TypeRules.CanBeNull(access.Type))
        {
            return inner;
        }

        return new Expr("(" + NullCheck(access) + " ? default(" + Name(inner.Type) + ") : " + inner.Code + ")", inner.Type);
    }

    private string Access(Expr receiver, ISymbol member)
    {
        if (!IsAccessible(member))
        {
            throw Unsupported("Inaccessible member.");
        }

        CheckObsolete(member);

        var target = NeedsCast(receiver.Type, member)
            ? "((" + Name(member.ContainingType) + ")" + receiver.Code + ")"
            : Primary(receiver.Code);

        if (receiver.Code != "result" && receiver.Code != "source" && TypeRules.CanBeNull(receiver.Type))
        {
            target = Deref(target);
        }

        return target + "." + Escape(member.Name);
    }

    private static bool NeedsCast(ITypeSymbol type, ISymbol member)
    {
        var containing = member.ContainingType;

        if (TypeRules.Same(type, containing))
        {
            return false;
        }

        if (type.TypeKind == TypeKind.Interface || containing.TypeKind == TypeKind.Interface)
        {
            return true;
        }

        for (var current = type; current is not null && !TypeRules.Same(current, containing); current = current.BaseType)
        {
            if (current.GetMembers(member.Name).Length > 0)
            {
                return true;
            }
        }

        return false;
    }

    private Expr Convert(Expr value, ITypeSymbol destination, string? existing)
    {
        var source = value.Type;

        if (TypeRules.Same(source, destination) && _rules.IsSimple(source))
        {
            return value;
        }

        if (_context.IsConfigured(source, destination))
        {
            return Nested(value, destination, existing);
        }

        if ((_rules.IsStringObjectDictionary(source) && _rules.IsComplexObject(destination)) ||
            (_rules.IsComplexObject(source) && _rules.IsStringObjectDictionaryTarget(destination)))
        {
            throw Unsupported("Dictionary object conversion.");
        }

        if (_rules.IsCollectionPair(source, destination))
        {
            return ConvertCollection(value, destination);
        }

        if (_rules.IsAssignableFrom(destination, source))
        {
            return TypeRules.Same(source, destination) ? value : Cast(value, destination);
        }

        var destinationUnderlying = TypeRules.NullableUnderlying(destination);
        var sourceUnderlying = TypeRules.NullableUnderlying(source);

        if (sourceUnderlying is not null)
        {
            var inner = Convert(new Expr(Deref(Primary(value.Code)) + ".Value", sourceUnderlying), destinationUnderlying ?? destination, null);

            return new Expr("(" + Primary(value.Code) + ".HasValue ? " + Cast(inner, destination).Code + " : default(" + Name(destination) + "))", destination);
        }

        if (destinationUnderlying is not null)
        {
            var inner = Cast(Convert(value, destinationUnderlying, null), destination);

            if (TypeRules.CanBeNull(source))
            {
                return new Expr("(" + NullCheck(value) + " ? default(" + Name(destination) + ") : " + inner.Code + ")", destination);
            }

            return inner;
        }

        if (destination.SpecialType == SpecialType.System_String)
        {
            var receiver = HidesToString(source) ? "((object)" + value.Code + ")" : Primary(value.Code);

            if (source.IsValueType)
            {
                return new Expr(receiver + ".ToString()", destination);
            }

            return new Expr("(" + NullCheck(value) + " ? default(string) : " + Deref(receiver) + ".ToString())", destination);
        }

        if (TypeRules.IsEnum(source) && TypeRules.IsEnum(destination))
        {
            if (EnumsShareNamesAndValues((INamedTypeSymbol)source, (INamedTypeSymbol)destination))
            {
                return CastThroughUnderlying(value, EnumUnderlying(source), destination);
            }

            return new Expr(Helpers + ".EnumByName<" + Name(source) + ", " + Name(destination) + ">(" + value.Code + ")", destination);
        }

        if (TypeRules.IsEnum(source) && TypeRules.IsNumeric(destination))
        {
            return CastThroughUnderlying(value, EnumUnderlying(source), destination);
        }

        if (TypeRules.IsNumeric(source) && TypeRules.IsEnum(destination))
        {
            return CastThroughUnderlying(value, EnumUnderlying(destination), destination);
        }

        if (source.SpecialType == SpecialType.System_String)
        {
            return ConvertFromString(value, destination);
        }

        if (source.SpecialType == SpecialType.System_Object)
        {
            throw Unsupported("Object source conversion.");
        }

        if (TypeRules.IsConvertiblePrimitive(source) && TypeRules.IsConvertiblePrimitive(destination))
        {
            return new Expr("global::System.Convert.To" + ConvertName(destination) + "(" + value.Code + ")", destination);
        }

        if ((TypeRules.IsEnum(source) || TypeRules.IsConvertiblePrimitive(source)) && (TypeRules.IsEnum(destination) || TypeRules.IsConvertiblePrimitive(destination)))
        {
            throw Unsupported("Enum and bool/char conversion.");
        }

        if (!_rules.IsSimple(source) && !_rules.IsSimple(destination))
        {
            return Nested(value, destination, existing);
        }

        return UserDefinedConversion(value, destination);
    }

    private Expr UserDefinedConversion(Expr value, ITypeSymbol destination)
    {
        var source = value.Type;
        var conversion = ((CSharpCompilation)_rules.Compilation).ClassifyConversion(source, destination);

        if (!conversion.Exists || !conversion.IsUserDefined || conversion.MethodSymbol is not { Parameters.Length: 1 } method ||
            !TypeRules.Same(method.Parameters[0].Type, source) || !TypeRules.Same(method.ReturnType, destination) || !IsAccessible(method))
        {
            throw Unsupported("No conversion.");
        }

        var operators = source.GetMembers().Concat(destination.GetMembers())
            .OfType<IMethodSymbol>()
            .Count(m => m.MethodKind == MethodKind.Conversion &&
                        m.Parameters.Length == 1 &&
                        TypeRules.Same(m.Parameters[0].Type, source) &&
                        TypeRules.Same(m.ReturnType, destination));

        if (operators != 1)
        {
            throw Unsupported("Ambiguous conversion operator.");
        }

        return Cast(value, destination);
    }

    private Expr ConvertFromString(Expr value, ITypeSymbol destination)
    {
        if (TypeRules.IsEnum(destination))
        {
            return new Expr(Helpers + ".ParseEnum<" + Name(destination) + ">(" + value.Code + ")", destination);
        }

        if (_rules.ImplementsConvertible(destination))
        {
            return new Expr(Helpers + ".ChangeType<" + Name(destination) + ">(" + value.Code + ")", destination);
        }

        var parse = destination.GetMembers("Parse")
            .OfType<IMethodSymbol>()
            .FirstOrDefault(m => m.IsStatic &&
                                 m.DeclaredAccessibility == Accessibility.Public &&
                                 !m.IsGenericMethod &&
                                 m.Parameters.Length == 1 &&
                                 m.Parameters[0].RefKind == RefKind.None &&
                                 m.Parameters[0].Type.SpecialType == SpecialType.System_String);

        if (parse is null || !TypeRules.Same(parse.ReturnType, destination) || !IsAccessible(parse))
        {
            throw Unsupported("No Parse method.");
        }

        CheckObsolete(parse);

        var name = Name(destination);

        return new Expr("(global::System.String.IsNullOrEmpty(" + value.Code + ") ? default(" + name + ") : " + name + ".Parse(" + Deref(Primary(value.Code)) + "))", destination);
    }

    private Expr ConvertCollection(Expr value, ITypeSymbol destination)
    {
        var source = value.Type;

        if (_rules.TryGetDictionary(destination, out var destinationKey, out var destinationValue) &&
            _rules.TryGetDictionary(source, out var sourceKey, out var sourceValue) &&
            TypeRules.Same(destinationKey, sourceKey) &&
            _rules.IsAssignableFrom(destination, _rules.ConstructDictionary(destinationKey, destinationValue)))
        {
            var valueMap = ElementLambda(sourceValue, destinationValue);
            var pairs = "global::System.Collections.Generic.IEnumerable<global::System.Collections.Generic.KeyValuePair<" + Name(sourceKey) + ", " + Name(sourceValue) + ">>";
            var dictionary = new Expr(
                Helpers + ".ToDictionary<" + Name(sourceKey) + ", " + Name(sourceValue) + ", " + Name(destinationValue) + ">((" + pairs + ")" + Deref(Primary(value.Code)) + ", " + valueMap + ")",
                _rules.ConstructDictionary(destinationKey, destinationValue));

            return Cast(dictionary, destination);
        }

        var sourceElement = _rules.GetElementType(source)!;
        var destinationElement = _rules.GetElementType(destination)!;
        var enumerable = "(global::System.Collections.Generic.IEnumerable<" + Name(sourceElement) + ">)" + Deref(Primary(value.Code));
        var map = ElementLambda(sourceElement, destinationElement);
        var typeArguments = Name(sourceElement) + ", " + Name(destinationElement);

        if (destination is IArrayTypeSymbol array)
        {
            if (array.Rank != 1)
            {
                throw Unsupported("Multi-dimensional array.");
            }

            return new Expr(Helpers + ".ToArray<" + typeArguments + ">(" + enumerable + ", " + map + ")", destination);
        }

        if (_rules.IsSetType(destination, destinationElement))
        {
            return Cast(new Expr(Helpers + ".ToHashSet<" + typeArguments + ">(" + enumerable + ", " + map + ")", _rules.ConstructHashSet(destinationElement)), destination);
        }

        var list = _rules.ConstructList(destinationElement);

        if (_rules.IsAssignableFrom(destination, list))
        {
            return Cast(new Expr(Helpers + ".ToList<" + typeArguments + ">(" + enumerable + ", " + map + ")", list), destination);
        }

        if (destination is INamedTypeSymbol { TypeKind: TypeKind.Class, IsAbstract: false } named &&
            named.InstanceConstructors.Any(c => c.Parameters.Length == 0 && c.DeclaredAccessibility == Accessibility.Public) &&
            !HasRequiredMembers(named) &&
            _rules.ImplementsCollectionOf(destination, destinationElement))
        {
            return new Expr(Helpers + ".ToCollection<" + typeArguments + ", " + Name(destination) + ">(" + enumerable + ", " + map + ")", destination);
        }

        throw Unsupported("Unsupported collection.");
    }

    private string ElementLambda(ITypeSymbol source, ITypeSymbol destination)
    {
        var parameter = "item" + _lambdaCounter++;
        var body = Cast(Convert(new Expr(parameter, source), destination, null), destination);

        return "(" + Name(source) + " " + parameter + ") => " + Bang(body);
    }

    private Expr Nested(Expr value, ITypeSymbol destination, string? existing)
    {
        if ((destination.IsAbstract || destination.TypeKind == TypeKind.Interface) && !_context.IsConfigured(value.Type, destination))
        {
            throw Unsupported("Nested destination cannot be constructed.");
        }

        return new Expr(Helpers + ".MapNested<" + Name(value.Type) + ", " + Name(destination) + ">(mapper, " + Bang(value) + ", " + (existing ?? "default") + ")", destination);
    }

    private Expr Cast(Expr value, ITypeSymbol type)
    {
        if (TypeRules.Same(value.Type, type))
        {
            return value;
        }

        var operand = value.Type.IsValueType && TypeRules.NullableUnderlying(value.Type) is null ? Primary(value.Code) : Deref(Primary(value.Code));

        return new Expr("(" + Name(type) + ")" + operand, type);
    }

    private Expr CastThroughUnderlying(Expr value, ITypeSymbol underlying, ITypeSymbol destination)
    {
        return new Expr("unchecked((" + Name(destination) + ")(" + Name(underlying) + ")" + Primary(value.Code) + ")", destination);
    }

    private static ITypeSymbol EnumUnderlying(ITypeSymbol type)
    {
        return ((INamedTypeSymbol)type).EnumUnderlyingType ?? throw Unsupported("Unknown enum underlying type.");
    }

    private static bool EnumsShareNamesAndValues(INamedTypeSymbol source, INamedTypeSymbol destination)
    {
        foreach (var field in source.GetMembers().OfType<IFieldSymbol>().Where(f => f.HasConstantValue))
        {
            var match = destination.GetMembers(field.Name).OfType<IFieldSymbol>().FirstOrDefault(f => f.HasConstantValue);

            if (match is null)
            {
                return false;
            }

            var sourceValue = ToInt64(field.ConstantValue) ?? throw Unsupported("Enum value out of range.");
            var destinationValue = ToInt64(match.ConstantValue) ?? throw Unsupported("Enum value out of range.");

            if (sourceValue != destinationValue)
            {
                return false;
            }
        }

        return true;
    }

    private static long? ToInt64(object? value)
    {
        return value switch
        {
            sbyte number => number,
            byte number => number,
            short number => number,
            ushort number => number,
            int number => number,
            uint number => number,
            long number => number,
            ulong number when number <= long.MaxValue => (long)number,
            _ => null
        };
    }

    private static string ConvertName(ITypeSymbol type)
    {
        return type.SpecialType switch
        {
            SpecialType.System_Boolean => "Boolean",
            SpecialType.System_Char => "Char",
            SpecialType.System_SByte => "SByte",
            SpecialType.System_Byte => "Byte",
            SpecialType.System_Int16 => "Int16",
            SpecialType.System_UInt16 => "UInt16",
            SpecialType.System_Int32 => "Int32",
            SpecialType.System_UInt32 => "UInt32",
            SpecialType.System_Int64 => "Int64",
            SpecialType.System_UInt64 => "UInt64",
            SpecialType.System_Single => "Single",
            SpecialType.System_Double => "Double",
            SpecialType.System_Decimal => "Decimal",
            _ => throw Unsupported("Unsupported primitive.")
        };
    }

    private static bool HidesToString(ITypeSymbol type)
    {
        for (var current = type; current is not null && current.SpecialType != SpecialType.System_Object; current = current.BaseType)
        {
            if (current.GetMembers("ToString").OfType<IMethodSymbol>().Any(m => m.Parameters.Length == 0 && !m.IsStatic && !m.IsOverride))
            {
                return true;
            }
        }

        return false;
    }

    private string NullCheck(Expr value)
    {
        var code = Primary(value.Code);

        return HasEqualityOperator(value.Type) ? code + " == default(" + Name(value.Type) + ")" : code + " == null";
    }

    private static bool HasEqualityOperator(ITypeSymbol type)
    {
        if (type.IsValueType || type.SpecialType == SpecialType.System_String)
        {
            return false;
        }

        for (var current = type; current is not null; current = current.BaseType)
        {
            if (current.GetMembers("op_Equality").Length > 0)
            {
                return true;
            }
        }

        return false;
    }

    private bool IsAccessible(ISymbol symbol)
    {
        return _rules.Compilation.IsSymbolAccessibleWithin(symbol, _rules.Compilation.Assembly);
    }

    private static void CheckObsolete(ISymbol symbol)
    {
        foreach (var attribute in symbol.GetAttributes())
        {
            if (attribute.AttributeClass?.ToDisplayString() == "System.ObsoleteAttribute" &&
                attribute.ConstructorArguments.Length == 2 &&
                attribute.ConstructorArguments[1].Value is true)
            {
                throw Unsupported("Obsolete member.");
            }
        }
    }

    private string Name(ITypeSymbol type)
    {
        CheckNameable(type);

        return type.ToDisplayString(TypeFormat);
    }

    private void CheckNameable(ITypeSymbol type)
    {
        switch (type)
        {
            case IArrayTypeSymbol array:
                CheckNameable(array.ElementType);

                return;
            case INamedTypeSymbol named:
                if (named.IsTupleType || named.IsAnonymousType || named.IsRefLikeType || named.TypeKind == TypeKind.Error || named.IsUnboundGenericType || !IsAccessible(named))
                {
                    throw Unsupported("Type cannot be referenced from generated code.");
                }

                for (var current = named; current is not null; current = current.ContainingType)
                {
                    if (current.IsFileLocal)
                    {
                        throw Unsupported("File-local type.");
                    }
                }

                foreach (var argument in named.TypeArguments)
                {
                    CheckNameable(argument);
                }

                return;
            default:
                throw Unsupported("Type cannot be referenced from generated code.");
        }
    }

    private static string Escape(string name)
    {
        return SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None ? "@" + name : name;
    }

    private static string Bang(Expr value)
    {
        if (value.Type.IsValueType && TypeRules.NullableUnderlying(value.Type) is null)
        {
            return value.Code;
        }

        return Deref(Primary(value.Code));
    }

    private static string Deref(string code)
    {
        return code.EndsWith("!", StringComparison.Ordinal) ? code : code + "!";
    }

    private static string Primary(string code)
    {
        if (code.Length > 0 && code.All(c => char.IsLetterOrDigit(c) || c is '_' or '@' or '.' or ':' or '!'))
        {
            return code;
        }

        if (code.Length > 1 && code[0] == '(' && ClosingParenthesis(code) == code.Length - 1)
        {
            return code;
        }

        return "(" + code + ")";
    }

    private static int ClosingParenthesis(string code)
    {
        var depth = 0;
        var inString = false;

        for (var i = 0; i < code.Length; i++)
        {
            var c = code[i];

            if (inString)
            {
                if (c == '\\')
                {
                    i++;
                }
                else if (c == '"')
                {
                    inString = false;
                }

                continue;
            }

            if (c == '"')
            {
                inString = true;
            }
            else if (c == '(')
            {
                depth++;
            }
            else if (c == ')')
            {
                depth--;

                if (depth == 0)
                {
                    return i;
                }
            }
        }

        return -1;
    }
}