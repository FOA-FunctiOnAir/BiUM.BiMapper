using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using System.Collections.Immutable;

namespace BiUM.BiMapper.Generators.Tests;

internal static class CompilationFactory
{
    private static readonly CSharpParseOptions ParseOptions = new(LanguageVersion.Latest);
    private static readonly MetadataReference[] References = CreateReferences();

    public static CSharpCompilation Create(params string[] sources)
    {
        return CSharpCompilation.Create(
            "BiMapperGeneratorSample",
            sources.Select(s => CSharpSyntaxTree.ParseText(s, ParseOptions)),
            References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
    }

    public static GeneratorResult RunGenerator(params string[] sources)
    {
        var compilation = Create(sources);
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new MapGenerator().AsSourceGenerator()], parseOptions: ParseOptions);

        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var generatorDiagnostics);

        var generated = driver.GetRunResult().GeneratedTrees.Select(t => t.ToString()).FirstOrDefault();

        return new GeneratorResult(compilation, output, generatorDiagnostics, generated);
    }

    public static async Task<ImmutableArray<Diagnostic>> RunAnalyzer(params string[] sources)
    {
        var compilation = Create(sources);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();

        if (errors.Count > 0)
        {
            throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
        }

        return await compilation.WithAnalyzers([new MapAnalyzer()]).GetAnalyzerDiagnosticsAsync();
    }

    private static MetadataReference[] CreateReferences()
    {
        var excluded = typeof(CompilationFactory).Assembly.Location;
        var trusted = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator);

        return trusted
            .Append(typeof(Mapper).Assembly.Location)
            .Where(p => !string.Equals(p, excluded, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
            .ToArray();
    }
}

internal sealed record GeneratorResult(Compilation Input, Compilation Output, ImmutableArray<Diagnostic> GeneratorDiagnostics, string? Generated)
{
    public IReadOnlyList<Diagnostic> OutputDiagnostics => Output.GetDiagnostics().Where(d => d.Severity >= DiagnosticSeverity.Warning).ToList();

    public IReadOnlyList<Diagnostic> GeneratedDiagnostics => OutputDiagnostics.Where(d => d.Location.SourceTree?.FilePath.EndsWith(".g.cs", StringComparison.Ordinal) == true).ToList();
}