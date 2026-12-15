using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;

namespace InovanceAutoshop.McpServer;

internal static class LiveEditor
{
    delegate bool Callback(nint h, nint data);
    [DllImport("user32")] static extern bool EnumChildWindows(nint h, Callback cb, nint data);
    [DllImport("user32")] static extern int GetDlgCtrlID(nint h);
    [DllImport("user32")] static extern bool IsWindowVisible(nint h);
    [DllImport("user32")] static extern bool IsWindowEnabled(nint h);
    [DllImport("user32")] static extern bool IsWindowUnicode(nint h);
    [DllImport("user32")] static extern nint GetForegroundWindow();
    [DllImport("user32")] static extern nint GetParent(nint h);
    [DllImport("user32")] static extern int GetClassNameW(nint h, [Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder buf, int size);
    [DllImport("user32")] static extern nint SendMessageTimeoutW(nint h, uint msg, nint w, nint l, uint flags, uint timeout, out nint result);
    static int Send(nint h, uint msg, nint w = 0, nint l = 0)
    {
        if (SendMessageTimeoutW(h, msg, w, l, 3, 2000, out var r) == 0) throw new IOException("窗口无响应或权限不同，请检查编辑器，勿自动重试");
        return (int)r;
    }
    static string Class(nint h) { var b = new StringBuilder(256); GetClassNameW(h, b, 256); return b.ToString(); }
    static List<nint> Children(nint root)
    {
        var list = new List<nint>();
        EnumChildWindows(root, (h, _) => { if (IsWindowVisible(h)) list.Add(h); return true; }, 0);
        return list;
    }
    static byte[] Raw(nint h, int size = 512)
    {
        var b = new byte[size * 2];
        var p = Marshal.AllocHGlobal(b.Length);
        try { Marshal.Copy(b, 0, p, b.Length); Send(h, 13, size, p); Marshal.Copy(p, b, 0, b.Length); return b; }
        finally { Marshal.FreeHGlobal(p); }
    }
    static string Caption(nint h) => Encoding.Unicode.GetString(Raw(h)).Split('\0')[0];

    static readonly UTF8Encoding Utf8 = new(false, true);
    static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Utf8.GetBytes(value)));
    sealed record Target(string Exe, nint Root, nint Editor, string Project, string Pou, string Session, bool Offline);
    static IEnumerable<Target> Windows()
    {
        foreach (var p in Process.GetProcessesByName("AutoShop"))
        {
            using (p)
            {
                var root = p.MainWindowHandle;
                if (root == 0 || !IsWindowVisible(root)) continue;
                var title = Caption(root);
                var match = System.Text.RegularExpressions.Regex.Match(title,
                    @"^AutoShop V4\.12\.0\.2\s+([A-Za-z]:\\.+) - \[([^\\/:*?""<>|]+?)\s*\*?\]$");
                if (!match.Success) continue;
                string project = match.Groups[1].Value, pou = match.Groups[2].Value.Trim();
                if (!Directory.Exists(project) || !Directory.EnumerateFiles(project, "*.hcp").Any()) continue;
                var controls = Children(root);
                bool offline = IsWindowEnabled(root)
                    && controls.Any(h => GetDlgCtrlID(h) == 33442 && IsLoggedOut(Caption(h)))
                    && controls.Any(h => GetDlgCtrlID(h) == 9302 && Caption(h) == "未连接");
                var editors = controls.Where(h => Class(h) == "Scintilla" && IsWindowUnicode(h)
                    && IsWindowEnabled(h) && InTab(h, root, pou)).ToArray();
                var editor = editors.Length == 1 && File.Exists(Path.Combine(project, pou + ".ST")) ? editors[0] : 0;
                yield return new(p.MainModule!.FileName, root, editor, project, pou, Hash($"{p.Id}|{p.StartTime.Ticks}|{root}|{editor}|{project}|{pou}"), offline);
            }
        }
    }
    internal static bool IsLoggedOut(string caption)
    {
        if (caption.StartsWith("未登录::", StringComparison.Ordinal)) return true;
        const string prefix = "未登录:IP:";
        if (!caption.StartsWith(prefix, StringComparison.Ordinal)) return false;
        var address = caption[prefix.Length..];
        return System.Net.IPAddress.TryParse(address, out var ip)
            && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork
            && ip.ToString() == address;
    }

    static bool InTab(nint h, nint root, string pou)
    {
        for (int i = 0; i < 16; i++)
        {
            h = GetParent(h);
            if (h == 0 || h == root) break;
            if (Class(GetParent(h)).Equals("MDIClient", StringComparison.OrdinalIgnoreCase))
                return Caption(h).TrimEnd(' ', '*') == pou;
        }
        return false;
    }
    static Target Resolve(string session)
    {
        var t = Windows().SingleOrDefault(x => x.Session == session) ?? throw new IOException("活动工程或程序已变化，请重新查询");
        if (!t.Offline) throw new IOException("仅支持未登录且未连接的离线工程，请检查状态或对话框");
        if (t.Editor == 0 || Send(t.Editor, 2137) != 65001 || Send(t.Editor, 2140) != 0)
            throw new IOException("请在 AutoShop 中显示可编辑的 UTF-8 ST 子程序");
        return t;
    }
    static string Read(nint h)
    {
        int len = Send(h, 2006);
        if (len < 0 || len > 1000000) throw new IOException("源码长度超限");
        var bytes = Raw(h, len + 2);
        if (Array.IndexOf(bytes, (byte)0) != len || Send(h, 2006) != len) throw new IOException("读取不完整或正在编辑");
        return Utf8.GetString(bytes, 0, len);
    }
    static void Verify(Target t, string text)
    {
        if (Resolve(t.Session) != t || Read(t.Editor) != text) throw new IOException("正文或状态变化，请重新读取，勿自动重试");
    }
    static JsonElement Result(object data) => JsonSerializer.SerializeToElement(data);
    public static JsonElement Run(string action, JsonElement args)
    {
        string? backup = null;
        try
        {
            if (!OperatingSystem.IsWindows()) throw new IOException("仅支持 Windows");
            using var gate = new Mutex(false, @"Local\InovanceAutoShopLive");
            try { if (!gate.WaitOne(0)) throw new IOException("另一客户端正在操作"); }
            catch (AbandonedMutexException) { }
            try
            {
                if (action == "live_status") return Result(new
                {
                    ok = true,
                    windows = Windows().Select(t => new
                    {
                        project = t.Project,
                        pou = t.Pou,
                        session = t.Session,
                        offline = t.Offline,
                        st = t.Editor != 0
                    }).ToArray()
                });
                string Arg(string key) => args.GetProperty(key).GetString() ?? throw new IOException("缺少 " + key);
                var t = Resolve(Arg("session"));
                var text = Read(t.Editor);
                string revision = Hash(text);
                if (action == "live_read") return Result(new { ok = true, text, revision, modified = Send(t.Editor, 2159) != 0 });
                if (revision != Arg("revision")) throw new IOException("版本冲突，请重新读取");
                if (action == "live_compile") return Compile(t, text);
                if (action != "live_edit") throw new IOException("未知操作");
                string before = Arg("before"), after = Arg("after");
                int pos = text.IndexOf(before, StringComparison.Ordinal);
                if (before.Length == 0 || pos < 0 || pos != text.LastIndexOf(before, StringComparison.Ordinal)
                    || after.Contains('\0') || before == after) throw new IOException("需要唯一非空原文及有效的新内容");
                var expected = text.Remove(pos, before.Length).Insert(pos, after);
                if (Utf8.GetByteCount(expected) > 1000000) throw new IOException("源码长度超限");
                var dir = Directory.CreateDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AutoShopShared", "LiveBackups"));
                backup = Path.Combine(dir.FullName, $"{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.st");
                File.WriteAllText(backup, text, Utf8);
                int start = Utf8.GetByteCount(text.AsSpan(0, pos)), end = start + Utf8.GetByteCount(before);
                var bytes = Utf8.GetBytes(after + "\0\0\0\0");
                var ptr = Marshal.AllocHGlobal(bytes.Length);
                var foreground = GetForegroundWindow();
                try
                {
                    Marshal.Copy(bytes, 0, ptr, bytes.Length);
                    Verify(t, text);
                    // SCI_SETSEL uses byte offsets. EM_REPLACESEL is marshalled by Windows.
                    Send(t.Editor, 2160, start, end);
                    if (Read(t.Editor) != text || Send(t.Editor, 2143) != start || Send(t.Editor, 2145) != end
                        || Send(t.Editor, 2008) != end || Send(t.Editor, 2009) != start)
                        throw new IOException("选区变化，停止替换");
                    Send(t.Editor, 194, 1, ptr);
                }
                finally { Marshal.FreeHGlobal(ptr); }
                Verify(t, expected);
                return Result(new { ok = true, revision = Hash(expected), backup, modified = Send(t.Editor, 2159) != 0, foregroundUnchanged = foreground == GetForegroundWindow() });
            }
            finally { gate.ReleaseMutex(); }
        }
        catch (Exception ex) { return Result(new { ok = false, error = ex.Message, backup }); }
    }
    static JsonElement Compile(Target t, string text)
    {
        // Fail closed on other builds, even if the displayed version matches.
        using (var image = File.OpenRead(t.Exe))
        {
            if (Convert.ToHexString(SHA256.HashData(image)) != "22EFBE0E08E31F376FD83846CEAF66D9808386D75727FACDF66DA6242392031E")
                throw new IOException("当前 AutoShop 二进制版本未验证，拒绝发送编译命令");
        }
        var fg = GetForegroundWindow();
        string rst = Path.Combine(t.Project, "STTemp", t.Pou + ".rst");
        string[] files = [rst, Path.Combine(t.Project, "Output.prg"), Path.Combine(t.Project, "userprog.prg")];
        var old = files.Select(File.GetLastWriteTimeUtc).ToArray();
        Verify(t, text);
        bool modified = Send(t.Editor, 2159) != 0;
        var start = DateTime.UtcNow;
        // AutoShop 4.12.0.2 accelerator tables 128 and 889: unmodified F7, compile all.
        Send(t.Root, 273, 32993);
        bool Fresh(int i) => File.GetLastWriteTimeUtc(files[i]) > old[i] && File.GetLastWriteTimeUtc(files[i]) >= start && new FileInfo(files[i]).Length > 0;
        while (DateTime.UtcNow - start < TimeSpan.FromSeconds(25))
        {
            Thread.Sleep(250);
            if (!Fresh(0))
            {
                // AutoShop skips unchanged ST on incremental builds.
                if (Fresh(1) && Fresh(2) && File.GetLastWriteTimeUtc(rst) == old[0])
                {
                    if (Send(t.Editor, 2140) != 0) continue;
                    Verify(t, text);
                    if (modified)
                    {
                        if (DateTime.UtcNow - start < TimeSpan.FromSeconds(4)) continue;
                        return Result(new { ok = false, error = "编译产物已更新，未收到本次 ST 诊断。若已改回原文，IDE 可能复用上次结果，请核对输出。", foregroundUnchanged = fg == GetForegroundWindow() });
                    }
                    return Result(new { ok = true, diagnostic = "两个编译产物已更新，当前 ST 未产生新诊断", updated = files[1..], foregroundUnchanged = fg == GetForegroundWindow() });
                }
                continue;
            }
            string diagnostic;
            try { diagnostic = File.ReadAllText(rst).Trim(); } catch (IOException) { continue; }
            if (diagnostic.Length == 0) continue;
            if (diagnostic != "Success!") return Result(new { ok = false, error = "请检查本次 ST 编译输出", diagnostic, foregroundUnchanged = fg == GetForegroundWindow() });
            if (!Fresh(1) || !Fresh(2) || Send(t.Editor, 2140) != 0) continue;
            Verify(t, text);
            return Result(new { ok = true, diagnostic, updated = files, foregroundUnchanged = fg == GetForegroundWindow() });
        }
        throw new IOException("已请求编译，未确认新的成功结果，请检查 AutoShop 输出，勿自动重试");
    }
}
