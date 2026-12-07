using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace BiUM.BiMapper.Generators;

internal sealed class LambdaTranslation
{
    public LambdaTranslation(string parameterName, ITypeSymbol parameterType, ITypeSymbol returnType, string body, IReadOnlyList<(string Code, ITypeSymbol Type)> targets)
    {
        ParameterName = parameterName;
        ParameterType = parameterType;
        ReturnType = returnType;
        Body = body;
        Targets = targets;
    }

    public string ParameterName { get; }

    public ITypeSymbol ParameterType { get; }

    public ITypeSymbol ReturnType { get; }

    public string Body { get; }

    public IReadOnlyList<(string Code, ITypeSymbol Type)> Targets { get; }
}

internal sealed class LambdaTranslator
{
    private readonly SemanticModel _model;
    private readonly LambdaExpressionSyntax _lambda;
    private readonly Func<ITypeSymbol, string> _typeName;
    private readonly List<(string Code, ITypeSymbol Type)> _targets = [];
    private readonly HashSet<string> _keys = new(StringComparer.Ordinal);

    private LambdaTranslator(SemanticModel model, LambdaExpressionSyntax lambda, Func<ITypeSymbol, string> typeName)
    {
        _model = model;
        _lambda = lambda;
        _typeName = typeName;
    }

    public static LambdaTranslation Translate(LambdaExpressionSyntax lambda, SemanticModel model, Func<ITypeSymbol, string> typeName)
    {
        if (lambda.Body is not ExpressionSyntax body || body.ContainsDirectives || model.GetSymbolInfo(lambda).Symbol is not IMethodSymbol { Parameters.Length: 1 } method)
        {
            throw new NotGeneratableException("MapFrom must be an expression lambda with one parameter.");
        }

        var parameterName = lambda switch
        {
            SimpleLambdaExpressionSyntax simple => simple.Parameter.Identifier.Text,
            ParenthesizedLambdaExpressionSyntax parenthesized => parenthesized.ParameterList.Parameters[0].Identifier.Text,
            _ => throw new NotGeneratableException("Unsupported lambda.")
        };

        var translator = new LambdaTranslator(model, lambda, typeName);

        translator.Walk(body);

        var code = translator.TranslateWithoutTrivia(body);

        return new LambdaTranslation(parameterName, method.Parameters[0].Type, method.ReturnType, code, translator._targets);
    }

    private static string WithTrivia(SyntaxNode node, string text)
    {
        return node.GetLeadingTrivia().ToFullString() + text + node.GetTrailingTrivia().ToFullString();
    }

    private string TranslateWithoutTrivia(SyntaxNode node)
    {
        return StripTrivia(node, TranslateNode(node));
    }

    private static string StripTrivia(SyntaxNode node, string text)
    {
        var leading = node.GetLeadingTrivia().ToFullString().Length;
        var trailing = node.GetTrailingTrivia().ToFullString().Length;

        return text.Substring(leading, text.Length - leading - trailing);
    }

    private string TranslateNode(SyntaxNode node)
    {
        switch (node)
        {
            case ThisExpressionSyntax:
            case BaseExpressionSyntax:
            case QueryExpressionSyntax:
            case AwaitExpressionSyntax:
            case TupleExpressionSyntax:
            case TupleTypeSyntax:
            case RefTypeSyntax:
            case RefExpressionSyntax:
            case StackAllocArrayCreationExpressionSyntax:
                throw new NotGeneratableException("Unsupported syntax in MapFrom.");
            case InvocationExpressionSyntax invocation:
                return TranslateInvocation(invocation);
            case MemberAccessExpressionSyntax access when access.IsKind(SyntaxKind.SimpleMemberAccessExpression):
                return TranslateMemberAccess(access);
            case SimpleNameSyntax name:
                return TranslateSimpleName(name);
            case NullableTypeSyntax nullable:
                return TranslateNullableType(nullable);
            case QualifiedNameSyntax:
            case AliasQualifiedNameSyntax:
                return TranslateQualifiedName((NameSyntax)node);
            case ObjectCreationExpressionSyntax:
            case ImplicitObjectCreationExpressionSyntax:
            case ElementAccessExpressionSyntax:
            case BinaryExpressionSyntax:
            case PrefixUnaryExpressionSyntax:
            case PostfixUnaryExpressionSyntax:
            case CastExpressionSyntax:
                CheckSymbol(_model.GetSymbolInfo(node).Symbol);

                break;
        }

        return TranslateChildren(node);
    }

