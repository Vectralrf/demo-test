using System.Text.Json;
using System.Text.RegularExpressions;

namespace InovanceAutoshop.Worker;

public sealed class ProjectReview
{
    public record Finding(string severity, string rule, string location, string message);
    public List<Finding> findings { get; } = new();
    public List<string> unreferenced { get; } = new();
    public List<object> addressMap { get; } = new();
    public bool ok => findings.All(f => f.severity != "error");
    public int errorCount => findings.Count(f => f.severity == "error");
    public int warningCount => findings.Count - errorCount;
    public string scope => "静态检查直接地址、全局符号和可读源码。未推演扫描顺序、间接寻址或分支互斥。";
    readonly Dictionary<string, string> aliases = new(StringComparer.OrdinalIgnoreCase);
    readonly List<(string area, long start, long end, string name)> spans = new();
    readonly List<(string op, string target, string pou, string at)> writes = new();
    readonly HashSet<string> referenced = new(StringComparer.OrdinalIgnoreCase);
    static string Text(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var p) ? p.ToString().Trim() : "";
    static IEnumerable<JsonElement> Items(JsonElement e, string k) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray() : Enumerable.Empty<JsonElement>();
    static IEnumerable<JsonElement> Vars(JsonElement e)
    {
        foreach (var v in Items(e, "variables")) yield return v;
        foreach (var t in Items(e, "variableTables"))
            foreach (var v in Items(t, "variables")) yield return v;
        if (e.TryGetProperty("variables", out var tables))
            foreach (var key in new[] { "globals", "symbols", "fbInstances" })
                foreach (var v in Items(tables, key)) yield return v;
    }
    static string Name(JsonElement p) => Text(p, "name") is { Length: > 0 } n ? n : Text(p, "pouName");
    void Warn(string id, string at, string msg) => findings.Add(new("warning", id, at, msg));
    void Error(string id, string at, string msg) => findings.Add(new("error", id, at, msg));
    string Resolve(string name, string at)
    {
        string a = aliases.GetValueOrDefault(name, name).ToUpperInvariant();
        if (Regex.IsMatch(a, @"^[XY]\d*[89]\d*$")) Error("OCTAL", at, $"{a} 不是有效的八进制 I/O 地址，请核对接线表。");
        return Regex.Replace(a, @"^([XYMDRSTC])0+(?=\d+$)", "$1");
    }

    void Variable(JsonElement v, bool inspected)
    {
        string n = Name(v), a = Text(v, "softElem");
        if (a.Length == 0) a = Text(v, "address");
        if (n.Length > 0 && !aliases.TryAdd(n, a.Length == 0 ? n : a)) Error("DUP_NAME", n, "全局变量重名，请核对变量表。");
        if (a.Length == 0) return;
        if (n.Length == 0) n = a;
        a = Resolve(a, n);
        var m = Regex.Match(a, @"^([XYMDRSTCB])(\d+)$");
        if (!m.Success) { Warn("UNMAPPED", n, $"{a} 未参与地址范围检查。"); return; }
        string area = m.Groups[1].Value;
        long start;
        try { start = Convert.ToInt32(m.Groups[2].Value, area is "X" or "Y" ? 8 : 10); }
        catch (Exception ex) when (ex is FormatException or OverflowException) { Error("ADDRESS", n, "地址数值无效。"); return; }
        string type = Text(v, "dataType").ToUpperInvariant();
        if (type.Length > 0) type = InstructionAndHmiCatalog.NormalizeInovanceDataType(type);
        string scalar = type.Split('[')[0];
        long count = 1;
        if (type.Contains('['))
            foreach (Match d in Regex.Matches(type[type.IndexOf('[')..], @"\d+"))
                count = checked(count * long.Parse(d.Value));
        long width = area is "D" or "R" ? scalar switch
        {
            "REAL" or "DINT" or "DWORD" or "UDINT" or "TIME" => 2,
            "LREAL" or "LINT" or "ULINT" or "LWORD" => 4,
            _ => 1
        } : 1;
        bool known = true;
        long units = checked(count * width);
        if (area is "D" or "R")
        {
            // Native type length already includes every dimension and element padding.
            if (inspected && v.TryGetProperty("storageBits", out var bits) &&
                bits.ValueKind == JsonValueKind.Number && bits.TryGetInt32(out int size) && size > 0)
                units = (size + 15L) / 16;
            else if (scalar is not ("" or "INT" or "UINT" or "WORD" or "REAL" or "DINT" or "DWORD" or "UDINT" or "TIME" or "LREAL" or "LINT" or "ULINT" or "LWORD"))
            {
                known = false;
                units = 1;
                Warn("WIDTH", n, "\u672a\u786e\u8ba4\u5bc4\u5b58\u5668\u5bbd\u5ea6\uff0c\u4ec5\u68c0\u67e5\u8d77\u59cb\u5355\u5143\u3002");
            }
        }
        long end = checked(start + units - 1);
        if (end < start) { Error("ARRAY_SIZE", n, "数组长度无效。"); return; }
        foreach (var other in spans.Where(x => x.area == area && x.start <= end && start <= x.end))
            Warn("OVERLAP", n, $"{a} 与 {other.name} 占用范围重叠，请核对是否有意共用。");
        spans.Add((area, start, end, n));
        addressMap.Add(new { name = n, address = a, last = known ? area + Convert.ToString(end, area is "X" or "Y" ? 8 : 10) : null, dataType = type, comment = Text(v, "comment") });
    }

