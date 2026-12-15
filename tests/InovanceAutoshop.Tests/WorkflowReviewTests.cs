using System.Text.Json;
using InovanceAutoshop.McpServer;
using Xunit;

namespace InovanceAutoshop.Tests;

public sealed class WorkflowReviewTests : IDisposable
{
    readonly string project = Directory.CreateTempSubdirectory("autoshop-plan-review-").FullName;
    string Hcp => Path.Combine(project, "demo.hcp");
    string Bus => Path.Combine(project, "EtherCat.dat");
    public WorkflowReviewTests()
    {
        File.WriteAllText(Hcp, "original project");
        File.WriteAllText(Bus, "original bus");
    }
    public void Dispose() => Directory.Delete(project, true);

    [Theory]
    [InlineData("Struct", "Sample.stru")]
    [InlineData("Var", "Example.gvt")]
    [InlineData("Var", "功能块实例.fbi")]
    [InlineData("Axis", "EtherCat.dat")]
    [InlineData("Slave", "EtherCat.dat")]
    public void RejectsSameLengthChangesAndLegacyPlans(string kind, string name)
    {
        var path = Path.Combine(project, name);
        File.WriteAllText(path, "ID=1;mode=0");
        var when = File.GetLastWriteTimeUtc(path);
        var hash = LivePlanGuard.Capture(project, kind);
        LivePlanGuard.Check(project, kind, hash);
        Assert.Throws<IOException>(() => LivePlanGuard.Check(project, kind, null));
        File.WriteAllText(path, "ID=1;mode=1");
        File.SetLastWriteTimeUtc(path, when);
        Assert.Throws<IOException>(() => LivePlanGuard.Check(project, kind, hash));
    }

    [Fact]
    public void NewVariableTableInvalidatesPlan()
    {
        var hash = LivePlanGuard.Capture(project, "Var");
        File.WriteAllText(Path.Combine(project, "new.gvt"), "new");
        Assert.Throws<IOException>(() => LivePlanGuard.Check(project, "Var", hash));
    }

    [Fact]
    public void AxisRollbackRestoresBothFilesOnReadbackFailure()
    {
        byte[] hcp = File.ReadAllBytes(Hcp), bus = File.ReadAllBytes(Bus);
        var failure = Assert.Throws<IOException>(() =>
            LivePlanGuard.CommitAxis(Bus, bus, [2], Hcp, hcp, [3], () =>
            {
                Assert.Equal(new byte[]{2}, File.ReadAllBytes(Bus));
                Assert.Equal(new byte[]{3}, File.ReadAllBytes(Hcp));
                throw new IOException("injected failure");
            }));
        Assert.Equal("injected failure", failure.Message);
        Assert.Equal(hcp, File.ReadAllBytes(Hcp));
        Assert.Equal(bus, File.ReadAllBytes(Bus));
    }

    [Fact]
    public void AxisCounterConflictStopsBeforeBusWrite()
    {
        var bus = File.ReadAllBytes(Bus);
        Assert.Throws<IOException>(() => LivePlanGuard.CommitAxis(Bus, bus, [2], Hcp, [99], [3], () => {}));
        Assert.Equal(bus, File.ReadAllBytes(Bus));
    }

    [Fact]
    public void SlaveResultNeverReportsAppliedMappings()
    {
        var result = JsonSerializer.SerializeToElement(LivePlanGuard.SlavePreview(1, 2, 2, "Mock"));
        Assert.True(result.GetProperty("previewOnly").GetBoolean());
        Assert.False(result.GetProperty("projectModified").GetBoolean());
        Assert.False(result.GetProperty("mappingsAllocated").GetBoolean());
        Assert.Throws<IOException>(() => LivePlanGuard.SlavePreview(1, 3, 2, "Mock"));
    }

    [Theory]
    [InlineData("AutoShop", "试图执行的操作不受支持。", 1, 1, "确定", true)]
    [InlineData("AutoShop", "试图执行的操作不受支持。继续吗？", 1, 1, "确定", false)]
    [InlineData("AutoShop", "试图执行的操作不受支持。", 2, 1, "确定", false)]
    [InlineData("AutoShop", "试图执行的操作不受支持。", 1, 1, "继续", false)]
    [InlineData("Other", "试图执行的操作不受支持。", 1, 1, "确定", false)]
    public void ExactDialogOnly(string title, string msg, int count, int id, string button, bool expected)
        => Assert.Equal(expected, LiveEditor.IsTreePrompt(title, msg, count, id, button));
}