    private string TranslateChildren(SyntaxNode node)
    {
        var builder = new StringBuilder();

        foreach (var child in node.ChildNodesAndTokens())
        {
            if (child.IsToken)
            {
                builder.Append(child.AsToken().ToFullString());
            }
            else
            {
                builder.Append(TranslateNode(child.AsNode()!));
            }
        }

        return builder.ToString();
    }

    private string TranslateInvocation(InvocationExpressionSyntax invocation)
    {
        var constant = _model.GetConstantValue(invocation);

        if (constant.HasValue && invocation.Expression is IdentifierNameSyntax { Identifier.ValueText: "nameof" })
        {
            return WithTrivia(invocation, constant.Value is string text ? SymbolDisplay.FormatLiteral(text, quote: true) : throw new NotGeneratableException("Unsupported nameof."));
        }

        if (_model.GetSymbolInfo(invocation).Symbol is not IMethodSymbol method)
        {
            throw new NotGeneratableException("Unresolved invocation in MapFrom.");
        }

        CheckSymbol(method);

        if (method.MethodKind != MethodKind.ReducedExtension || invocation.Expression is not MemberAccessExpressionSyntax access)
        {
            return TranslateChildren(invocation);
        }

        var definition = method.ReducedFrom ?? throw new NotGeneratableException("Unresolved extension method.");
        var typeArguments = access.Name is GenericNameSyntax generic ? TranslateWithoutTrivia(generic.TypeArgumentList) : string.Empty;
        var arguments = new List<string> { TranslateWithoutTrivia(access.Expression) };

        arguments.AddRange(invocation.ArgumentList.Arguments.Select(TranslateWithoutTrivia));

        var call = _typeName(definition.ContainingType) + "." + access.Name.Identifier.Text + typeArguments + "(" + string.Join(", ", arguments) + ")";

        return WithTrivia(invocation, call);
    }

    private string TranslateMemberAccess(MemberAccessExpressionSyntax access)
    {
        var symbol = _model.GetSymbolInfo(access).Symbol;

        if (symbol is ITypeSymbol type)
        {
            return WithTrivia(access, _typeName(type));
        }

        if (symbol is INamespaceSymbol)
        {
            return access.ToFullString();
        }

        if (symbol is null && access.Parent is not InvocationExpressionSyntax)
        {
            throw new NotGeneratableException("Unresolved member access in MapFrom.");
        }

        CheckSymbol(symbol);

        return TranslateNode(access.Expression) + access.OperatorToken.ToFullString() + TranslateMemberName(access.Name);
    }

    private string TranslateMemberName(SimpleNameSyntax name)
    {
        if (name is GenericNameSyntax generic)
        {
            return generic.Identifier.ToFullString() + TranslateChildren(generic.TypeArgumentList);
        }

        return name.ToFullString();
    }