    void Source(string pou, string at, string src, bool st)
    {
        if (src.Length == 0) { Warn("NO_SOURCE", at, "缺少可检查的程序体。"); return; }
        string clean = Regex.Replace(src, @"'([^']|'')*'|""[^""]*""|//[^\r\n]*|\(\*[\s\S]*?\*\)", m => Regex.Replace(m.Value, @"[^\r\n]", " "));
        foreach (Match id in Regex.Matches(clean, @"\b[\p{L}_]\w*\b")) referenced.Add(id.Value);
        int stack = 0, contacts = 0, line = 0;
        foreach (string raw in clean.ReplaceLineEndings("\n").Split('\n'))
        {
            string pos = $"{at} 第{++line}行";
            string[] tokens = Regex.Split(raw.Trim(), @"\s+");
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string op = tokens[0].ToUpperInvariant();
            if (st)
            {
                foreach (Match m in Regex.Matches(raw, @"(?<![\w.])([\p{L}_]\w*)\s*:="))
                    if (raw[..m.Index].Count(c => c == '(') == raw[..m.Index].Count(c => c == ')')) writes.Add(("ST", Resolve(m.Groups[1].Value, pos), pou, pos));
                foreach (Match t in Regex.Matches(raw, @"\b[XY]\d+\b", RegexOptions.IgnoreCase)) Resolve(t.Value, pos);
                continue;
            }
            if (op == "MPS") stack++;
            if (op is "MRD" or "MPP" && stack == 0) Warn("STACK", pos, $"{op} 缺少对应 MPS。");
            if (op == "MPP" && stack > 0) stack--;
            if (tokens.Length < 2) continue;
            string target = Resolve(tokens[1], pos);
            foreach (string token in tokens.Skip(2).Where(t => Regex.IsMatch(t, @"^[XY]\d+$", RegexOptions.IgnoreCase))) Resolve(token, pos);
            if (op is "OUT" or "SET" or "RST" or "PLS" or "PLF" or "TON")
                writes.Add((op, target, pou, pos));
            if (op == "TONR" && tokens.Length >= 5)
                foreach (var output in tokens.Skip(3).Take(2).Where(t => t != "-"))
                    writes.Add(("TONR", Resolve(output, pos), pou, pos));
            if (op.StartsWith("LD") || op.StartsWith("AND") || op is "ANI" or "OR" or "ORI")
            {

                if (++contacts == 9) Warn("LAYOUT", pos, "触点较多，建议在 AutoShop 中检查网络宽度。");
            }
            if (op == "OUT") contacts = 0;
        }
        if (stack != 0) Warn("STACK", at, "MPS 与 MPP 未配对。");
    }

    void Pou(JsonElement p)
    {
        string n = Name(p);
        if (n.Length == 0) n = "MAIN";
        if (p.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.Object) p = details;
        int i = 0;
        foreach (var net in Items(p, "networks")) Source(n, $"{n} 网络{++i}", Text(net, "il"), false);
        if (i == 0) Source(n, n, Text(p, "il").Length > 0 ? Text(p, "il") : Text(p, "code"), Text(p, "il").Length == 0);
    }

    public static ProjectReview Scan(JsonElement spec, JsonElement existing = default)
    {
        var r = new ProjectReview();
        var vars = Vars(spec).ToList();
        int draftCount = vars.Count;
        var pous = Items(spec, "pous").ToList();
        if (spec.TryGetProperty("il", out _) || spec.TryGetProperty("networks", out _) || spec.TryGetProperty("code", out _)) pous.Add(spec);
        if (existing.ValueKind == JsonValueKind.Object)
        {
            var vn = vars.Select(Name).Where(n => n.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var pn = pous.Select(Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            vars.AddRange(Vars(existing).Where(v => !vn.Contains(Name(v))));
            pous.AddRange(Items(existing, "pous").Where(p => !pn.Contains(Name(p))));
        }
        for (int i = 0; i < vars.Count; i++) r.Variable(vars[i], inspected: i >= draftCount);
        foreach (var p in pous) r.Pou(p);
        if (pous.Count > 0)
            foreach (var pair in r.aliases)
                if (!r.referenced.Contains(pair.Key) && !r.referenced.Contains(pair.Value))
                    r.unreferenced.Add(pair.Key);
        foreach (var g in r.writes.GroupBy(w => w.target))
        {
            var first = g.First();
            if (Regex.IsMatch(g.Key, @"^X[0-7]+$")) r.Warn("INPUT_WRITE", first.at, $"检查是否向输入 {g.Key} 写入。");
            if (g.Any(w => w.op == "SET") && !g.Any(w => w.op == "RST")) r.Warn("NO_RESET", g.First(w => w.op == "SET").at, $"检查范围内未找到 {g.Key} 的 RST。");
            var drivers = g.Where(w => w.op is not ("RST" or "SET")).ToList();
            if (drivers.Count > 1 && (drivers.Any(w => w.op != "ST") || drivers.Select(w => w.pou).Distinct().Count() > 1))
                r.Warn(Regex.IsMatch(g.Key, @"^T\d+$") ? "TIMER_REUSE" : "MULTI_WRITE", string.Join("、", drivers.Select(w => w.at)), $"{g.Key} 有多个写入点，请核对执行条件与扫描顺序。");
            if (drivers.Count > 0 && g.Any(w => w.op is "RST" or "SET"))
                r.Warn("MIXED_WRITE", first.at, $"{g.Key} 同时使用普通写入和置位或复位。");
        }
        return r;
    }
}
