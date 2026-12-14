using System.Text.Json;
using InovanceAutoshop.Worker;
using Xunit;

namespace InovanceAutoshop.Tests;

public class ReviewTests
{
    static ProjectReview Scan(object spec) => ProjectReview.Scan(JsonSerializer.SerializeToElement(spec));

    [Fact]
    public void RangeAndAlias()
    {
        var r = Scan(new
        {
            variables = new object[]{
                new {name="A",softElem="D0",dataType="ARRAY[0..1] OF REAL"},
                new {name="B",softElem="D3"},new {name="C",softElem="D4"},
                new {name="Lamp",softElem="Y7"}},
            pous = new object[] { new { name = "MAIN", il = "LD X7\nOUT Lamp" }, new { name = "SBR_1", code = "Y07 := TRUE;" } }
        });
        Assert.Single(r.findings, f => f.rule == "OVERLAP");
        Assert.Contains(r.findings, f => f.rule == "MULTI_WRITE");
        Assert.Contains("C", r.unreferenced);
    }

    [Theory]
    [InlineData("LD X8\nOUT Y0", "OCTAL")]
    [InlineData("LD X7\nSET Y0", "NO_RESET")]
    [InlineData("LD X0\nMPS\nOUT Y0", "STACK")]
    [InlineData("LD X0\nOUT T0 K1\nLD X1\nOUT T0 K3", "TIMER_REUSE")]
    [InlineData("LD X0\nOUT Y0\nLD X1\nOUT Y00", "MULTI_WRITE")]
    [InlineData("LD X0\nOUT X1", "INPUT_WRITE")]
    public void Logic(string il, string rule) =>
        Assert.Contains(Scan(new { il }).findings, f => f.rule == rule);

    [Fact]
    public void NoFalseAlarms()
    {
        var r = Scan(new { il = "// X8\nLD X7\nOR Y10\nOUT Y10\nLD X10\nSET M1\nLD X11\nRST M1" });
        Assert.Empty(r.findings);
        Assert.Empty(Scan(new { code = "(* X8 *) IF A THEN Y0 := TRUE; ELSE Y0 := FALSE; END_IF;" }).findings);
    }

    [Fact]
    public void DuplicateNamesAcrossTables()
    {
        var r = Scan(new { variables = new[] { new { name = "Test" } }, variableTables = new[] { new { variables = new[] { new { name = "TEST" } } } } });
        Assert.False(r.ok);
        Assert.Contains(r.findings, f => f.rule == "DUP_NAME");
    }
}
