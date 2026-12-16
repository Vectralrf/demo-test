using System.Diagnostics;
using System.Globalization;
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
    [DllImport("user32")] static extern bool EnumWindows(Callback cb, nint data);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(nint h, out uint pid);
    [DllImport("user32")] static extern bool PostMessageW(nint h, uint msg, nint w, nint l);
    [DllImport("user32")] static extern nint GetWindow(nint h, uint cmd);
    static int Send(nint h, uint msg, nint w = 0, nint l = 0, uint timeout = 2000)
    {
        if (SendMessageTimeoutW(h, msg, w, l, 3, timeout, out var r) == 0) throw new IOException("窗口无响应或权限不同，请检查编辑器，勿自动重试");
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
                if (!match.Success)
                    match = System.Text.RegularExpressions.Regex.Match(title,
                        @"^AutoShop V4\.12\.0\.2\s+([A-Za-z]:\\.+) - ([^\\/:*?""<>|]+?)\.(?:ST|LD)\s*\*?$",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (!match.Success) continue;
                string project = match.Groups[1].Value, pou = PageName(match.Groups[2].Value);
                if (!Directory.Exists(project) || !Directory.EnumerateFiles(project, "*.hcp").Any()) continue;
                var controls = Children(root);
                bool offline = IsWindowEnabled(root)
                    && controls.Any(h => GetDlgCtrlID(h) == 33442 && IsLoggedOut(Caption(h)))
                    && controls.Any(h => GetDlgCtrlID(h) == 9302 && Caption(h) == "未连接");
                var editors = controls.Where(h => Class(h) == "Scintilla" && IsWindowUnicode(h)
                    && IsWindowEnabled(h) && InTab(h, root, pou)).ToArray();
                var editor = editors.Length == 1 && PageLanguage(project, pou) == "ST" ? editors[0] : 0;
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

    internal static string PageName(string caption)
    {
        string name = caption.Trim().TrimEnd(' ', '*');
        return name.EndsWith(".ST", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".LD", StringComparison.OrdinalIgnoreCase) ? name[..^3] : name;
    }

    static string TabName(nint h) => PageName(Caption(h));

    // Only unambiguous standalone ST/LD pages are navigable. An FB/FC
    // with the same caption must not be mistaken for a program.
    internal static string? PageLanguage(string project, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            name.Contains('/') || name.Contains('\\') || name.Contains(':')) return null;
        var matches = PouExts.Where(ext => File.Exists(Path.Combine(project, name + ext))).ToArray();
        return matches.Length == 1 && matches[0] is ".ST" or ".LD" ? matches[0][1..] : null;
    }

    internal static bool MatchesPage(string caption, string pou, string language)
    {
        string label = caption.Trim().TrimEnd(' ', '*');
        return label.Equals(pou, StringComparison.OrdinalIgnoreCase) ||
            label.Equals(pou + "." + language, StringComparison.OrdinalIgnoreCase);
    }

    static bool InTab(nint h, nint root, string pou)
    {
        for (int i = 0; i < 16; i++)
        {
            h = GetParent(h);
            if (h == 0 || h == root) break;
            if (Class(GetParent(h)).Equals("MDIClient", StringComparison.OrdinalIgnoreCase))
                return TabName(h) == pou;
        }
        return false;
    }
    static readonly string[] PouExts = [".ST", ".LD", ".FB", ".FC"];
    static string[] ProjectPous(string project)
    {
        try
        {
            return Directory.EnumerateFiles(project, "*", SearchOption.TopDirectoryOnly)
                .Where(f => PouExts.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                .Select(Path.GetFileNameWithoutExtension)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Select(n => n!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch { return []; }
    }
    [ComImport,Guid("618736E0-3C3D-11CF-810C-00AA00389B71"),InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
    interface AccessibleTree {
        [DispId(-5003)] string this[[MarshalAs(UnmanagedType.Struct)] object id] { get; }
        [DispId(-5015)] void accLocation(out int left, out int top, out int width, out int height, [MarshalAs(UnmanagedType.Struct)] object id);
    }
    [DllImport("oleacc.dll")] static extern int AccessibleObjectFromWindow(nint h,uint id,ref Guid g,[MarshalAs(UnmanagedType.Interface)]out AccessibleTree a);
    [StructLayout(LayoutKind.Sequential)] struct Point { public int X, Y; }
    [DllImport("user32")] static extern bool ScreenToClient(nint h, ref Point pt);

    static string SafeCaption(nint h)
    {
        try { return Caption(h); } catch { return ""; }
    }
    static string DialogMessage(nint dlg)
    {
        var parts = new List<string>();
        foreach (var c in Children(dlg))
        {
            if (!Class(c).Equals("Static", StringComparison.OrdinalIgnoreCase)) continue;
            var t = SafeCaption(c).Trim();
            if (t.Length > 0) parts.Add(t);
        }
        return string.Join(" ", parts);
    }
    /// <summary>
    /// Inspect visible top-level dialogs owned by the AutoShop process.
    /// The known tree-open prompt "试图执行的操作不受支持。" is benign: the page opens
    /// and AutoShop only reports the unsupported tree automation step. We dismiss ONLY
    /// that exact message via WM_COMMAND(IDOK) so the modal loop unblocks. Any other
    /// dialog is surfaced to the caller and left for the user to handle.
    /// </summary>
    internal static bool IsTreePrompt(string title, string msg, int buttons, int id, string label) =>
        title.Trim() == "AutoShop" &&
        msg.Trim() is "试图执行的操作不受支持。" or "试图执行的操作不受支持" &&
        buttons == 1 && id == 1 && label.Trim() is "确定" or "确定(&O)";

    static List<string> SweepDialogs(nint root, bool treeRequest, ref string? unexpected)
    {
        var dismissed = new List<string>();
        string? other = null;
        var thread = GetWindowThreadProcessId(root, out var pid);
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h) || Class(h) != "#32770") return true;
            var dialogThread = GetWindowThreadProcessId(h, out uint wp);
            if (wp != pid) return true;
            string msg = DialogMessage(h);
            var buttons = Children(h).Where(c => Class(c).Equals("Button", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (treeRequest && GetWindow(h, 4) == root && thread == dialogThread && !IsWindowEnabled(root)
                && buttons.Length == 1 && IsWindowEnabled(buttons[0])
                && IsTreePrompt(SafeCaption(h), msg, buttons.Length, GetDlgCtrlID(buttons[0]), SafeCaption(buttons[0]))
                && PostMessageW(h, 0x0111, 1, buttons[0]))
                dismissed.Add(msg);
            else other ??= msg.Length > 0 ? msg : "（无文字的对话框）";
            return true;
        }, 0);
        if (other != null) unexpected = other;
        return dismissed;
    }

    /// <summary>Click a tree node while shielding the known benign AutoShop prompt.</summary>
    static List<string> ClickTreeNodeWithShield(Target t, nint tree, int point)
    {
        string? preexisting = null;
        SweepDialogs(t.Root, false, ref preexisting);
        if (preexisting != null) throw new IOException("已有 AutoShop 对话框，停止切换");
        var dismissed = new List<string>();
        var gate = new object();
        Exception? clickError = null;
        var th = new Thread(() =>
        {
            try { Send(tree, 0x0203, 1, point, 15000); Send(tree, 0x0202, 0, point); }
            catch (Exception ex) { lock (gate) clickError = ex; }
        });
        th.IsBackground = true;
        th.Start();
        var sw = Stopwatch.StartNew();
        while (th.IsAlive && sw.Elapsed < TimeSpan.FromSeconds(17))
        {
            string? unexpected = null;
            foreach (var d in SweepDialogs(t.Root, true, ref unexpected))
                if (!dismissed.Contains(d)) dismissed.Add(d);
            if (unexpected != null)
                throw new IOException("AutoShop 弹出未处理对话框，已停止：" + unexpected);
            th.Join(150);
        }
        if (th.IsAlive) throw new IOException("工程树点击超时，窗口无响应，请检查 AutoShop");
        lock (gate) if (clickError != null) throw new IOException(clickError.Message, clickError);
        string? late = null;
        foreach (var d in SweepDialogs(t.Root, true, ref late))
            if (!dismissed.Contains(d)) dismissed.Add(d);
        if (late != null) throw new IOException("AutoShop 弹出未处理对话框，已停止：" + late);
        return dismissed;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    static List<string> OpenTree(Target t, string want, string language)
    {
        if (PageLanguage(t.Project, want) != language)
            throw new IOException("目标程序已变化，请重新查询 live_status。");
        var tree = Children(t.Root).Single(h => GetDlgCtrlID(h) == 2 && Class(h) == "SysTreeView32");
        var iid = typeof(AccessibleTree).GUID;
        Marshal.ThrowExceptionForHR(AccessibleObjectFromWindow(tree, 0xfffffffc, ref iid, out var acc));
        try
        {
            // TVM_GETNEXTITEM, TVM_MAPHTREEITEMTOACCID. No access to remote memory.
            var stack = new Stack<int>();
            stack.Push(Send(tree, 0x110a));
            int match = 0, count = Send(tree, 0x1105);
            if (count is < 1 or > 4096) throw new IOException("工程树大小异常");
            while (stack.TryPop(out int item))
            {
                if (item == 0) continue;
                if (--count < 0) throw new IOException("工程树正在变化");
                var id = Send(tree, 0x112b, item);
                if (id <= 0) throw new IOException("无法确认树节点");
                if (MatchesPage(acc[id] ?? "", want, language))
                {
                    if (match != 0) throw new IOException("工程树存在多个同名节点");
                    match = item;
                }
                stack.Push(Send(tree, 0x110a, 1, item));
                stack.Push(Send(tree, 0x110a, 4, item));
            }
            if (count != 0 || match == 0 || !Windows().Contains(t)) throw new IOException("未能唯一定位目标程序");
            Send(tree, 0x1114, 0, match);
            Send(tree, 0x110b, 9, match);
            if (Send(tree, 0x110a, 9) != match || !MatchesPage(acc[Send(tree, 0x112b, match)] ?? "", want, language)
                || !Windows().Contains(t)) throw new IOException("工程树选区变化");
            acc.accLocation(out var x, out var y, out var width, out var height, Send(tree, 0x112b, match));
            var center = new Point { X = x + width / 2, Y = y + height / 2 };
            if (width <= 0 || height <= 0 || !ScreenToClient(tree, ref center)
                || center.X is < 0 or > 32767 || center.Y is < 0 or > 32767)
                throw new IOException("目标节点位置无效");
            // Deliver only to this control. Never inject system input or move the pointer.
            int point = (center.Y << 16) | center.X;
            return ClickTreeNodeWithShield(t, tree, point);
        }
        finally { Marshal.ReleaseComObject(acc); }
    }

    static string[] OpenTabs(nint root)
    {
        var list = new List<string>();
        foreach (var h in Children(root))
        {
            if (!Class(GetParent(h)).Equals("MDIClient", StringComparison.OrdinalIgnoreCase)) continue;
            var cap = TabName(h);
            if (cap.Length > 0 && !list.Contains(cap, StringComparer.OrdinalIgnoreCase)) list.Add(cap);
        }
        return list.ToArray();
    }
    static List<object> Suspicious(string text)
    {
        var found = new List<object>();
        var lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd('\r');
            // Only inspect code part before // or (* comments.
            var code = line;
            int slash = code.IndexOf("//", StringComparison.Ordinal);
            if (slash >= 0) code = code[..slash];
            int blk = code.IndexOf("(*", StringComparison.Ordinal);
            if (blk >= 0) code = code[..blk];
            // A keyword/identifier split by a tab (e.g. "ELS\tE") or stray control chars.
            int tab = code.IndexOf('\t');
            if (tab > 0)
            {
                var m = System.Text.RegularExpressions.Regex.Match(code, @"[A-Za-z]\t+[A-Za-z]");
                if (m.Success)
                {
                    found.Add(new { line = i + 1, kind = "tab-inside-token", text = line.Trim() });
                    continue;
                }
            }
            if (code.Any(c => c < 0x20 && c != '\t' && c != '\r'))
                found.Add(new { line = i + 1, kind = "control-char", text = line.Trim() });
        }
        return found;
    }
    static (int Pos, int Len)? FindMatch(string text, string before, string mode, out string? hint)
    {
        hint = null;
        if (before.Length == 0) return null;
        int pos = text.IndexOf(before, StringComparison.Ordinal);
        if (pos >= 0 && pos == text.LastIndexOf(before, StringComparison.Ordinal))
            return (pos, before.Length);
        if (pos >= 0)
        {
            var lines = new List<int>();
            for (int i = 0; i < text.Length; i++)
                if (text.AsSpan(i).StartsWith(before, StringComparison.Ordinal)) { lines.Add(text.Take(i).Count(c => c == '\n') + 1); i += before.Length - 1; }
            hint = $"原文出现 {lines.Count} 次（行 {string.Join(",", lines)}），必须唯一";
            return null;
        }
        if (string.Equals(mode, "trimTrailingWhitespace", StringComparison.OrdinalIgnoreCase))
        {
            static (string Norm, List<int> Map) Normalize(string s)
            {
                var sb = new StringBuilder(s.Length);
                var map = new List<int>(s.Length);
                for (int i = 0; i < s.Length; i++)
                {
                    char c = s[i];
                    if (c is ' ' or '\t')
                    {
                        int j = i;
                        while (j + 1 < s.Length && s[j + 1] is ' ' or '\t') j++;
                        if (j + 1 >= s.Length || s[j + 1] is '\n' or '\r') { i = j; continue; }
                    }
                    sb.Append(c);
                    map.Add(i);
                }
                return (sb.ToString(), map);
            }
            var (nt, map) = Normalize(text);
            var (nb, _) = Normalize(before);
            int np = nt.IndexOf(nb, StringComparison.Ordinal);
            if (nb.Length > 0 && np >= 0 && np == nt.LastIndexOf(nb, StringComparison.Ordinal))
            {
                int start = map[np];
                int end = map[np + nb.Length - 1] + 1;
                return (start, end - start);
            }
            if (np >= 0) hint = "忽略行尾空白后原文仍出现多次，必须唯一";
        }
        if (hint == null)
        {
            // Helpful hint: normalized single match exists under trimTrailingWhitespace mode.
            try
            {
                var normText = string.Join("\n", text.Split('\n').Select(l => l.TrimEnd(' ', '\t', '\r')));
                var normBefore = string.Join("\n", before.Split('\n').Select(l => l.TrimEnd(' ', '\t', '\r')));
                int cnt = 0, idx = normText.IndexOf(normBefore, StringComparison.Ordinal);
                if (normBefore.Length > 0 && idx >= 0)
                {
                    while (idx >= 0) { cnt++; idx = normText.IndexOf(normBefore, idx + 1, StringComparison.Ordinal); }
                    if (cnt == 1) hint = "原文未逐字匹配，但忽略行尾空白后有唯一匹配；可传 matchMode='trimTrailingWhitespace'";
                }
            }
            catch { }
        }
        return null;
    }
    static Target Resolve(string session)
    {
        var t = Windows().SingleOrDefault(x => x.Session == session) ?? throw new IOException("活动工程或程序已变化，请重新查询");
        if (!t.Offline) throw new IOException("仅支持未登录且未连接的离线工程，请检查状态或对话框");
        if (PageLanguage(t.Project, t.Pou) == "LD")
            throw new IOException("当前为梯形图页，仅支持打开和切换。请先切回 ST 程序页再使用 ST 工具。");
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
    static string BackupRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AutoShopShared", "LiveBackups");

    static string Binding(string project, string pou, string text) =>
        Hash(Path.GetFullPath(project).ToUpperInvariant() + "|" + pou.ToUpperInvariant() + "|" + text);

    static string BackupLabel(string pou) =>
        string.Concat(pou.Take(32).Where(c => !Path.GetInvalidFileNameChars().Contains(c)));

    internal const int MaxBackupsPerProgram = 100;

    internal static string SaveBackup(string root, string project, string pou, string text)
    {
        var dir = Directory.CreateDirectory(root);
        if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("备份目录不能是链接");
        string label = BackupLabel(pou);
        string path = Path.Combine(dir.FullName, $"{DateTime.Now:yyyyMMdd-HHmmss}--{label}--{Guid.NewGuid():N}--{Binding(project, pou, text)}.st");
        using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            stream.Write(Utf8.GetBytes(text));
        PruneBackups(root, project, pou, path);
        return path;
    }

    /// <summary>Keep only the newest MaxBackupsPerProgram valid snapshots for this project + POU.</summary>
    internal static int PruneBackups(string root, string project, string pou, string? keepPath = null)
    {
        int removed = 0;
        try
        {
            var valid = ListBackups(root, project, pou)
                .Select(e => (Entry: e, WriteUtc: File.Exists(e.Path) ? File.GetLastWriteTimeUtc(e.Path) : DateTime.MinValue))
                .OrderByDescending(x => x.WriteUtc)
                .ThenByDescending(x => x.Entry.Time)
                .ThenByDescending(x => x.Entry.Path, StringComparer.Ordinal)
                .ToList();
            foreach (var item in valid.Skip(MaxBackupsPerProgram))
            {
                if (keepPath != null && string.Equals(item.Entry.Path, keepPath, StringComparison.OrdinalIgnoreCase)) continue;
                try { File.Delete(item.Entry.Path); removed++; }
                catch { /* best effort: never fail the edit because cleanup failed */ }
            }
        }
        catch { /* best effort */ }
        return removed;
    }

    internal static string LoadBackup(string root, string project, string pou, string path)
    {
        var f = new FileInfo(Path.GetFullPath(path));
        if (!string.Equals(f.DirectoryName, Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase)
            || f.Name.Contains(':') || !f.Exists || f.Length is < 1 or > 1000000
            || f.Attributes.HasFlag(FileAttributes.ReparsePoint) || f.Directory!.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("仅允许从本机 LiveBackups 目录恢复有效的非空备份");
        var text = Utf8.GetString(File.ReadAllBytes(f.FullName));
        if (string.IsNullOrWhiteSpace(text) || text.Contains('\0')
            || !f.Name.EndsWith("--" + Binding(project, pou, text) + ".st", StringComparison.Ordinal))
            throw new IOException("工程、程序或备份校验失败。旧版备份请人工核对");
        return text;
    }

    internal sealed record BackupEntry(DateTime Time, string Path, string Text, string Revision);

    /// <summary>
    /// Valid backups for this project + POU, newest first. Each backup is the text captured
    /// immediately BEFORE one live_edit/live_restore operation, so entry index 0 (stepsBack=1)
    /// is the state before the most recent operation.
    /// </summary>
    internal static List<BackupEntry> ListBackups(string root, string project, string pou)
    {
        var list = new List<BackupEntry>();
        var dir = new DirectoryInfo(root);
        if (!dir.Exists || dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) return list;
        string marker = "--" + BackupLabel(pou) + "--";
        foreach (var f in dir.EnumerateFiles("*.st"))
        {
            if (!f.Name.Contains(marker, StringComparison.Ordinal)) continue;
            string prefix = f.Name.Split("--", 2)[0];
            if (!DateTime.TryParseExact(prefix, "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var time))
                time = f.LastWriteTime;
            string txt;
            try { txt = LoadBackup(root, project, pou, f.FullName); } catch { continue; }
            list.Add(new BackupEntry(time, f.FullName, txt, Hash(txt)));
        }
        list.Sort((a, b) => b.Time != a.Time ? b.Time.CompareTo(a.Time) : string.CompareOrdinal(b.Path, a.Path));
        return list;
    }

    internal static string? ReadDiagnostic(string path)
    {
        try
        {
            string body = File.ReadAllText(path, Utf8).Trim();
            return body.Length == 0 ? null : body;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            return null;
        }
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
                        st = t.Editor != 0,
                        language = PageLanguage(t.Project, t.Pou),
                        ladderPous = ProjectPous(t.Project)
                            .Where(n => PageLanguage(t.Project, n) == "LD").ToArray(),
                        pous = ProjectPous(t.Project),
                        openTabs = OpenTabs(t.Root)
                    }).ToArray()
                });
                string Arg(string key) => args.GetProperty(key).GetString() ?? throw new IOException("缺少 " + key);
                string? Opt(string key) => args.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                if (action == "live_open")
                {
                    string want = Arg("pou").Trim();
                    string? session = Opt("session");
                    var all = Windows().ToList();
                    if (!string.IsNullOrEmpty(session))
                    {
                        var exact = all.SingleOrDefault(x => x.Session == session)
                            ?? throw new IOException("活动工程或程序已变化，请重新查询");
                        all = [exact];
                    }
                    else if (all.Count != 1) throw new IOException(all.Count == 0 ? "未找到已打开的离线 AutoShop 工程" : "存在多个 AutoShop 窗口，请提供 session");
                    var cur = all[0];
                    if (!cur.Offline) throw new IOException("仅支持未登录且未连接的离线工程，请检查状态或对话框");
                    var request = want;
                    want = PageName(request);
                    var language = PageLanguage(cur.Project, want);
                    if (language == null || !MatchesPage(request, want, language) || request.Contains('*'))
                        throw new IOException("请提供 live_status 中完整、唯一的 ST 或 LD 程序名，扩展名须与工程一致。");
                    var mdi = Children(cur.Root).FirstOrDefault(h => Class(h).Equals("MDIClient", StringComparison.OrdinalIgnoreCase));
                    if (mdi == 0) throw new IOException("未找到 AutoShop 编辑区容器");
                    nint target = 0;
                    foreach (var h in Children(cur.Root))
                    {
                        if (!Class(GetParent(h)).Equals("MDIClient", StringComparison.OrdinalIgnoreCase)) continue;
                        if (!MatchesPage(Caption(h), want, language)) continue;
                        if (target != 0) throw new IOException("检测到同名程序页，已停止切换。");
                        target = h;
                    }
                    var foregroundBeforeOpen = GetForegroundWindow();
                    var dismissedDialogs = new List<string>();
                    if (target == 0)
                    {
                        if (!args.TryGetProperty("allowTreeOpen", out var opt) || opt.ValueKind != JsonValueKind.True || string.IsNullOrEmpty(session))
                            throw new IOException("目标页尚未打开。试验性工程树打开需明确提供 session 和 allowTreeOpen=true，可能触发 IDE 弹窗");
                        dismissedDialogs = OpenTree(cur, want, language);
                    }
                    else
                    {
                        if (!Windows().Contains(cur) || GetParent(target) != mdi ||
                            !MatchesPage(Caption(target), want, language))
                            throw new IOException("活动窗口已变化，请重新查询 live_status。");
                        Send(mdi, 0x0222, target, 0);
                    }
                    for (int i = 0; i < 25; i++)
                    {
                        Thread.Sleep(100);
                        string? unexpectedDialog = null;
                        foreach (var d in SweepDialogs(cur.Root, target == 0, ref unexpectedDialog))
                            if (!dismissedDialogs.Contains(d)) dismissedDialogs.Add(d);
                        if (unexpectedDialog != null)
                            throw new IOException("AutoShop 弹出未处理对话框，已停止：" + unexpectedDialog);
                        var now = Windows().SingleOrDefault(x => x.Root == cur.Root && x.Project == cur.Project && x.Pou.Equals(want, StringComparison.OrdinalIgnoreCase));
                        if (now == null) continue;
                        if (!now.Offline) throw new IOException("仅支持未登录且未连接的离线工程，请检查状态或对话框");
                        var active = (nint)Send(mdi, 0x0229); // WM_MDIGETACTIVE
                        if (active == 0 || (target != 0 && target != active) || GetParent(active) != mdi ||
                            !MatchesPage(Caption(active), want, language) || PageLanguage(now.Project, now.Pou) != language)
                            continue;
                        if (language == "ST" && now.Editor == 0) continue;
                        return Result(new
                        {
                            ok = true,
                            project = now.Project,
                            pou = now.Pou,
                            session = now.Session,
                            offline = now.Offline,
                            st = now.Editor != 0,
                            language,
                            navigationOnly = language == "LD",
                            openedFromTree = target == 0,
                            openTabs = OpenTabs(now.Root),
                            dismissedDialogs,
                            foregroundUnchanged = GetForegroundWindow() == foregroundBeforeOpen
                        });
                    }
                    throw new IOException("已请求切换程序页，但未确认活动程序变化，请检查 AutoShop 窗口");
                }
                var t = Resolve(Arg("session"));
                var text = Read(t.Editor);
                string revision = Hash(text);
                if (action == "live_read") return Result(new { ok = true, pou = t.Pou, text, revision, modified = Send(t.Editor, 2159) != 0, suspicious = Suspicious(text) });
                if (action == "live_verify")
                {
                    string? expectedRevision = Opt("expectedRevision");
                    var susp = Suspicious(text);
                    bool? matches = string.IsNullOrEmpty(expectedRevision) ? null : string.Equals(revision, expectedRevision, StringComparison.OrdinalIgnoreCase);
                    return Result(new
                    {
                        ok = true,
                        pou = t.Pou,
                        revision,
                        modified = Send(t.Editor, 2159) != 0,
                        matchesExpected = matches,
                        suspicious = susp,
                        status = susp.Count == 0 ? "clean" : "suspicious"
                    });
                }
                if (action == "live_history")
                {
                    var entries = ListBackups(BackupRoot, t.Project, t.Pou);
                    return Result(new
                    {
                        ok = true,
                        pou = t.Pou,
                        project = t.Project,
                        currentRevision = revision,
                        count = entries.Count,
                        retentionLimit = MaxBackupsPerProgram,
                        // Newest first: stepsBack=1 is the state before the most recent live_edit/live_restore.
                        entries = entries.Select((e, i) => new
                        {
                            stepsBack = i + 1,
                            time = e.Time.ToString("yyyy-MM-dd HH:mm:ss"),
                            revision = e.Revision,
                            bytes = Utf8.GetByteCount(e.Text),
                            backup = e.Path,
                            isCurrent = string.Equals(e.Revision, revision, StringComparison.OrdinalIgnoreCase)
                        }).ToArray()
                    });
                }
                if (revision != Arg("revision")) throw new IOException("版本冲突，请重新读取");
                if (action == "live_compile") return Compile(t, text);
                string? matchMode = Opt("matchMode");
                string? restoreFrom = null;
                BackupEntry? chosen = null;
                if (action == "live_restore")
                {
                    string? bpArg = Opt("backup");
                    int? stepsBack = null;
                    if (args.TryGetProperty("stepsBack", out var sbProp) && sbProp.ValueKind != JsonValueKind.Null)
                    {
                        if (sbProp.ValueKind != JsonValueKind.Number || !sbProp.TryGetInt32(out int sb) || sb < 1)
                            throw new IOException("stepsBack 必须为正整数");
                        stepsBack = sb;
                    }
                    string? atTimeRaw = Opt("atTime");
                    int given = (!string.IsNullOrEmpty(bpArg) ? 1 : 0) + (stepsBack.HasValue ? 1 : 0) + (!string.IsNullOrEmpty(atTimeRaw) ? 1 : 0);
                    if (given != 1) throw new IOException("backup、stepsBack、atTime 必须且只能提供其一");
                    var all = ListBackups(BackupRoot, t.Project, t.Pou);
                    if (!string.IsNullOrEmpty(bpArg))
                    {
                        string bp = Path.GetFullPath(bpArg);
                        if (!File.Exists(bp)) throw new IOException("备份文件不存在：" + bp);
                        string txt = LoadBackup(BackupRoot, t.Project, t.Pou, bp);
                        var meta = all.FirstOrDefault(e => string.Equals(e.Path, bp, StringComparison.OrdinalIgnoreCase));
                        chosen = new BackupEntry(meta?.Time ?? File.GetLastWriteTime(bp), bp, txt, Hash(txt));
                    }
                    else if (stepsBack.HasValue)
                    {
                        if (all.Count == 0) throw new IOException("当前工程/程序没有可用的新版备份快照");
                        if (stepsBack.Value > all.Count) throw new IOException($"只能回退 {all.Count} 步（仅计有效备份），可用 live_history 查看");
                        chosen = all[stepsBack.Value - 1];
                    }
                    else
                    {
                        if (!DateTime.TryParse(atTimeRaw, CultureInfo.CurrentCulture, DateTimeStyles.AssumeLocal, out var atTime)
                            && !DateTime.TryParse(atTimeRaw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out atTime)
                            && !DateTime.TryParseExact(atTimeRaw, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out atTime))
                            throw new IOException("atTime 时间格式无法识别，请用 yyyy-MM-dd HH:mm:ss");
                        // Each backup is the state BEFORE an operation. The state at time T is therefore the
                        // pre-operation snapshot of the first operation that happened AFTER T.
                        chosen = all.Where(e => e.Time > atTime).OrderBy(e => e.Time).FirstOrDefault();
                        if (chosen == null)
                            throw new IOException("该时刻之后没有新的操作快照；当前正文就是该时刻以来未再改动的状态，无需回退。可用 live_history 查看历史");
                    }
                    restoreFrom = chosen.Path;
                }
                else if (action != "live_edit") throw new IOException("未知操作");

                string before, after; int pos;
                if (restoreFrom != null)
                {
                    before = text;
                    after = chosen!.Text;
                    if (after.Contains('\0') || after == before) throw new IOException("备份为空或与当前正文相同");
                    pos = 0;
                }
                else
                {
                    before = Arg("before"); after = Arg("after");
                    var hit = FindMatch(text, before, matchMode ?? "exact", out var hint);
                    if (hit == null || after.Contains('\0') || before == after)
                        throw new IOException(hint ?? "需要唯一非空原文及有效的新内容" + (hit == null ? "（可尝试 matchMode='trimTrailingWhitespace'）" : ""));
                    pos = hit.Value.Pos;
                    before = text.Substring(pos, hit.Value.Len);
                }
                var expected = text.Remove(pos, before.Length).Insert(pos, after);
                if (Utf8.GetByteCount(expected) > 1000000) throw new IOException("源码长度超限");
                backup = SaveBackup(BackupRoot, t.Project, t.Pou, text);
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
                object? restoredInfo = chosen is null ? null : new
                {
                    backup = chosen.Path,
                    time = chosen.Time.ToString("yyyy-MM-dd HH:mm:ss"),
                    revision = chosen.Revision
                };
                return Result(new
                {
                    ok = true,
                    revision = Hash(expected),
                    backup,
                    restoredFrom = restoredInfo,
                    modified = Send(t.Editor, 2159) != 0,
                    foregroundUnchanged = foreground == GetForegroundWindow(),
                    suspicious = Suspicious(expected)
                });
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
        string stTemp = Path.Combine(t.Project, "STTemp");
        string[] outputs = [Path.Combine(t.Project, "Output.prg"), Path.Combine(t.Project, "userprog.prg")];
        var oldOut = outputs.Select(f => File.Exists(f) ? File.GetLastWriteTimeUtc(f) : DateTime.MinValue).ToArray();
        var oldRst = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(stTemp))
            foreach (var f in Directory.EnumerateFiles(stTemp, "*.rst")) oldRst[f] = File.GetLastWriteTimeUtc(f);
        Verify(t, text);
        bool modified = Send(t.Editor, 2159) != 0;
        var start = DateTime.UtcNow;
        var sw = Stopwatch.StartNew();
        // AutoShop 4.12.0.2 accelerator tables 128 and 889: unmodified F7, compile all.
        Send(t.Root, 273, 32993);
        bool FreshOut() => outputs.Select((f, i) => File.Exists(f) && new FileInfo(f).Length > 0
            && File.GetLastWriteTimeUtc(f) > oldOut[i]).All(x => x);
        bool FreshRst(string f) => oldRst.TryGetValue(f, out var old)
            ? File.GetLastWriteTimeUtc(f) > old
            : File.GetLastWriteTimeUtc(f) >= start.AddSeconds(-1);
        long? outputsReadyAt = null;
        while (sw.Elapsed < TimeSpan.FromSeconds(120))
        {
            Thread.Sleep(250);
            if (!IsWindowEnabled(t.Root)) throw new IOException("AutoShop 当前存在对话框，请检查编译输出");
            var fresh = Directory.Exists(stTemp)
                ? Directory.EnumerateFiles(stTemp, "*.rst").Where(FreshRst).OrderBy(f => f).ToArray()
                : [];
            var diagnostics = new List<object>();
            int successes = 0;
            var pending = new List<string>();
            foreach (var f in fresh)
            {
                string? msg = ReadDiagnostic(f);
                if (msg == null) { pending.Add(Path.GetFileName(f)); continue; }
                if (msg.Equals("Success!", StringComparison.OrdinalIgnoreCase)) { successes++; continue; }
                int? line = null, col = null;
                var m = System.Text.RegularExpressions.Regex.Match(msg, @"^(\d+),(\d+),");
                if (m.Success) { line = int.Parse(m.Groups[1].Value); col = int.Parse(m.Groups[2].Value); }
                diagnostics.Add(new { unit = Path.GetFileNameWithoutExtension(f), file = f, line, column = col, message = msg });
            }
            if (diagnostics.Count > 0)
                return Result(new { ok = false, compileCompleted = FreshOut(), error = "本轮 ST 编译报错，请检查输出",
                    errorCount = diagnostics.Count, diagnostics, freshUnits = fresh.Length, successUnits = successes,
                    elapsedMs = sw.ElapsedMilliseconds, foregroundUnchanged = fg == GetForegroundWindow() });
            if (!FreshOut()) continue;
            outputsReadyAt ??= sw.ElapsedMilliseconds;
            long settled = sw.ElapsedMilliseconds - outputsReadyAt.Value;
            if (settled < 750 || Send(t.Editor, 2140) != 0) continue;
            if (pending.Count > 0 || (modified && successes == 0))
            {
                if (settled < 4000) continue;
                return Result(new { ok = false, compileCompleted = false, error = "本轮 ST 诊断缺失、为空或不可读，未确认成功",
                    pending, freshUnits = fresh.Length, successUnits = successes, diagnostics,
                    elapsedMs = sw.ElapsedMilliseconds, foregroundUnchanged = fg == GetForegroundWindow() });
            }
            Verify(t, text);
            bool ok = diagnostics.Count == 0 && pending.Count == 0;
            return Result(new
            {
                ok,
                compileCompleted = true,
                errorCount = diagnostics.Count,
                diagnostics,
                freshUnits = fresh.Length,
                successUnits = successes,
                diagnostic = fresh.Length == 0 ? "两个编译产物已更新，当前 ST 未产生新诊断" : "编译完成，详见 diagnostics",
                updated = outputs,
                elapsedMs = sw.ElapsedMilliseconds,
                foregroundUnchanged = fg == GetForegroundWindow()
            });
        }
        return Result(new
        {
            ok = false,
            compileCompleted = false,
            error = "编译超时：120 秒内未确认新的成功结果，请检查 AutoShop 输出，勿自动重试",
            elapsedMs = sw.ElapsedMilliseconds,
            artifacts = outputs.Select(f => new
            {
                file = Path.GetFileName(f),
                exists = File.Exists(f),
                bytes = File.Exists(f) ? new FileInfo(f).Length : 0,
                updated = File.Exists(f) && File.GetLastWriteTimeUtc(f) > oldOut[Array.IndexOf(outputs, f)]
            }).ToArray(),
            foregroundUnchanged = fg == GetForegroundWindow()
        });
    }
}
