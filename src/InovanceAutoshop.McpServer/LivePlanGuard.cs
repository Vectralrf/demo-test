using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace InovanceAutoshop.McpServer;

internal static class LivePlanGuard
{
    static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    // The IDE may lock the .hcp while preparing. Check its identity by name and
    // hash all table/definition files, or the complete bus configuration.
    internal static string Capture(string project, string kind)
    {
        var dir = new DirectoryInfo(project);
        if ((dir.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("工程目录不能是链接");
        var files = dir.GetFiles();
        var hcp = files.SingleOrDefault(f => f.Extension.Equals(".hcp", StringComparison.OrdinalIgnoreCase))
            ?? throw new IOException("需要唯一的 .hcp 工程文件");
        if (hcp.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("工程文件不能是链接");
        bool bus = kind is "Axis" or "Slave";
        string[] ext = [".gvt", ".fbi", ".fci", ".stru", ".enum", ".fb", ".fc", ".svt", ".gdt", ".gdtx", ".sdt", ".flib"];
        var selected = files.Where(f => bus ? f.Name.Equals("EtherCat.dat", StringComparison.OrdinalIgnoreCase)
            : ext.Contains(f.Extension, StringComparer.OrdinalIgnoreCase)).OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase);
        var parts = new List<string> { "rc13", kind, dir.FullName, hcp.Name, hcp.CreationTimeUtc.Ticks.ToString() };
        int baseCount = parts.Count;
        foreach (var f in selected)
        {
            if (f.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("配置文件不能是链接");
            using var stream = File.Open(f.FullName, FileMode.Open, FileAccess.Read, FileShare.Read);
            parts.Add(f.Name);
            parts.Add(Convert.ToHexString(SHA256.HashData(stream)));
        }
        if (bus && parts.Count != baseCount + 2) throw new IOException("需要唯一的 EtherCat.dat");
        return Hash(JsonSerializer.Serialize(parts));
    }

    internal static void Check(string project, string kind, string? expected)
    {
        if (string.IsNullOrEmpty(expected) || !string.Equals(expected, Capture(project, kind), StringComparison.Ordinal))
            throw new IOException("计划过期或工程内容已变化，请保存并重新准备计划");
    }

    internal static FileStream Acquire(string project)
    {
        var dir = Directory.CreateDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AutoShopShared", "LivePlanLocks"));
        string name = Hash(Path.TrimEndingDirectorySeparator(Path.GetFullPath(project)).ToUpperInvariant());
        return File.Open(Path.Combine(dir.FullName, name + ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    internal static void AtomicWrite(string path, byte[] data)
    {
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using (var file = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            file.Write(data);
            file.Flush(true);
        }
        File.Move(tmp, path, true);
    }

    internal static void CommitAxis(string bus, byte[] originalBus, byte[] nextBus,
        string hcp, byte[] originalHcp, byte[] nextHcp, Action verifyAndFinish)
    {
        static void Require(string path, byte[] expected)
        {
            if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(expected))
                throw new IOException("文件内容不一致：" + Path.GetFileName(path));
        }
        Require(bus, originalBus);
        Require(hcp, originalHcp);
        bool wroteBus = false, wroteHcp = false;
        try
        {
            AtomicWrite(bus, nextBus);
            wroteBus = true;
            Require(hcp, originalHcp);
            AtomicWrite(hcp, nextHcp);
            wroteHcp = true;
            Require(bus, nextBus);
            Require(hcp, nextHcp);
            verifyAndFinish();
        }
        catch (Exception ex)
        {
            var errors = new List<string>();
            void Rollback(string path, byte[] data)
            {
                try { AtomicWrite(path, data); Require(path, data); }
                catch (Exception err) { errors.Add(err.Message); }
            }
            if (wroteHcp) Rollback(hcp, originalHcp);
            if (wroteBus) Rollback(bus, originalBus);
            if (errors.Count > 0) throw new IOException("回滚未完成，请用工程备份恢复：" + string.Join("；", errors), ex);
            throw;
        }
    }

    internal static object SlavePreview(int before, int after, int nodeId, string name)
    {
        if (after != before + 1) throw new IOException("从站预览数量不一致");
        return new { previewOnly = true, projectModified = false, mappingsAllocated = false,
            slaveCountBefore = before, previewCount = after, nodeId, name,
            warning = "未分配 PDO/IO 和变量映射，禁止写回工程。请在 AutoShop 设备库中添加和检查从站。" };
    }
}
