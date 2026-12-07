using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

/// <summary>Self-tests of <see cref="ProbeSourceScan"/> (issue #96): reformatting a guarded method keeps it guarded, and a
/// missing, misplaced or weakened guard is reported; text in comments and literals is never read as code.</summary>
public sealed class ProbeSourceScanTests
{
    private const string Sample = """
        namespace Sample;

        internal sealed class Probe
        {
            private readonly Dictionary<string, int> map = new(StringComparer.Ordinal);
            private const string Fake = "private void FakeInString() { if (!Survey) return; } {";
            private const string Verbatim = @"private void FakeVerbatim() ""{"" {";
            private const char Brace = '{';
            private bool Survey => mode == 1;
            // ==== SURVEY WRITES
            // private void Commented() { if (!Survey) return; }
            private void Plain()
            {
                if (!Survey) return;
                Write();
            }

            private void SameLine() {   if ( ! Survey )   return ;  }

            private static (int Lo, int Hi)? Tuple(
                int a,
                string b = "(x)")
            {
                // a comment before the guard
                if (!Survey || a < 0) return null;
                return (a, a);
            }

            [Obsolete]
            internal Dictionary<string, object?>? Braced(Func<int, int> f)
            {
                if (!Survey) { return null; }
                var text = $"value {(f(1) > 0 ? "}" : "{")} done";
                return null;
            }

            private void Throws()
            {
                if (!Survey) throw new InvalidOperationException("survey only");
            }

            private void Missing()
            {
                Write();
            }

            private void Second()
            {
                Write();
                if (!Survey) return;
            }

            private void Inverted()
            {
                if (Survey) return;
            }

            private void OtherFlag()
            {
                if (!SurveyMode) return;
            }

            private void Weakened()
            {
                if (!Survey && map.Count > 0) return;
            }

            private void ReturnsValue()
            {
                if (!Survey) return false;
            }

            private void Expression() => Write();

            private void WithLocal()
            {
                if (!Survey) return;
                static void Local() { }
                Local();
            }
            // ==== END SURVEY WRITES
            private void After() { }
        }
        """;

    [Fact]
    public void FindsMemberMethodsByDepthAndIgnoresCommentsAndLiterals()
    {
        var masked = ProbeSourceScan.Mask(Sample);
        Assert.Equal(Sample.Length, masked.Length);
        Assert.DoesNotContain("FakeInString", masked);
        Assert.DoesNotContain("FakeVerbatim", masked);
        Assert.DoesNotContain("Commented", masked);
        Assert.DoesNotContain("survey only", masked);
        Assert.Equal(Sample.Count(c => c == '\n'), masked.Count(c => c == '\n'));
        var start = Sample.IndexOf("// ==== SURVEY WRITES", StringComparison.Ordinal);
        var end = Sample.IndexOf("// ==== END SURVEY WRITES", StringComparison.Ordinal);
        var methods = ProbeSourceScan.Methods(masked, start, end);
        Assert.Equal(["Plain", "SameLine", "Tuple", "Braced", "Throws", "Missing", "Second", "Inverted", "OtherFlag", "Weakened", "ReturnsValue",
            "Expression", "WithLocal"], methods.Select(m => m.Name).ToArray());
        Assert.Equal(["Plain", "SameLine", "Tuple", "Braced", "Throws", "WithLocal"],
            methods.Where(m => ProbeSourceScan.IsSurveyGuard(m.FirstStatement)).Select(m => m.Name).ToArray());
        Assert.Null(methods.Single(m => m.Name == "Expression").FirstStatement);
        // A body is the text between the method's own braces (an interpolated string with braces does not end it).
        var braced = methods.Single(m => m.Name == "Braced");
        Assert.Contains("var text = ", braced.Body(Sample), StringComparison.Ordinal);
        Assert.Contains("return null;", braced.Body(Sample)[braced.Body(Sample).IndexOf("var text", StringComparison.Ordinal)..], StringComparison.Ordinal);
        Assert.Equal("After", ProbeSourceScan.Method(masked, "After").Name);
        Assert.Throws<InvalidOperationException>(() => ProbeSourceScan.Method(masked, "Local"));
    }

    [Theory]
    [InlineData("if(!Survey)return", true)]
    [InlineData("if(!Survey)returnnull", true)]
    [InlineData("if(!Survey){return", true)]
    [InlineData("if(!Survey)thrownewInvalidOperationException(", true)]
    [InlineData("if(!Survey||x.Count>0)return", true)]
    [InlineData("if(Survey)return", false)]
    [InlineData("if(!SurveyMode)return", false)]
    [InlineData("if(!Survey&&x)return", false)]
    [InlineData("if(!Survey)returnfalse", false)]
    [InlineData("Write()", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void SurveyGuardShape(string? first, bool guarded) => Assert.Equal(guarded, ProbeSourceScan.IsSurveyGuard(first));
}
