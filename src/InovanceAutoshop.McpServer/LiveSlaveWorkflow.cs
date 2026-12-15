using System.Buffers.Binary;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace InovanceAutoshop.McpServer;

/// <summary>
/// EXPERIMENTAL limited semi-automatic EtherCAT slave cloning.
/// Only previews an EXISTING slave record (same model/PDO as template), patching new node id,
/// name and optionally parent/slot. It does NOT allocate PDO/IO mappings; intended only for
/// test copies with explicit confirmClone=true. No PDO or IO changes are persisted.
/// </summary>
internal static class LiveSlaveWorkflow
{
    private sealed class SlaveBrief
    {
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("nodeId")] public int NodeId { get; set; }
        [JsonPropertyName("model")] public string Model { get; set; } = "";
        [JsonPropertyName("parent")] public string Parent { get; set; } = "";
        [JsonPropertyName("slot")] public string Slot { get; set; } = "";
    }
    private sealed class SlavePlan
    {
        [JsonPropertyName("baseHash")] public string? BaseHash { get; set; }
        [JsonPropertyName("id")] public string Id { get; set; } = "";
        [JsonPropertyName("createdAt")] public string CreatedAt { get; set; } = "";
        [JsonPropertyName("state")] public string State { get; set; } = "prepared";
        [JsonPropertyName("project")] public string Project { get; set; } = "";
        [JsonPropertyName("templateName")] public string TemplateName { get; set; } = "";
        [JsonPropertyName("newName")] public string NewName { get; set; } = "";
        [JsonPropertyName("newNodeId")] public int NewNodeId { get; set; }
        [JsonPropertyName("parent")] public string? Parent { get; set; }
        [JsonPropertyName("slot")] public string? Slot { get; set; }
        [JsonPropertyName("before")] public List<SlaveBrief> Before { get; set; } = new();
        [JsonPropertyName("appliedAt")] public string? AppliedAt { get; set; }
        [JsonPropertyName("backupPath")] public string? BackupPath { get; set; }
    }
    private sealed record Tlv(int Offset, uint Tag, byte[] Value);
    private sealed class SlaveRec
    {
        public int Start;
        public int End;
        public List<Tlv> Tlvs = new();
        public string Name = "";
        public string Model = "";
        public int NodeId;
        public string Parent = "";
        public string Slot = "";
        public bool IsRoot => Parent.Equals("EtherCAT", StringComparison.OrdinalIgnoreCase);
    }
    private sealed class SlaveBlock
    {
        public List<SlaveRec> Records = new();
        public byte[] Prefix = [];
        public byte[] Suffix = [];
        public int RootIndex = -1;
    }

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    private static readonly UTF8Encoding Utf8NoBom = new(false);
    private static string PlanRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AutoShopShared", "LiveSlavePlans");
    private static JsonElement Err(string message) => JsonSerializer.SerializeToElement(new { ok = false, error = message }, JsonOpts);
    private static JsonElement EmptyArgs() => JsonDocument.Parse("{}").RootElement.Clone();
    private static string ReqStr(JsonElement args, string key)
    {
        if (!args.TryGetProperty(key, out var v) || v.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(v.GetString()))
            throw new IOException("缺少参数：" + key);
        return v.GetString()!.Trim();
    }

    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFFu;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int bit = 0; bit < 8; bit++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }
        return ~crc;
    }

    // Walk the flat TLV stream from offset 0 (with the 9-byte section separators AutoShop writes).
    private static List<Tlv> WalkTlvs(byte[] file, int endExclusive)
    {
        var list = new List<Tlv>();
        int pos = 0;
        while (pos + 8 <= endExclusive)
        {
            uint tag = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(pos, 4));
            uint len = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(pos + 4, 4));
            if (tag == 0 && (len == 0 || len == 4) && pos + 9 <= endExclusive && file[pos + 8] <= 1) { pos += 9; continue; }
            if (len > (uint)(endExclusive - pos - 8)) throw new IOException($"EtherCat.dat 在偏移 {pos} 处 TLV 长度异常");
            list.Add(new Tlv(pos, tag, file.AsSpan(pos + 8, (int)len).ToArray()));
            pos += 8 + (int)len;
        }
        return list;
    }

    private static string StrVal(List<Tlv> tlvs, uint tag)
    {
        var t = tlvs.FirstOrDefault(x => x.Tag == tag);
        if (t == null) return "";
        try { return Encoding.UTF8.GetString(t.Value).TrimEnd('\0'); }
        catch { return ""; }
    }
    private static int IntVal(List<Tlv> tlvs, uint tag, int fallback = 0)
    {
        var t = tlvs.FirstOrDefault(x => x.Tag == tag);
        return t != null && t.Value.Length >= 4 ? BinaryPrimitives.ReadInt32LittleEndian(t.Value) : fallback;
    }

    private static SlaveBlock ParseSlaveBlock(byte[] file)
    {
        if (file.Length < 12) throw new IOException("EtherCat.dat 太小");
        var tlvs = WalkTlvs(file, file.Length - 4);
        var occ = new List<int>();
        for (int i = 0; i < tlvs.Count; i++) if (tlvs[i].Tag == 0x20000000) occ.Add(i);
        if (occ.Count == 0) throw new IOException("EtherCat.dat 中未找到 EtherCAT 从站记录（0x20000000）");
        var block = new SlaveBlock();
        for (int k = 0; k < occ.Count; k++)
        {
            int startIdx = occ[k];
            int endIdx;
            if (k + 1 < occ.Count) endIdx = occ[k + 1];
            else
            {
                // The last record is the root AS_C6 ("EtherCAT"); it only contains 0x2000xxxx TLVs.
                // Stop before the next global section (0x30000000 / 0x40000000 / ...).
                endIdx = startIdx + 1;
                while (endIdx < tlvs.Count && (tlvs[endIdx].Tag >> 24) == 0x20) endIdx++;
            }
            var rec = new SlaveRec();
            rec.Start = tlvs[startIdx].Offset;
            rec.End = endIdx < tlvs.Count ? tlvs[endIdx].Offset : file.Length - 4;
            for (int j = startIdx; j < endIdx; j++) rec.Tlvs.Add(tlvs[j]);
            rec.Name = StrVal(rec.Tlvs, 0x20000122);
            rec.Model = StrVal(rec.Tlvs, 0x20000123);
            rec.NodeId = IntVal(rec.Tlvs, 0x20000103);
            rec.Parent = StrVal(rec.Tlvs, 0x20000127);
            rec.Slot = StrVal(rec.Tlvs, 0x20000128);
            if (rec.IsRoot) block.RootIndex = block.Records.Count;
            block.Records.Add(rec);
        }
        if (block.RootIndex < 0 || block.RootIndex != block.Records.Count - 1)
            throw new IOException("不支持的 EtherCAT.dat 结构：根节点 AS_C6 不在最后一个从站记录");
        block.Prefix = file[..block.Records[0].Start];
        block.Suffix = file[block.Records[^1].End..];
        return block;
    }

    private static SlaveBrief BriefOf(SlaveRec r) => new()
    {
        Name = r.Name, NodeId = r.NodeId, Model = r.Model, Parent = r.Parent, Slot = r.Slot
    };

    private static byte[] SerializeTlv(uint tag, byte[] value)
    {
        byte[] b = new byte[8 + value.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(0, 4), tag);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(4, 4), value.Length);
        Buffer.BlockCopy(value, 0, b, 8, value.Length);
        return b;
    }
    private static byte[] SerializeRec(List<Tlv> tlvs)
    {
        using var ms = new MemoryStream();
        foreach (var t in tlvs) { var b = SerializeTlv(t.Tag, t.Value); ms.Write(b, 0, b.Length); }
        return ms.ToArray();
    }
    private static byte[] IntBytes(int v) { var b = new byte[4]; BinaryPrimitives.WriteInt32LittleEndian(b, v); return b; }
    private static void SetTlv(List<Tlv> tlvs, uint tag, byte[] value)
    {
        int idx = tlvs.FindIndex(t => t.Tag == tag);
        if (idx < 0) tlvs.Add(new Tlv(0, tag, value));
        else tlvs[idx] = new Tlv(0, tag, value);
    }

    public static JsonElement Run(string action, JsonElement args, CancellationToken ct = default)
    {
        try
        {
            return action switch
            {
                "live_slave_prepare" => PrepareAsync(args),
                "live_slave_apply" => Preview(args, ct),
                _ => Err("未知操作：" + action)
            };
        }
        catch (Exception ex) { return Err(ex.Message); }
    }

    private static JsonElement PrepareAsync(JsonElement args)
    {
        string session = ReqStr(args, "session");
        string templateName = ReqStr(args, "template");
        string newName = ReqStr(args, "name");
        if (!args.TryGetProperty("confirmClone", out var cc) || cc.ValueKind != JsonValueKind.True)
            throw new IOException("受限克隆仅用于测试副本，需显式传 confirmClone=true 表示已知限制（不改 PDO/IO 映射）");

        var status = LiveEditor.Run("live_status", EmptyArgs());
        JsonElement? win = null;
        if (status.TryGetProperty("windows", out var wins) && wins.ValueKind == JsonValueKind.Array)
            foreach (var w in wins.EnumerateArray())
                if (w.TryGetProperty("session", out var sp) && sp.GetString() == session) { win = w; break; }
        if (win == null) throw new IOException("活动工程或程序已变化，请重新查询 live_status");
        if (!win.Value.TryGetProperty("offline", out var off) || off.ValueKind != JsonValueKind.True)
            throw new IOException("仅支持未登录且未连接的离线工程，请检查状态或对话框");
        string project = win.Value.GetProperty("project").GetString() ?? throw new IOException("无法确定工程路径");
        string baseHash = LivePlanGuard.Capture(project, "Slave");
        bool isSt = win.Value.TryGetProperty("st", out var stp) && stp.ValueKind == JsonValueKind.True;
        if (isSt)
        {
            var verify = LiveEditor.Run("live_verify", JsonDocument.Parse(JsonSerializer.Serialize(new { session })).RootElement.Clone());
            if (!verify.TryGetProperty("ok", out var vok) || vok.ValueKind != JsonValueKind.True
                || !verify.TryGetProperty("modified", out var mod) || mod.ValueKind != JsonValueKind.False)
                throw new IOException("当前程序有未保存改动，请先执行 live_compile（保存工程）后再准备从站克隆");
        }

        string ecatPath = Path.Combine(project, "EtherCat.dat");
        if (!File.Exists(ecatPath)) throw new IOException("未找到 EtherCat.dat");
        byte[] file = File.ReadAllBytes(ecatPath);
        var block = ParseSlaveBlock(file);
        var template = block.Records.FirstOrDefault(r => r.Name.Equals(templateName, StringComparison.OrdinalIgnoreCase))
            ?? throw new IOException("找不到模板从站：" + templateName + "。现有从站：" + string.Join("、", block.Records.Select(r => r.Name)));
        if (template.IsRoot || template.Parent.Equals("EtherCAT", StringComparison.OrdinalIgnoreCase))
            throw new IOException("不能克隆根节点 AS_C6，请选择现有从站设备");
        if (block.Records.Any(r => r.Name.Equals(newName, StringComparison.OrdinalIgnoreCase)))
            throw new IOException("新从站名称已存在：" + newName);
        int nextId = block.Records.Max(r => r.NodeId) + 1;
        if (nextId > 127) throw new IOException("已无可用节点号");
        string parent = args.TryGetProperty("parent", out var pp) && pp.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(pp.GetString()) ? pp.GetString()!.Trim() : template.Parent;
        string slot = args.TryGetProperty("slot", out var ss) && ss.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(ss.GetString()) ? ss.GetString()!.Trim() : template.Slot;

        LivePlanGuard.Check(project, "Slave", baseHash);
        var plan = new SlavePlan
        {
            Id = Guid.NewGuid().ToString("N"),
            CreatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            State = "prepared",
            BaseHash = baseHash,
            Project = project,
            TemplateName = template.Name,
            NewName = newName,
            NewNodeId = nextId,
            Parent = parent,
            Slot = slot,
            Before = block.Records.Select(BriefOf).ToList()
        };
        var dir = Directory.CreateDirectory(PlanRoot);
        if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("计划目录不能是链接");
        string planPath = Path.Combine(dir.FullName, plan.Id + ".json");
        File.WriteAllText(planPath, JsonSerializer.Serialize(plan, JsonOpts), Utf8NoBom);

        return JsonSerializer.SerializeToElement(new
        {
            ok = true,
            planId = plan.Id,
            state = plan.State,
            project,
            template = new { name = template.Name, nodeId = template.NodeId, model = template.Model, parent = template.Parent, slot = template.Slot },
            newSlave = new { name = newName, nodeId = nextId, parent, slot },
            existingSlaveCount = block.Records.Count,
            existingSlaves = plan.Before,
            planFile = planPath,
            warning = "只读预览，不写入工程。仅在内存中复制模板从站的完整 TLV 记录并改节点号/名称/(parent,slot)，不会重新分配 PDO/IO 过程数据、站地址映射或变量表；仅用于测试副本，真机添加设备请在 AutoShop 界面用设备库添加。",
            instructions = "退出后用 live_slave_apply 查看内存预览，不写入工程。"
        }, JsonOpts);
    }

    private static JsonElement Preview(JsonElement args, CancellationToken ct)
    {
        string planId = ReqStr(args, "planId");
        if (!Regex.IsMatch(planId, "^[0-9a-fA-F]{32}$")) throw new IOException("planId 格式无效");
        string planPath = Path.Combine(PlanRoot, planId + ".json");
        if (!File.Exists(planPath)) throw new IOException("未找到待应用计划：" + planPath);
        using var lease = LivePlanGuard.Acquire(PlanRoot);
        var plan = JsonSerializer.Deserialize<SlavePlan>(File.ReadAllText(planPath, Utf8NoBom), JsonOpts)
                   ?? throw new IOException("计划文件损坏");
        if (plan.Id != planId) throw new IOException("计划编号不一致");
        if (plan.State != "prepared") throw new IOException($"计划状态为 {plan.State}，不能再次应用");
        if (!Directory.Exists(plan.Project)) throw new IOException("工程目录不存在：" + plan.Project);

        var status = LiveEditor.Run("live_status", EmptyArgs());
        using var projectLease = LivePlanGuard.Acquire(plan.Project);
        if (!status.TryGetProperty("ok", out var checkedStatus) || checkedStatus.ValueKind != JsonValueKind.True)
            throw new IOException("无法核对工程窗口，请稍后再试");
        LivePlanGuard.Check(plan.Project, "Slave", plan.BaseHash);
        string normProject = Path.GetFullPath(plan.Project).TrimEnd('\\', '/');
        if (status.TryGetProperty("windows", out var wins) && wins.ValueKind == JsonValueKind.Array)
            foreach (var w in wins.EnumerateArray())
                if (w.TryGetProperty("project", out var pp) && pp.ValueKind == JsonValueKind.String
                    && Path.GetFullPath(pp.GetString()!).TrimEnd('\\', '/').Equals(normProject, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("AutoShop 仍打开着该工程，请先完全退出 AutoShop（关闭整个程序窗口）再执行 live_slave_apply");
        foreach (var hcp in Directory.EnumerateFiles(plan.Project, "*.hcp", SearchOption.TopDirectoryOnly))
        {
            try { using var probe = new FileStream(hcp, FileMode.Open, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) { throw new IOException("工程文件仍被占用，请确认 AutoShop 已完全退出：" + Path.GetFileName(hcp)); }
        }

        string ecatPath = Path.Combine(plan.Project, "EtherCat.dat");
        if (!File.Exists(ecatPath)) throw new IOException("未找到 EtherCat.dat");
        byte[] original = File.ReadAllBytes(ecatPath);
        if (original.Length < 8 || Crc32(original.AsSpan(0, original.Length - 4)) != BinaryPrimitives.ReadUInt32LittleEndian(original.AsSpan(original.Length - 4, 4)))
            throw new IOException("现有 EtherCat.dat CRC 校验失败，拒绝修改");
        var block = ParseSlaveBlock(original);
        bool same = block.Records.Count == plan.Before.Count && block.Records.Zip(plan.Before).All(p =>
            p.First.Name.Equals(p.Second.Name, StringComparison.OrdinalIgnoreCase)
            && p.First.NodeId == p.Second.NodeId && p.First.Parent.Equals(p.Second.Parent, StringComparison.OrdinalIgnoreCase)
            && p.First.Slot.Equals(p.Second.Slot, StringComparison.OrdinalIgnoreCase));
        if (!same) throw new IOException("准备之后 EtherCAT 从站配置发生变化，请重新执行 live_slave_prepare");
        var template = block.Records.FirstOrDefault(r => r.Name.Equals(plan.TemplateName, StringComparison.OrdinalIgnoreCase))
            ?? throw new IOException("模板从站已不存在：" + plan.TemplateName);
        if (block.Records.Any(r => r.Name.Equals(plan.NewName, StringComparison.OrdinalIgnoreCase)))
            throw new IOException("新从站名称已存在：" + plan.NewName);

        ct.ThrowIfCancellationRequested();
        // No writes to the project until all PDO and IO mappings can be independently verified.
        // 2) Clone template TLV record and patch node id / name / parent / slot.
        var clone = template.Tlvs.Select(t => new Tlv(0, t.Tag, t.Value.ToArray())).ToList();
        SetTlv(clone, 0x20000101, IntBytes(-plan.NewNodeId));
        SetTlv(clone, 0x20000103, IntBytes(plan.NewNodeId));
        SetTlv(clone, 0x20000132, IntBytes(plan.NewNodeId));
        SetTlv(clone, 0x20000122, Encoding.UTF8.GetBytes(plan.NewName));
        if (!string.IsNullOrEmpty(plan.Parent)) SetTlv(clone, 0x20000127, Encoding.UTF8.GetBytes(plan.Parent!));
        if (!string.IsNullOrEmpty(plan.Slot)) SetTlv(clone, 0x20000128, Encoding.UTF8.GetBytes(plan.Slot!));
        byte[] newRecBytes = SerializeRec(clone);

        // 3) Rebuild file: prefix + child records + new record + root record + suffix, then CRC.
        byte[] prefix = (byte[])block.Prefix.Clone();
        {
            // Header tag 0x10000009 (1 byte) holds the physical EtherCAT slave count.
            int p0 = 0; bool patched = false;
            while (p0 + 8 <= prefix.Length)
            {
                uint tag = BinaryPrimitives.ReadUInt32LittleEndian(prefix.AsSpan(p0, 4));
                uint len = BinaryPrimitives.ReadUInt32LittleEndian(prefix.AsSpan(p0 + 4, 4));
                if (tag == 0 && (len == 0 || len == 4) && p0 + 9 <= prefix.Length && prefix[p0 + 8] <= 1) { p0 += 9; continue; }
                if (len > (uint)(prefix.Length - p0 - 8)) break;
                if (tag == 0x10000009 && len == 1)
                {
                    if (prefix[p0 + 8] > 250) throw new IOException("从站数量计数异常");
                    prefix[p0 + 8] = (byte)(block.Records.Count + 1);
                    patched = true; break;
                }
                p0 += 8 + (int)len;
            }
            if (!patched) throw new IOException("EtherCat.dat 中未找到从站计数标签 0x10000009，拒绝修改");
        }
        using (var body = new MemoryStream())
        {
            body.Write(prefix);
            for (int i = 0; i < block.Records.Count; i++)
            {
                if (i == block.RootIndex) body.Write(newRecBytes);
                var r = block.Records[i];
                body.Write(original, r.Start, r.End - r.Start);
            }
            body.Write(block.Suffix, 0, block.Suffix.Length - 4);
            byte[] bodyBytes = body.ToArray();
            uint crc = Crc32(bodyBytes);
            byte[] final = new byte[bodyBytes.Length + 4];
            Buffer.BlockCopy(bodyBytes, 0, final, 0, bodyBytes.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(final.AsSpan(bodyBytes.Length, 4), crc);
            var parsed = ParseSlaveBlock(final);
            var got = parsed.Records.Single(r => r.Name.Equals(plan.NewName, StringComparison.OrdinalIgnoreCase));
            if (got.NodeId != plan.NewNodeId || !got.Parent.Equals(plan.Parent ?? template.Parent, StringComparison.OrdinalIgnoreCase))
                throw new IOException("从站预览校验失败");
            LivePlanGuard.Check(plan.Project, "Slave", plan.BaseHash);
            var preview = LivePlanGuard.SlavePreview(block.Records.Count, parsed.Records.Count, got.NodeId, got.Name);
            plan.State = "previewed";
            LivePlanGuard.AtomicWrite(planPath, JsonSerializer.SerializeToUtf8Bytes(plan, JsonOpts));
            return JsonSerializer.SerializeToElement(new { ok = true, state = plan.State, previewOnly = true,
                projectModified = false, mappingsAllocated = false, preview, planId = plan.Id,
                warning = "仅完成内存预览，未分配 PDO/IO，未写入工程。请使用 AutoShop 设备库添加从站。" }, JsonOpts);
        }
    }
}