    private string TranslateSimpleName(SimpleNameSyntax name)
    {
        if (name.Parent is NameColonSyntax or NameEqualsSyntax)
        {
            return name.ToFullString();
        }

        if (name.Parent is AssignmentExpressionSyntax assignment && assignment.Left == name && assignment.Parent is InitializerExpressionSyntax)
        {
            return name.ToFullString();
        }

        var symbol = _model.GetSymbolInfo(name).Symbol;

        switch (symbol)
        {
            case ITypeParameterSymbol:
                throw new NotGeneratableException("Type parameters are not supported in MapFrom.");
            case ITypeSymbol type:
                return WithTrivia(name, _typeName(type));
            case INamespaceSymbol:
                return name.ToFullString();
            case IParameterSymbol:
            case ILocalSymbol:
            case IRangeVariableSymbol:
                if (IsDeclaredInside(symbol))
                {
                    return name.ToFullString();
                }

                throw new NotGeneratableException("Captured variables are not supported in MapFrom.");
            case IMethodSymbol { MethodKind: MethodKind.LocalFunction }:
                throw new NotGeneratableException("Local functions are not supported in MapFrom.");
            case null:
                throw new NotGeneratableException("Unresolved name in MapFrom.");
        }

        if (!symbol.IsStatic)
        {
            throw new NotGeneratableException("Instance members of the declaring type are not supported in MapFrom.");
        }

        CheckSymbol(symbol);

        return WithTrivia(name, _typeName(symbol.ContainingType) + "." + StripTrivia(name, TranslateMemberName(name)));
    }

    private string TranslateNullableType(NullableTypeSyntax nullable)
    {
        var type = _model.GetTypeInfo(nullable).Type;

        if (type is not null && !type.IsValueType)
        {
            return WithTrivia(nullable, TranslateWithoutTrivia(nullable.ElementType));
        }

        return TranslateChildren(nullable);
    }

    private string TranslateQualifiedName(NameSyntax name)
    {
        var symbol = _model.GetSymbolInfo(name).Symbol;

        if (symbol is ITypeSymbol type and not ITypeParameterSymbol)
        {
            return WithTrivia(name, _typeName(type));
        }

        if (symbol is INamespaceSymbol)
        {
            return name.ToFullString();
        }

        throw new NotGeneratableException("Unsupported qualified name in MapFrom.");
    }

    private void CheckSymbol(ISymbol? symbol)
    {
        if (symbol is null || symbol is INamespaceSymbol)
        {
            return;
        }

        if (symbol is IMethodSymbol { ReducedFrom: { } reduced })
        {
            symbol = reduced;
        }

        if (symbol is ITypeSymbol type)
        {
            _typeName(type);

            return;
        }

        if (symbol.ContainingType is { } containing)
        {
            _typeName(containing);

            if (IsFileLocal(containing))
            {
                throw new NotGeneratableException("File-local types are not supported.");
            }
        }

        if (!_model.Compilation.IsSymbolAccessibleWithin(symbol, _model.Compilation.Assembly))
        {
            throw new NotGeneratableException("Inaccessible member in MapFrom.");
        }
    }

    private static bool IsFileLocal(INamedTypeSymbol type)
    {
        for (var current = type; current is not null; current = current.ContainingType)
        {
            if (current.IsFileLocal)
            {
                return true;
            }
        }

        return false;
    }

    private bool IsDeclaredInside(ISymbol symbol)
    {
        return symbol.DeclaringSyntaxReferences.Any(r => r.SyntaxTree == _lambda.SyntaxTree && _lambda.Span.Contains(r.Span));
    }

    private void Walk(ExpressionSyntax expression)
    {
        if (_model.GetConstantValue(expression).HasValue)
        {
            return;
        }

        switch (expression)
        {
            case ParenthesizedExpressionSyntax parenthesized:
                Walk(parenthesized.Expression);

                return;
            case PostfixUnaryExpressionSyntax suppression when suppression.IsKind(SyntaxKind.SuppressNullableWarningExpression):
                Walk(suppression.Operand);

                return;
            case ConditionalExpressionSyntax:
            case LambdaExpressionSyntax:
            case AnonymousMethodExpressionSyntax:
            case TypeOfExpressionSyntax:
            case DefaultExpressionSyntax:
            case LiteralExpressionSyntax:
            case SimpleNameSyntax:
                return;
            case MemberAccessExpressionSyntax access when access.IsKind(SyntaxKind.SimpleMemberAccessExpression):
                WalkMemberAccess(access);

                return;
            case InvocationExpressionSyntax invocation:
                WalkInvocation(invocation);

                return;
            case ElementAccessExpressionSyntax element:
                WalkElementAccess(element);

                return;
        }

        WalkChildren(expression);
    }

