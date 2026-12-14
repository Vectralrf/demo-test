using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace InovanceAutoshop.Worker;

public sealed unsafe partial class AutoshopEngine
{
    private ProjectReview Review(JsonElement args, bool inspect)
    {
        JsonElement current = default;
        if (inspect && GetStr(args, "projectPath") is string path)
        {
            var request = JsonSerializer.SerializeToElement(new { projectPath = path, includePouSource = true });
            current = JsonSerializer.SerializeToElement(HandleInspectProject(request), Program.WireJson);
        }
        return ProjectReview.Scan(args, current);
    }

    private static string Caption(string il, int index)
    {
        var outputs = Regex.Matches(il, @"(?im)^[ \t]*(OUT|SET|RST|MOV|CALL|PLS|PLF|INC|DEC|TONR?)\s+([^\r\n/]+)");
        var labels = outputs.Take(3).Select(m =>
        {
            var verb = m.Groups[1].Value.ToUpperInvariant() switch
            {
                "OUT" => "驱动",
                "SET" => "置位",
                "RST" => "复位",
                "MOV" => "传送",
                "CALL" => "调用",
                "PLS" => "上升沿脉冲",
                "PLF" => "下降沿脉冲",
                "INC" => "递增",
                "DEC" => "递减",
                _ => "定时"
            };
            return verb + " " + m.Groups[2].Value.Trim();
        });
        string title = string.Join("，", labels);
        if (title.Length == 0) title = "逻辑运算";
        return $"网络{index}  " + (title.Length > 56 ? title[..55] + "…" : title);
    }

    private static string FormatNetwork(string il)
    {
        return string.Join("\n", NormalizeIlLineEndings(il).Split('\n')
            .Select(s => s.Trim()).Where(s => s.Length != 0)
            .Select(s => s.StartsWith("//") ? s : Regex.Replace(s, @"^([A-Za-z_][A-Za-z0-9_]*)[ \t]+", "$1 ")));
    }

    private static string[] Guidance(bool done, bool artifact, string diagnostics)
    {
        var hints = new List<string>();
        if (!done) hints.Add("未收到编译完成信号，请检查编译器进程和工程占用情况。");
        if (!artifact) hints.Add("本轮没有生成有效的程序文件，请先处理首条编译错误。");
        if (Regex.IsMatch(diagnostics, @"未定义|undeclared|unknown|找不到|标识符", RegexOptions.IgnoreCase))
            hints.Add("请核对全局变量表、局部参数与功能块实例名。");
        if (Regex.IsMatch(diagnostics, @"类型|type|转换", RegexOptions.IgnoreCase))
            hints.Add("请检查变量位宽、实参类型及显式转换。");
        if (Regex.IsMatch(diagnostics, @"语法|syntax|分号|;|expected|semicolon", RegexOptions.IgnoreCase))
            hints.Add("请核对报错行及上一行的分号、括号和语句结束符。");
        if (hints.Count == 0) hints.Add("请按原生诊断定位首个错误，并检查对应网络或 ST 程序体。");
        return hints.ToArray();
    }

    // Retry only explicitly submitted ST subroutines with an unambiguous missing terminator.
    private object CompileBuild(ProjectWorkspaceContext ws, JsonElement args, object? export)
    {
        var first = JsonSerializer.SerializeToNode(RunNativeCompileCore(ws), Program.WireJson)!.AsObject();
        var result = first;
        var changes = new List<string>();
        if (first["ok"]!.GetValue<bool>() == false && first["compileCompleted"]!.GetValue<bool>()
            && first["errorCount"]!.GetValue<int>() > 0 && GetBool(args, "autoFix", false)
            && args.TryGetProperty("pous", out var pous) && pous.ValueKind == JsonValueKind.Array)
        {
            foreach (var p in pous.EnumerateArray())
            {
                string name = GetStr(p, "name") ?? "";
                if (!name.StartsWith("SBR_", StringComparison.OrdinalIgnoreCase) ||
                   !string.Equals(GetStr(p, "language"), "ST", StringComparison.OrdinalIgnoreCase) ||
                   !string.Equals(GetStr(p, "kind") ?? "SBR", "SBR", StringComparison.OrdinalIgnoreCase)) continue;
                string code = GetStr(p, "code") ?? "";
                var errors = first["diagnostics"]!.AsArray().Where(d =>
                    d?["Severity"]?.ToString() == "error").Select(d => d!["Message"]?.ToString() ?? "");
                if (!errors.Any(msg => Regex.IsMatch(msg, $@"(?<!\w){Regex.Escape(name)}(?!\w)", RegexOptions.IgnoreCase))) continue;
                if (code.Contains("(*") || code.Contains('\'') || code.Contains('"')) continue;
                string fixedCode = Regex.Replace(code,
                    @"(?im)^([ \t]*[\p{L}_]\w*[ \t]*:=[ \t]*(?:[+-]?\d+(?:\.\d+)?|TRUE|FALSE|[\p{L}_]\w*))(?=[ \t]*\r?\n[ \t]*(?:END_IF|END_FOR|END_WHILE|END_CASE|ELSE)\b)",
                    m => { changes.Add($"{name} 第{code[..m.Index].Count(c => c == '\n') + 1}行补充分号"); return m.Value + ";"; });
                if (code == fixedCode) continue;
                var node = JsonNode.Parse(p.GetRawText())!.AsObject();
                node["code"] = fixedCode;
                UpsertSingleDeclarativePou(ws.HcpPath, JsonSerializer.SerializeToElement(node));
            }
            if (changes.Count > 0)
            {
                result = JsonSerializer.SerializeToNode(RunNativeCompileCore(ws), Program.WireJson)!.AsObject();
                result["firstAttempt"] = first;
            }
        }
        result["autoFixes"] = JsonSerializer.SerializeToNode(changes);
        result["attempts"] = changes.Count > 0 ? 2 : 1;
        if (export == null) return result;
        return new { compile = result, hmiExport = export, ok = result["ok"]!.GetValue<bool>() };
    }
}
