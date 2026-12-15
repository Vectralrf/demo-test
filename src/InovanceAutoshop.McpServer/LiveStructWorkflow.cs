using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace InovanceAutoshop.McpServer;

/// <summary>
/// Semi-automatic STRUCT editing for an open AutoShop project.
/// Step 1 (prepare): validate the desired member list against the current struct and persist a plan.
/// Step 2 (apply): after the user fully closes AutoShop, write the .stru offline through the
/// Worker's upsert_structs (which snapshots the project) and report the backup path.
/// </summary>
internal static class LiveStructWorkflow
{
    private sealed class Member
    {
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("dataType")] public string DataType { get; set; } = "";
        [JsonPropertyName("initValue")] public string InitValue { get; set; } = "";
        [JsonPropertyName("comment")] public string Comment { get; set; } = "";
    }

    private sealed class StructPlan
    {
        [JsonPropertyName("baseHash")] public string? BaseHash { get; set; }
        [JsonPropertyName("id")] public string Id { get; set; } = "";
        [JsonPropertyName("createdAt")] public string CreatedAt { get; set; } = "";
        [JsonPropertyName("state")] public string State { get; set; } = "prepared";
        [JsonPropertyName("project")] public string Project { get; set; } = "";
        [JsonPropertyName("structName")] public string StructName { get; set; } = "";
        [JsonPropertyName("before")] public List<Member> Before { get; set; } = new();
        [JsonPropertyName("members")] public List<Member> Members { get; set; } = new();
        [JsonPropertyName("appliedAt")] public string? AppliedAt { get; set; }
        [JsonPropertyName("backupPath")] public string? BackupPath { get; set; }
    }

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    private static string PlanRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AutoShopShared", "LiveStructPlans");

    private static JsonElement Err(string message) =>
        JsonSerializer.SerializeToElement(new { ok = false, error = message }, JsonOpts);

    private static JsonElement EmptyArgs() => JsonDocument.Parse("{}").RootElement.Clone();

    private static string ReqStr(JsonElement args, string key)
    {
        if (!args.TryGetProperty(key, out var v) || v.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(v.GetString()))
            throw new IOException("缺少参数：" + key);
        return v.GetString()!.Trim();
    }

    private static string StrProp(JsonElement obj, string key)
    {
        if (!obj.TryGetProperty(key, out var v) || v.ValueKind == JsonValueKind.Null) return "";
        return v.ValueKind == JsonValueKind.String ? (v.GetString() ?? "") : v.GetRawText();
    }

    private static List<Member> ParseMembers(JsonElement arr, string what)
    {
        if (arr.ValueKind != JsonValueKind.Array) throw new IOException(what + " 必须是数组");
        var list = new List<Member>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in arr.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) throw new IOException(what + " 的成员必须是对象 {name,dataType,initValue?,comment?}");
            var m = new Member
            {
                Name = StrProp(item, "name").Trim(),
                DataType = StrProp(item, "dataType").Trim(),
                InitValue = StrProp(item, "initValue"),
                Comment = StrProp(item, "comment")
            };
            if (!Regex.IsMatch(m.Name, @"^[A-Za-z_][A-Za-z0-9_]*$"))
                throw new IOException($"成员名不合法：'{m.Name}'");
            if (m.DataType.Length == 0) throw new IOException($"成员 '{m.Name}' 缺少 dataType");
            if (!seen.Add(m.Name)) throw new IOException($"成员名重复：'{m.Name}'");
            list.Add(m);
        }
        return list;
    }

    private static List<Member> MembersFromReadResult(JsonElement readResult, string structName)
    {
        if (!readResult.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True)
        {
            string err = readResult.TryGetProperty("error", out var ep) ? ep.GetString() ?? "读取失败" : "读取失败";
            throw new IOException($"无法读取结构体 {structName}：{err}（请确认它是 H530 工程中的 STRUCT）");
        }
        if (!readResult.TryGetProperty("details", out var det) || det.ValueKind != JsonValueKind.Object
            || !det.TryGetProperty("members", out var arr) || arr.ValueKind != JsonValueKind.Array)
            throw new IOException($"'{structName}' 不是 STRUCT 或没有 members 定义");
        return ParseMembers(arr, "现有结构体成员");
    }

    private static bool SameMember(Member a, Member b) =>
        a.Name.Equals(b.Name, StringComparison.OrdinalIgnoreCase)
        && a.DataType.Equals(b.DataType, StringComparison.OrdinalIgnoreCase)
        && a.InitValue == b.InitValue && a.Comment == b.Comment;

    private sealed record StruRec(string Name, int TypeCode, string TypeStr, string Comment, byte[] Raw);

    private static int FindBytes(byte[] haystack, byte[] needle, int start)
    {
        for (int i = start; i <= haystack.Length - needle.Length; i++)
        {
            bool ok = true;
            for (int j = 0; j < needle.Length; j++) if (haystack[i + j] != needle[j]) { ok = false; break; }
            if (ok) return i;
        }
        return -1;
    }

    private static bool TryParseStruAt(byte[] bytes, byte[] nameBytes, int idx,
        out byte[] header, out byte[] postName, out List<StruRec> records)
    {
        header = postName = []; records = new List<StruRec>();
        try
        {
            int pos = idx + nameBytes.Length;
            if (pos + 8 > bytes.Length) return false;
            postName = bytes[pos..(pos + 4)]; pos += 4;
            uint count = BitConverter.ToUInt32(bytes, pos); pos += 4;
            if (count > 10000) return false;
            var list = new List<StruRec>();
            for (int i = 0; i < count; i++)
            {
                int start = pos;
                if (pos >= bytes.Length) return false;
                int tl = bytes[pos++];
                if (pos + tl + 4 >= bytes.Length) return false;
                string tstr = Encoding.UTF8.GetString(bytes, pos, tl); pos += tl;
                int code = (int)BitConverter.ToUInt32(bytes, pos); pos += 4;
                int nl = bytes[pos++];
                if (pos + nl >= bytes.Length) return false;
                string nm = Encoding.UTF8.GetString(bytes, pos, nl); pos += nl;
                int cl = bytes[pos++];
                if (pos + cl > bytes.Length) return false;
                string cm = Encoding.UTF8.GetString(bytes, pos, cl); pos += cl;
                var raw = new byte[pos - start];
                Array.Copy(bytes, start, raw, 0, raw.Length);
                list.Add(new StruRec(nm, code, tstr, cm, raw));
            }
            // Allow only trailing zero padding.
            for (int k = pos; k < bytes.Length; k++) if (bytes[k] != 0) return false;
            header = bytes[..idx];
            records = list;
            return true;
        }
        catch { return false; }
    }

    private static (byte[] Header, byte[] PostName, List<StruRec> Records) ParseExistingStru(byte[] bytes, string structName)
    {
        byte[] nb = Encoding.UTF8.GetBytes(structName);
        for (int start = 0, idx; (idx = FindBytes(bytes, nb, start)) >= 0; start = idx + 1)
            if (TryParseStruAt(bytes, nb, idx, out var h, out var pn, out var recs))
                return (h, pn, recs);
        throw new IOException($"无法解析现有结构体文件（格式不符合预期）：{structName}.stru");
    }

    private static (int Code, string TypeStr) MapTypeForStru(string rawType, string projectDir)
    {
        string dt = rawType.Trim();
        string up = dt.ToUpperInvariant();
        switch (up)
        {
            case "BOOL": return (1, "");
            case "INT": return (4, "");
            case "DINT": return (16, "");
            case "REAL": return (32, "");
        }
        var sm = Regex.Match(up, @"^STRING(?:<(\d+)>|\[(\d+)\])?$");
        if (sm.Success)
        {
            int n = int.TryParse(sm.Groups[1].Value.Length > 0 ? sm.Groups[1].Value : sm.Groups[2].Value, out var sn) ? sn : 20;
            return (2048, $"STRING<{n}>");
        }
        // Native array syntax REAL[30] etc.
        var nm = Regex.Match(dt, @"^([A-Za-z_][A-Za-z0-9_]*)\[(\d+)\]$");
        if (nm.Success)
            return (128, $"{nm.Groups[1].Value}[{nm.Groups[2].Value}]");
        // IEC syntax ARRAY[0..29] OF REAL
        var am = Regex.Match(dt, @"^ARRAY\[(\d+)\.\.(\d+)\]\s+OF\s+(.+)$", RegexOptions.IgnoreCase);
        if (am.Success)
        {
            int lo = int.Parse(am.Groups[1].Value), hi = int.Parse(am.Groups[2].Value);
            string baseType = am.Groups[3].Value.Trim();
            return (128, $"{baseType}[{hi - lo + 1}]");
        }
        if (File.Exists(Path.Combine(projectDir, dt + ".stru")))
            return (64, dt);
        throw new IOException($"暂不支持自动写入该成员类型：{rawType}（支持 BOOL/INT/DINT/REAL/STRING/一维数组/已有STRUCT）");
    }

    private static byte[] EncodeStruRecord(Member m, string projectDir)
    {
        var (code, tstr) = MapTypeForStru(m.DataType, projectDir);
        byte[] tb = Encoding.UTF8.GetBytes(tstr);
        byte[] nb = Encoding.UTF8.GetBytes(m.Name);
        byte[] cb = Encoding.UTF8.GetBytes(m.Comment ?? "");
        if (tb.Length > 255 || nb.Length > 255 || cb.Length > 255) throw new IOException($"成员名/类型/注释过长：{m.Name}");
        using var ms = new MemoryStream();
        ms.WriteByte((byte)tb.Length); ms.Write(tb);
        ms.Write(BitConverter.GetBytes((uint)code), 0, 4);
        ms.WriteByte((byte)nb.Length); ms.Write(nb);
        ms.WriteByte((byte)cb.Length); ms.Write(cb);
        return ms.ToArray();
    }

    public static async Task<JsonElement> RunAsync(string action, JsonElement args, WorkerClient worker, CancellationToken ct = default)
    {
        try
        {
            return action switch
            {
                "live_struct_prepare" => await PrepareAsync(args, worker, ct),
                "live_struct_apply" => await ApplyAsync(args, worker, ct),
                _ => Err("未知操作：" + action)
            };
        }
        catch (Exception ex)
        {
            return Err(ex.Message);
        }
    }

    private static async Task<JsonElement> PrepareAsync(JsonElement args, WorkerClient worker, CancellationToken ct)
    {
        string session = ReqStr(args, "session");
        string structName = ReqStr(args, "name");
        if (Path.GetFileName(structName) != structName || structName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new IOException("结构体名称无效");

        // 1) Locate the live window and make sure the displayed POU has no unsaved edits.
        var status = LiveEditor.Run("live_status", EmptyArgs());
        JsonElement? win = null;
        if (status.TryGetProperty("windows", out var wins) && wins.ValueKind == JsonValueKind.Array)
            foreach (var w in wins.EnumerateArray())
                if (w.TryGetProperty("session", out var sp) && sp.GetString() == session) { win = w; break; }
        if (win == null) throw new IOException("活动工程或程序已变化，请重新查询 live_status");
        if (!win.Value.TryGetProperty("offline", out var off) || off.ValueKind != JsonValueKind.True)
            throw new IOException("仅支持未登录且未连接的离线工程，请检查状态或对话框");
        if (!win.Value.TryGetProperty("st", out var stp) || stp.ValueKind != JsonValueKind.True)
            throw new IOException("当前页不是可编辑的 ST 子程序");
        string project = win.Value.GetProperty("project").GetString() ?? throw new IOException("无法确定工程路径");
        string baseHash = LivePlanGuard.Capture(project, "Struct");

        var verify = LiveEditor.Run("live_verify", JsonDocument.Parse(JsonSerializer.Serialize(new { session })).RootElement.Clone());
        if (!verify.TryGetProperty("ok", out var vok) || vok.ValueKind != JsonValueKind.True
                || !verify.TryGetProperty("modified", out var mod) || mod.ValueKind != JsonValueKind.False)
            throw new IOException("当前程序有未保存改动，请先执行 live_compile（保存工程）后再准备结构体修改");

        // 2) Read the current struct definition from the latest saved snapshot (read-only).
        var readRes = await worker.CallAsync("read_pou", JsonDocument.Parse(JsonSerializer.Serialize(new { projectPath = project, pouName = structName })).RootElement.Clone(), ct);
        var before = MembersFromReadResult(readRes, structName);

        bool hasMembers = args.TryGetProperty("members", out var membersEl) && membersEl.ValueKind != JsonValueKind.Null;
        bool hasAdd = args.TryGetProperty("addMembers", out var addEl) && addEl.ValueKind != JsonValueKind.Null;
        if (hasMembers == hasAdd) throw new IOException("members（完整成员表）与 addMembers（追加成员）必须且只能提供其一");

        List<Member> candidate;
        if (hasAdd)
        {
            var existingNames = before.Select(m => m.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var added = ParseMembers(addEl, "addMembers");
            if (added.Count == 0) throw new IOException("addMembers 不能为空");
            foreach (var m in added)
                if (existingNames.Contains(m.Name)) throw new IOException($"成员已存在：'{m.Name}'");
            candidate = before.Concat(added).ToList();
        }
        else
        {
            candidate = ParseMembers(membersEl, "members");
            if (candidate.Count == 0) throw new IOException("members 不能为空");
        }
        if (!hasAdd && candidate.Count == before.Count && candidate.Zip(before).All(p => SameMember(p.First, p.Second)))
            throw new IOException("目标结构体定义与当前完全一致，无需修改");

        // 3) Persist plan.
        var dir = Directory.CreateDirectory(PlanRoot);
        if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("计划目录不能是链接");
        LivePlanGuard.Check(project, "Struct", baseHash);
        var plan = new StructPlan
        {
            Id = Guid.NewGuid().ToString("N"),
            CreatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            State = "prepared",
            BaseHash = baseHash,
            Project = project,
            StructName = structName,
            Before = before,
            Members = candidate
        };
        string planPath = Path.Combine(dir.FullName, plan.Id + ".json");
        File.WriteAllText(planPath, JsonSerializer.Serialize(plan, JsonOpts), Utf8NoBom);

        var beforeByName = before.ToDictionary(m => m.Name, StringComparer.OrdinalIgnoreCase);
        var candNames = candidate.Select(m => m.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var addedNames = candidate.Where(m => !beforeByName.ContainsKey(m.Name)).Select(m => m.Name).ToArray();
        var removedNames = before.Where(m => !candNames.Contains(m.Name)).Select(m => m.Name).ToArray();
        var changedNames = candidate.Where(m => beforeByName.TryGetValue(m.Name, out var b) && !SameMember(b, m)).Select(m => m.Name).ToArray();

        return JsonSerializer.SerializeToElement(new
        {
            ok = true,
            planId = plan.Id,
            state = plan.State,
            project,
            structName,
            memberCountBefore = before.Count,
            memberCountAfter = candidate.Count,
            added = addedNames,
            removed = removedNames,
            changed = changedNames,
            planFile = planPath,
            instructions = "请在 AutoShop 中保存并完全退出 AutoShop（关闭整个程序窗口），然后调用 autoshop_live_struct_apply(planId=\"" + plan.Id + "\")。应用会离线写入 .stru 并备份工程；完成后重新打开工程并用 live_compile 验证。"
        }, JsonOpts);
    }

    private static async Task<JsonElement> ApplyAsync(JsonElement args, WorkerClient worker, CancellationToken ct)
    {
        string planId = ReqStr(args, "planId");
        if (!Regex.IsMatch(planId, "^[0-9a-fA-F]{32}$")) throw new IOException("planId 格式无效");
        string planPath = Path.Combine(PlanRoot, planId + ".json");
        if (!File.Exists(planPath)) throw new IOException("未找到待应用计划：" + planPath);
        using var lease = LivePlanGuard.Acquire(PlanRoot);
        var plan = JsonSerializer.Deserialize<StructPlan>(File.ReadAllText(planPath, Utf8NoBom), JsonOpts)
                   ?? throw new IOException("计划文件损坏");
        if (plan.Id != planId) throw new IOException("计划编号不一致");
        if (plan.State != "prepared") throw new IOException($"计划状态为 {plan.State}，不能再次应用");
        if (!Directory.Exists(plan.Project)) throw new IOException("工程目录不存在：" + plan.Project);

        // Refuse while AutoShop still has this project open or any .hcp is locked.
        var status = LiveEditor.Run("live_status", EmptyArgs());
        using var projectLease = LivePlanGuard.Acquire(plan.Project);
        if (!status.TryGetProperty("ok", out var checkedStatus) || checkedStatus.ValueKind != JsonValueKind.True)
            throw new IOException("无法核对工程窗口，请稍后再试");
        LivePlanGuard.Check(plan.Project, "Struct", plan.BaseHash);
        string normProject = Path.GetFullPath(plan.Project).TrimEnd('\\', '/');
        if (status.TryGetProperty("windows", out var wins) && wins.ValueKind == JsonValueKind.Array)
        {
            foreach (var w in wins.EnumerateArray())
            {
                if (w.TryGetProperty("project", out var pp) && pp.ValueKind == JsonValueKind.String)
                {
                    string wp = Path.GetFullPath(pp.GetString()!).TrimEnd('\\', '/');
                    if (wp.Equals(normProject, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("AutoShop 仍打开着该工程，请先完全退出 AutoShop（关闭整个程序窗口）再执行 live_struct_apply");
                }
            }
        }
        foreach (var hcp in Directory.EnumerateFiles(plan.Project, "*.hcp", SearchOption.TopDirectoryOnly))
        {
            try
            {
                using var probe = new FileStream(hcp, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException)
            {
                throw new IOException("工程文件仍被占用，请确认 AutoShop 已完全退出：" + Path.GetFileName(hcp));
            }
        }

        // Managed binary .stru rewrite (avoids the native upsert_structs crash seen on this build).
        if (Path.GetFileName(plan.StructName) != plan.StructName || plan.StructName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new IOException("结构体名称无效");
        var currentRead = await worker.CallAsync("read_pou", JsonSerializer.SerializeToElement(new
            { projectPath = plan.Project, pouName = plan.StructName }), ct);
        if (currentRead.TryGetProperty("snapshotPath", out var snapshot) && snapshot.ValueKind == JsonValueKind.String)
            throw new IOException("无法核对当前结构体，请重新准备");
        var currentMembers = MembersFromReadResult(currentRead, plan.StructName);
        if (currentMembers.Count != plan.Before.Count || !currentMembers.Zip(plan.Before).All(x => SameMember(x.First, x.Second)))
            throw new IOException("实际结构体与计划基线不同，请保存并重新准备");
        string struPath = Path.Combine(plan.Project, plan.StructName + ".stru");
        if (!File.Exists(struPath)) throw new IOException("目标结构体文件不存在（半自动流程仅支持修改已有 STRUCT）：" + struPath);

        // 1) Snapshot the project via Worker before touching any file.
        var snapArgs = JsonDocument.Parse(JsonSerializer.Serialize(new { projectPath = plan.Project }, JsonOpts)).RootElement.Clone();
        var snapRes = await worker.CallAsync("snapshot_project", snapArgs, ct);
        bool snapOk = snapRes.TryGetProperty("ok", out var sok) && sok.ValueKind == JsonValueKind.True;
        string? backupPath = snapOk && snapRes.TryGetProperty("backupPath", out var sbp) && sbp.ValueKind == JsonValueKind.String ? sbp.GetString() : null;
        if (!snapOk || string.IsNullOrEmpty(backupPath))
            throw new IOException("工程备份失败，已中止修改：" + (snapRes.TryGetProperty("error", out var se) ? se.GetString() : "snapshot_project 无返回"));

        byte[] original = File.ReadAllBytes(struPath);
        var (header, postName, origRecs) = ParseExistingStru(original, plan.StructName);
        var origByName = origRecs.ToDictionary(r => r.Name, StringComparer.OrdinalIgnoreCase);
        var beforeByName = plan.Before.ToDictionary(m => m.Name, StringComparer.OrdinalIgnoreCase);
        var encoded = new List<byte>();
        foreach (var m in plan.Members)
        {
            byte[] raw;
            if (origByName.TryGetValue(m.Name, out var orig)
                && (!beforeByName.TryGetValue(m.Name, out var bm) || SameMember(bm, m)))
            {
                raw = orig.Raw;
            }
            else
            {
                raw = EncodeStruRecord(m, plan.Project);
            }
            encoded.AddRange(raw);
        }
        var nb = Encoding.UTF8.GetBytes(plan.StructName);
        using (var ms = new MemoryStream())
        {
            ms.Write(header); ms.Write(nb); ms.Write(postName);
            ms.Write(BitConverter.GetBytes((uint)plan.Members.Count), 0, 4);
            byte[] enc = encoded.ToArray(); ms.Write(enc, 0, enc.Length);
            byte[] updated = ms.ToArray();
            string tmp = struPath + ".tmp-" + Guid.NewGuid().ToString("N");
            LivePlanGuard.Check(plan.Project, "Struct", plan.BaseHash);
            File.WriteAllBytes(tmp, updated);
            File.Move(tmp, struPath, overwrite: true);
        }

        // 2) Validate by reading the struct back from the now-offline project.
        int memberCountAfter = 0;
        try
        {
            var rdArgs = JsonDocument.Parse(JsonSerializer.Serialize(new { projectPath = plan.Project, pouName = plan.StructName }, JsonOpts)).RootElement.Clone();
            var rd = await worker.CallAsync("read_pou", rdArgs, ct);
            if (!rd.TryGetProperty("ok", out var rok) || rok.ValueKind != JsonValueKind.True
                || !rd.TryGetProperty("details", out var det) || !det.TryGetProperty("members", out var arr) || arr.ValueKind != JsonValueKind.Array)
                throw new IOException("回读验证失败：无法读取更新后的结构体");
            memberCountAfter = arr.GetArrayLength();
            var got = arr.EnumerateArray().Select(x => x.TryGetProperty("name", out var np) ? np.GetString() ?? "" : "")
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (memberCountAfter != plan.Members.Count || plan.Members.Any(m => !got.Contains(m.Name)))
                throw new IOException($"回读验证失败：成员数 {memberCountAfter}，期望 {plan.Members.Count}");
        }
        catch
        {
            // Roll back the .stru file from memory; project snapshot backup still exists.
            File.WriteAllBytes(struPath, original);
            throw;
        }

        plan.State = "applied";
        plan.AppliedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        plan.BackupPath = backupPath;
        File.WriteAllText(planPath, JsonSerializer.Serialize(plan, JsonOpts), Utf8NoBom);

        return JsonSerializer.SerializeToElement(new
        {
            ok = true,
            planId = plan.Id,
            state = plan.State,
            project = plan.Project,
            structName = plan.StructName,
            appliedAt = plan.AppliedAt,
            backupPath = plan.BackupPath,
            struPath,
            bytesBefore = original.Length,
            bytesAfter = new FileInfo(struPath).Length,
            memberCountBefore = origRecs.Count,
            memberCountAfter,
            instructions = "结构体已离线写入工程并备份。请重新打开 AutoShop 工程，待窗口稳定后用 live_compile 编译验证。若编译失败，可用 backupPath 恢复工程快照。"
        }, JsonOpts);
    }
}
