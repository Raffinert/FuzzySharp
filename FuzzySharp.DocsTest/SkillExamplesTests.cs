using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Raffinert.FuzzySharp.DocsTest;

/// <summary>
/// Keeps skills/raffinert-fuzzysharp/SKILL.md in step with the library: every C# block
/// must compile and run, and the namespace block must name the namespace of each type.
/// </summary>
public class SkillExamplesTests
{
    private static readonly string SkillPath = Path.Combine(AppContext.BaseDirectory, "SKILL.md");

    private static readonly Assembly Library = typeof(Fuzz).Assembly;

    // Variables that the examples use without declaring them. Fields, so that an
    // example may declare a local with the same name.
    private const string Prelude = """
        static string query = "new york mets at atlanta braves";
        static string[] candidates = { "new york mets vs atlanta braves", "chicago cubs vs new york mets" };
        static string[] largeChoices = { "google", "bing", "facebook", "linkedin", "twitter", "googleplus" };
        static string[] choiceSet1 = { "new york mets", "new york yankees", "atlanta braves" };
        static string[] queries = { "new york mets", "chicago cubs" };
        static string[] choices = { "New York Yankees", "Chicago Cubs", "New York Mets" };
        """;

    private static List<string> CSharpBlocks()
    {
        var text = File.ReadAllText(SkillPath).Replace("\r\n", "\n");
        return Regex.Matches(text, "```csharp\n(.*?)```", RegexOptions.Singleline)
            .Select(m => m.Groups[1].Value)
            .ToList();
    }

    private static bool IsUsingBlock(string block) =>
        block.Split('\n').All(l => l.Trim().Length == 0 || l.TrimStart().StartsWith("using ", StringComparison.Ordinal));

    public static IEnumerable<object[]> Examples() =>
        CSharpBlocks().Where(b => !IsUsingBlock(b)).Select((b, i) => new object[] { i, b });

    [Fact]
    public void SkillHasExamplesAndOneNamespaceBlock()
    {
        var blocks = CSharpBlocks();
        Assert.Single(blocks, IsUsingBlock);
        Assert.True(blocks.Count >= 6, $"Expected the skill's C# examples, found {blocks.Count} blocks.");
    }

    [Theory]
    [MemberData(nameof(Examples))]
    public void ExampleCompilesAndRuns(int index, string example)
    {
        var usings = CSharpBlocks().Single(IsUsingBlock);
        var source = $$"""
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using System.Threading.Tasks;
            {{usings}}

            public static class Example
            {
            {{Prelude}}

                public static void Run()
                {
            #line 1
            {{example}}
                }
            }
            """;

        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))
            .Split(Path.PathSeparator)
            .Append(Library.Location)
            .Select(p => MetadataReference.CreateFromFile(p));

        var compilation = CSharpCompilation.Create(
            $"SkillExample{index}",
            new[] { CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest)) },
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var stream = new MemoryStream();
        var emit = compilation.Emit(stream);
        var errors = emit.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(emit.Success, $"Example {index} does not compile:\n{string.Join("\n", errors)}\n\n{example}");

        var assembly = Assembly.Load(stream.ToArray());
        assembly.GetType("Example")!.GetMethod("Run")!.Invoke(null, null);
    }

    // "using Raffinert.FuzzySharp.Extractor; // ExtractedResult<T>": each type named in the
    // comment must be public in that namespace. "Token*Scorer" must match at least one type.
    [Fact]
    public void NamespaceCommentsNameTypesOfThatNamespace()
    {
        var usings = CSharpBlocks().Single(IsUsingBlock);
        var publicTypes = Library.GetExportedTypes();
        var checkedTypes = 0;

        foreach (Match line in Regex.Matches(usings, @"using\s+([\w.]+);\s*//(.*)"))
        {
            var ns = line.Groups[1].Value;
            Assert.Contains(publicTypes, t => t.Namespace == ns);

            foreach (var raw in line.Groups[2].Value.Split(','))
            {
                var name = Regex.Replace(raw.Trim(), "<.*>$", "");
                var pattern = "^" + Regex.Escape(name).Replace(@"\*", @"\w*") + "(`\\d+)?$";
                var inNamespace = publicTypes.Where(t => t.Namespace == ns && Regex.IsMatch(t.Name, pattern)).ToList();
                Assert.True(inNamespace.Count > 0,
                    $"{name} is not in {ns}; found in: {string.Join(", ", publicTypes.Where(t => Regex.IsMatch(t.Name, pattern)).Select(t => t.Namespace).Distinct())}");
                checkedTypes++;
            }
        }

        Assert.True(checkedTypes >= 20, $"Only {checkedTypes} types were checked.");
    }
}