    private void WalkChildren(SyntaxNode node)
    {
        foreach (var child in node.ChildNodes())
        {
            if (child is ExpressionSyntax expression)
            {
                Walk(expression);
            }
            else
            {
                WalkChildren(child);
            }
        }
    }

    private void WalkArguments(BaseArgumentListSyntax arguments)
    {
        foreach (var argument in arguments.Arguments)
        {
            Walk(argument.Expression);
        }
    }

    private void WalkMemberAccess(MemberAccessExpressionSyntax access)
    {
        var symbol = _model.GetSymbolInfo(access).Symbol;

        if (symbol is null or ITypeSymbol or INamespaceSymbol || symbol.IsStatic)
        {
            return;
        }

        if (symbol is IMethodSymbol)
        {
            Walk(access.Expression);

            return;
        }

        if (symbol is IPropertySymbol { Name: "Length" } && _model.GetTypeInfo(access.Expression).Type is IArrayTypeSymbol { Rank: 1 })
        {
            Walk(access.Expression);

            return;
        }

        Walk(access.Expression);
        AddTarget(access.Expression);
    }

    private void WalkInvocation(InvocationExpressionSyntax invocation)
    {
        if (_model.GetSymbolInfo(invocation).Symbol is not IMethodSymbol method)
        {
            throw new NotGeneratableException("Unresolved invocation in MapFrom.");
        }

        if (invocation.Expression is MemberAccessExpressionSyntax access && access.IsKind(SyntaxKind.SimpleMemberAccessExpression))
        {
            if (method.MethodKind == MethodKind.ReducedExtension)
            {
                Walk(access.Expression);
            }
            else if (method.MethodKind == MethodKind.DelegateInvoke)
            {
                Walk(access);
            }
            else if (!method.IsStatic)
            {
                Walk(access.Expression);
                AddTarget(access.Expression);
            }
        }
        else if (method.MethodKind == MethodKind.DelegateInvoke)
        {
            Walk(invocation.Expression);
        }

        WalkArguments(invocation.ArgumentList);
    }

    private void WalkElementAccess(ElementAccessExpressionSyntax element)
    {
        Walk(element.Expression);

        if (_model.GetTypeInfo(element.Expression).Type is not IArrayTypeSymbol { Rank: 1 })
        {
            AddTarget(element.Expression);
        }

        WalkArguments(element.ArgumentList);
    }

    private void AddTarget(ExpressionSyntax expression)
    {
        while (true)
        {
            if (expression is ParenthesizedExpressionSyntax parenthesized)
            {
                expression = parenthesized.Expression;
            }
            else if (expression is PostfixUnaryExpressionSyntax suppression && suppression.IsKind(SyntaxKind.SuppressNullableWarningExpression))
            {
                expression = suppression.Operand;
            }
            else
            {
                break;
            }
        }

        if (expression is LiteralExpressionSyntax || _model.GetConstantValue(expression).HasValue)
        {
            return;
        }

        if (expression is IdentifierNameSyntax && _model.GetSymbolInfo(expression).Symbol is IParameterSymbol)
        {
            return;
        }

        var type = _model.GetTypeInfo(expression).Type ?? throw new NotGeneratableException("Unresolved type in MapFrom.");

        if (!TypeRules.CanBeNull(type))
        {
            return;
        }

        var code = TranslateWithoutTrivia(expression);
        var key = new string(code.Where(c => !char.IsWhiteSpace(c)).ToArray());

        if (_keys.Add(key))
        {
            _targets.Add((code, type));
        }
    }
}