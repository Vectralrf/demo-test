using System.Buffers.Binary;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace InovanceAutoshop.McpServer;

/// <summary>
/// Semi-automatic motion-control axis addition for an open AutoShop project.
/// EtherCat.dat is edited in a structure-preserving way: existing axis records are kept
/// byte-for-byte, and the new axis record is cloned from an existing record and patched
/// (axisId / UTF-8 name / type flags / requested parameters). MaxMCID in .hcp is updated
/// through the Worker. AutoShop must be fully closed for apply.
/// </summary>
internal static class LiveAxisWorkflow
{
    private sealed class AxisBrief
    {
        [JsonPropertyName("axisId")] public int AxisId { get; set; }
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("axisType")] public string AxisType { get; set; } = "Existing";
    }

    private sealed class AxisPlan
    {
        [JsonPropertyName("baseHash")] public string? BaseHash { get; set; }
        [JsonPropertyName("id")] public string Id { get; set; } = "";
        [JsonPropertyName("createdAt")] public string CreatedAt { get; set; } = "";
        [JsonPropertyName("state")] public string State { get; set; } = "prepared";
        [JsonPropertyName("project")] public string Project { get; set; } = "";
        [JsonPropertyName("before")] public List<AxisBrief> Before { get; set; } = new();
        [JsonPropertyName("added")] public JsonArray Added { get; set; } = new();
        [JsonPropertyName("etherCatCycleUs")] public int? EtherCatCycleUs { get; set; }
        [JsonPropertyName("appliedAt")] public string? AppliedAt { get; set; }
        [JsonPropertyName("backupPath")] public string? BackupPath { get; set; }
    }

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    private static readonly UTF8Encoding Utf8NoBom = new(false);
    private static readonly byte[] EcatEofMarker = Convert.FromHexString("004254890400000000000000000000000400000000");

    private static string PlanRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AutoShopShared", "LiveAxisPlans");
    private static JsonElement Err(string message) =>
        JsonSerializer.SerializeToElement(new { ok = false, error = message }, JsonOpts);
    private static JsonElement EmptyArgs() => JsonDocument.Parse("{}").RootElement.Clone();

    // ---------------------------------------------------------------- JSON helpers
    private static string ReqStr(JsonElement args, string key)
    {
        if (!args.TryGetProperty(key, out var v) || v.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(v.GetString()))
            throw new IOException("缺少参数：" + key);
        return v.GetString()!.Trim();
    }
    private static int? GetIntCI(JsonElement obj, string camelName)
    {
        foreach (var p in obj.EnumerateObject())
            if (p.Name.Equals(camelName, StringComparison.OrdinalIgnoreCase))
            {
                if (p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetInt32(out var n)) return n;
                if (p.Value.ValueKind == JsonValueKind.String && int.TryParse(p.Value.GetString(), out var s)) return s;
            }
        return null;
    }
    private static double? GetDoubleCI(JsonElement obj, string camelName)
    {
        foreach (var p in obj.EnumerateObject())
            if (p.Name.Equals(camelName, StringComparison.OrdinalIgnoreCase))
            {
                if (p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetDouble(out var n)) return n;
                if (p.Value.ValueKind == JsonValueKind.String && double.TryParse(p.Value.GetString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var s)) return s;
            }
        return null;
    }
    private static string? GetStrCI(JsonElement obj, string camelName)
    {
        foreach (var p in obj.EnumerateObject())
            if (p.Name.Equals(camelName, StringComparison.OrdinalIgnoreCase))
                return p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : p.Value.ToString();
        return null;
    }

    // ---------------------------------------------------------------- EtherCat.dat TLV helpers
    private sealed record Tlv(uint Tag, byte[] Value)
    {
        public int TagInt => Value.Length >= 4 ? BinaryPrimitives.ReadInt32LittleEndian(Value) : 0;
        public float TagFloat => Value.Length >= 4 ? BinaryPrimitives.ReadSingleLittleEndian(Value) : 0f;
        public double TagDouble => Value.Length >= 8 ? BinaryPrimitives.ReadDoubleLittleEndian(Value) : 0d;
    }
    private sealed record AxisTable(byte[] Prefix, byte[] TableHeader, byte[] RecordsRaw, List<List<Tlv>> Records, byte[] TailWithoutCrc)
    {
        public int Count => Records.Count;
    }

    private static int FindTagOffset(byte[] buf, uint target, int start = 0)
    {
        int pos = start;
        while (pos + 8 <= buf.Length)
        {
            uint tag = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(pos, 4));
            uint len = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(pos + 4, 4));
            if (tag == target) return pos;
            if (tag == 0 && (len == 0 || len == 4) && pos + 9 <= buf.Length && buf[pos + 8] <= 1) { pos += 9; continue; }
            if (len > (uint)(buf.Length - pos - 8)) break;
            pos += 8 + (int)len;
        }
        return -1;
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

    private static AxisTable ParseAxisTable(byte[] file, string structNameForError = "EtherCat.dat")
    {
        int axisPos = FindTagOffset(file, 0x70000000);
        if (axisPos < 0 || axisPos + 12 > file.Length)
            throw new IOException($"{structNameForError} 中未找到运动轴表（0x70000000）");
        if (BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(axisPos + 4, 4)) != 4)
            throw new IOException("运动轴表长度字段异常");
        int count = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(axisPos + 8, 4));
        if (count < 0 || count > 128) throw new IOException("运动轴数量异常：" + count);

        int pos = axisPos + 12;
        var records = new List<List<Tlv>>();
        var recordStarts = new List<int>();
        for (int i = 0; i < count; i++)
        {
            int start = pos;
            if (pos + 8 > file.Length || BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(pos, 4)) != 0x80000000)
                throw new IOException($"第 {i} 个运动轴记录起始标记异常");
            recordStarts.Add(start);
            var tlvs = new List<Tlv>();
            bool first = true;
            while (pos + 8 <= file.Length)
            {
                uint tag = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(pos, 4));
                int len = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(pos + 4, 4));
                if (!first && (tag == 0x80000000 || (tag >> 24) != 0x80)) break; // next axis record or end-of-table marker
                if ((tag >> 24) != 0x80 || len < 0 || pos + 8 + len > file.Length)
                    throw new IOException($"运动轴记录 {i} 内 TLV 异常（tag=0x{tag:X8}, len={len}）");
                tlvs.Add(new Tlv(tag, file.AsSpan(pos + 8, len).ToArray()));
                pos += 8 + len;
                first = false;
            }
            records.Add(tlvs);
        }
        int lastEnd = pos;
        // Only EOF marker (and CRC) may remain after the last axis record.
        int tailLen = file.Length - 4 - lastEnd;
        if (tailLen < 0) throw new IOException("EtherCat.dat 尾部长度异常");
        byte[] tail = file.AsSpan(lastEnd, tailLen).ToArray();
        if (tail.Length < EcatEofMarker.Length)
            throw new IOException("EtherCat.dat 缺少结束标记");

        return new AxisTable(
            file[..axisPos],
            file[axisPos..(axisPos + 8)],
            file[(axisPos + 12)..lastEnd],
            records,
            tail);
    }

    private static AxisBrief BriefOf(List<Tlv> rec, int index)
    {
        int id = rec.FirstOrDefault(t => t.Tag == 0x80000104)?.TagInt ?? index;
        string name = rec.FirstOrDefault(t => t.Tag == 0x80000129) is { } nt
            ? Encoding.UTF8.GetString(nt.Value).TrimEnd('\0')
            : $"Axis_{index}";
        int realFlag = rec.FirstOrDefault(t => t.Tag == 0x80000108)?.TagInt ?? 1;
        string type = realFlag == 0 ? "Virtual" : "Existing";
        return new AxisBrief { AxisId = id, Name = name, AxisType = type };
    }

    private static List<AxisBrief> ReadProjectAxes(string project)
    {
        string ecat = Path.Combine(project, "EtherCat.dat");
        if (!File.Exists(ecat)) throw new IOException("未找到 EtherCat.dat：" + ecat);
        byte[] file = File.ReadAllBytes(ecat);
        var table = ParseAxisTable(file);
        return table.Records.Select(BriefOf).ToList();
    }

    private static void SetTagInt(List<Tlv> tlvs, uint tag, int value)
    {
        var v = new byte[4]; BinaryPrimitives.WriteInt32LittleEndian(v, value);
        ReplaceTag(tlvs, tag, v, 4);
    }
    private static void SetTagFloat(List<Tlv> tlvs, uint tag, double value)
    {
        var v = new byte[4]; BinaryPrimitives.WriteSingleLittleEndian(v, (float)value);
        ReplaceTag(tlvs, tag, v, 4);
    }
    private static void SetTagDouble(List<Tlv> tlvs, uint tag, double value)
    {
        var v = new byte[8]; BinaryPrimitives.WriteDoubleLittleEndian(v, value);
        ReplaceTag(tlvs, tag, v, 8);
    }
    private static void SetTagString(List<Tlv> tlvs, uint tag, string value)
    {
        var v = Encoding.UTF8.GetBytes(value);
        ReplaceTag(tlvs, tag, v, -1);
    }
    private static void ReplaceTag(List<Tlv> tlvs, uint tag, byte[] newValue, int expectedOldLen)
    {
        int idx = tlvs.FindIndex(t => t.Tag == tag);
        if (idx < 0)
        {
            // Append at the end if the template lacks this tag (still a 0x80xxxxxx TLV).
            tlvs.Add(new Tlv(tag, newValue));
            return;
        }
        if (expectedOldLen >= 0 && tlvs[idx].Value.Length != expectedOldLen)
            throw new IOException($"TLV 0x{tag:X8} 长度异常：{tlvs[idx].Value.Length}");
        tlvs[idx] = new Tlv(tag, newValue);
    }

    private static byte[] SerializeRecord(List<Tlv> tlvs)
    {
        using var ms = new MemoryStream();
        byte[] h = new byte[8];
        foreach (var t in tlvs)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(0, 4), t.Tag);
            BinaryPrimitives.WriteInt32LittleEndian(h.AsSpan(4, 4), t.Value.Length);
            ms.Write(h);
            ms.Write(t.Value);
        }
        return ms.ToArray();
    }

    private static byte[] BuildNewAxisRecord(List<Tlv> template, string name, int axisId, string axisType, JsonElement spec)
    {
        var tlvs = template.ToList(); // shallow copy; we replace entries
        SetTagInt(tlvs, 0x80000104, axisId);
        SetTagString(tlvs, 0x80000129, name);

        bool isVirtual = axisType.Equals("Virtual", StringComparison.OrdinalIgnoreCase);
        bool isPulse = axisType.Equals("Pulse", StringComparison.OrdinalIgnoreCase);
        // Type flags (mirroring the existing AutoShop record structure).
        SetTagInt(tlvs, 0x80000108, isVirtual ? 0 : 1);       // real axis flag: 0 = Virtual
        SetTagInt(tlvs, 0x8000011A, isPulse ? 1 : 0);
        SetTagInt(tlvs, 0x8000013D, isPulse ? 1 : 4);
        SetTagInt(tlvs, 0x8000013E, isPulse ? 4 : 5);
        SetTagInt(tlvs, 0x8000013F, 0);
        SetTagInt(tlvs, 0x80000101, isVirtual ? -1 : (GetIntCI(spec, "slaveStationId") ?? axisId + 1));
        SetTagInt(tlvs, 0x80000103, GetIntCI(spec, "pulseChannel") ?? (isPulse ? axisId : 0));
        if (!string.IsNullOrEmpty(GetStrCI(spec, "slaveModelName")))
            SetTagString(tlvs, 0x80000107, GetStrCI(spec, "slaveModelName")!);

        bool isLinear = GetStrCI(spec, "isLinear") is string ils ? !(ils.Equals("false", StringComparison.OrdinalIgnoreCase) || ils == "0") : true;
        if (spec.TryGetProperty("isLinear", out var lv) && lv.ValueKind == JsonValueKind.False) isLinear = false;
        SetTagInt(tlvs, 0x80000111, isLinear ? 1 : 0);
        SetTagInt(tlvs, 0x8000011B, GetIntCI(spec, "pulsesPerRev") ?? 10000);
        SetTagDouble(tlvs, 0x8000011C, GetDoubleCI(spec, "unitsPerRev") ?? 10.0);
        SetTagDouble(tlvs, 0x80000110, GetDoubleCI(spec, "moduloPeriod") ?? 360.0);
        SetTagInt(tlvs, 0x80000120, GetIntCI(spec, "gearNumerator") ?? 1);
        SetTagInt(tlvs, 0x80000121, GetIntCI(spec, "gearDenominator") ?? 1);
        SetTagFloat(tlvs, 0x8000012A, GetDoubleCI(spec, "maxVelocity") ?? 500.0);
        SetTagFloat(tlvs, 0x8000012B, GetDoubleCI(spec, "maxAcceleration") ?? 5000.0);
        SetTagFloat(tlvs, 0x8000012D, GetDoubleCI(spec, "emergencyStopDecel") ?? 10000.0);
        SetTagInt(tlvs, 0x80000123, GetIntCI(spec, "homingMode") ?? 35);
        SetTagFloat(tlvs, 0x80000126, GetDoubleCI(spec, "homeVelocityHigh") ?? 100.0);
        SetTagFloat(tlvs, 0x80000125, GetDoubleCI(spec, "homeVelocityLow") ?? 10.0);
        SetTagInt(tlvs, 0x80000128, GetIntCI(spec, "homeAcceleration") ?? 50000);
        bool soft = spec.TryGetProperty("enableSoftLimit", out var sl) && sl.ValueKind == JsonValueKind.True;
        SetTagInt(tlvs, 0x8000010B, soft ? 1 : 0);
        SetTagDouble(tlvs, 0x8000010C, GetDoubleCI(spec, "softLimitPositive") ?? 1000.0);
        SetTagDouble(tlvs, 0x8000010D, GetDoubleCI(spec, "softLimitNegative") ?? 0.0);
        return SerializeRecord(tlvs);
    }

    // ---------------------------------------------------------------- workflow
    public static async Task<JsonElement> RunAsync(string action, JsonElement args, WorkerClient worker, CancellationToken ct = default)
    {
        try
        {
            return action switch
            {
                "live_axis_prepare" => PrepareAsync(args),
                "live_axis_apply" => await ApplyAsync(args, worker, ct),
                _ => Err("未知操作：" + action)
            };
        }
        catch (Exception ex) { return Err(ex.Message); }
    }

    private static JsonElement PrepareAsync(JsonElement args)
    {
        string session = ReqStr(args, "session");
        var status = LiveEditor.Run("live_status", EmptyArgs());
        JsonElement? win = null;
        if (status.TryGetProperty("windows", out var wins) && wins.ValueKind == JsonValueKind.Array)
            foreach (var w in wins.EnumerateArray())
                if (w.TryGetProperty("session", out var sp) && sp.GetString() == session) { win = w; break; }
        if (win == null) throw new IOException("活动工程或程序已变化，请重新查询 live_status");
        if (!win.Value.TryGetProperty("offline", out var off) || off.ValueKind != JsonValueKind.True)
            throw new IOException("仅支持未登录且未连接的离线工程，请检查状态或对话框");
        string project = win.Value.GetProperty("project").GetString() ?? throw new IOException("无法确定工程路径");
        string baseHash = LivePlanGuard.Capture(project, "Axis");
        bool isSt = win.Value.TryGetProperty("st", out var stp) && stp.ValueKind == JsonValueKind.True;
        if (isSt)
        {
            var verify = LiveEditor.Run("live_verify", JsonDocument.Parse(JsonSerializer.Serialize(new { session })).RootElement.Clone());
            if (!verify.TryGetProperty("ok", out var vok) || vok.ValueKind != JsonValueKind.True
                || !verify.TryGetProperty("modified", out var mod) || mod.ValueKind != JsonValueKind.False)
                throw new IOException("当前程序有未保存改动，请先执行 live_compile（保存工程）后再准备运动轴修改");
        }

        if (!args.TryGetProperty("axes", out var axesEl) || axesEl.ValueKind != JsonValueKind.Array || axesEl.GetArrayLength() == 0)
            throw new IOException("缺少非空 axes 数组");
        bool confirmHardware = args.TryGetProperty("confirmHardware", out var ch) && ch.ValueKind == JsonValueKind.True;
        int? cycleUs = args.TryGetProperty("etherCatCycleUs", out var ce) && ce.ValueKind == JsonValueKind.Number && ce.TryGetInt32(out var c) ? c : null;

        var before = ReadProjectAxes(project);
        int nextId = before.Count == 0 ? 0 : before.Max(x => x.AxisId) + 1;
        var existingNames = before.Select(x => x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var existingIds = before.Select(x => x.AxisId).ToHashSet();
        var addedIds = new HashSet<int>();
        var added = new JsonArray();
        var addedNames = new List<string>();
        var addedTypes = new List<string>();
        foreach (var ax in axesEl.EnumerateArray())
        {
            if (ax.ValueKind != JsonValueKind.Object) throw new IOException("axes 元素必须是对象");
            string name = (GetStrCI(ax, "name") ?? "").Trim();
            if (name.Length == 0) throw new IOException("运动轴缺少 name");
            if (existingNames.Contains(name) || addedNames.Contains(name, StringComparer.OrdinalIgnoreCase))
                throw new IOException("轴名重复：" + name);
            string typeRaw = (GetStrCI(ax, "axisType") ?? GetStrCI(ax, "type") ?? "").Trim();
            string type = typeRaw.Equals("Virtual", StringComparison.OrdinalIgnoreCase) ? "Virtual"
                : typeRaw.Equals("Pulse", StringComparison.OrdinalIgnoreCase) ? "Pulse"
                : typeRaw.Equals("EtherCAT", StringComparison.OrdinalIgnoreCase) || typeRaw.Equals("Real", StringComparison.OrdinalIgnoreCase) || typeRaw.Equals("Servo", StringComparison.OrdinalIgnoreCase) ? "EtherCAT" : "";
            if (type.Length == 0) throw new IOException($"轴 '{name}' 必须指定 axisType=Virtual/Pulse/EtherCAT");
            int id = GetIntCI(ax, "axisId") ?? nextId;
            if (id < 0 || id > 127) throw new IOException("axisId 必须在 0..127");
            if (existingIds.Contains(id) || addedIds.Contains(id)) throw new IOException("axisId 重复：" + id);
            addedIds.Add(id); if (id >= nextId) nextId = id + 1;

            var o = new JsonObject();
            o["axisId"] = id;
            o["name"] = name;
            o["axisType"] = type;
            foreach (var prop in ax.EnumerateObject())
            {
                if (prop.Name.Equals("name", StringComparison.OrdinalIgnoreCase) || prop.Name.Equals("axisId", StringComparison.OrdinalIgnoreCase)
                    || prop.Name.Equals("axisType", StringComparison.OrdinalIgnoreCase) || prop.Name.Equals("type", StringComparison.OrdinalIgnoreCase)) continue;
                o[prop.Name] = JsonNode.Parse(prop.Value.GetRawText());
            }
            added.Add(o);
            addedNames.Add(name); addedTypes.Add(type);
        }
        if (addedTypes.Any(t => t != "Virtual") && !confirmHardware)
            throw new IOException("新增 Pulse/EtherCAT 物理轴需显式传 confirmHardware=true，并确认接线、驱动器参数与安全联锁；建议先在测试副本用 Virtual 轴验证");

        var dir = Directory.CreateDirectory(PlanRoot);
        if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("计划目录不能是链接");
        LivePlanGuard.Check(project, "Axis", baseHash);
        var plan = new AxisPlan
        {
            Id = Guid.NewGuid().ToString("N"),
            CreatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            State = "prepared",
            BaseHash = baseHash,
            Project = project,
            Before = before,
            Added = added,
            EtherCatCycleUs = cycleUs
        };
        string planPath = Path.Combine(dir.FullName, plan.Id + ".json");
        File.WriteAllText(planPath, JsonSerializer.Serialize(plan, JsonOpts), Utf8NoBom);

        return JsonSerializer.SerializeToElement(new
        {
            ok = true,
            planId = plan.Id,
            state = plan.State,
            project,
            existingAxisCount = before.Count,
            afterAxisCount = before.Count + added.Count,
            existingAxes = before,
            added,
            etherCatCycleUs = cycleUs,
            planFile = planPath,
            warning = "新增轴会追加到 EtherCat.dat 轴表并更新工程 MaxMCID；请确认程序中的 Axis、AxisMb、AxisControl、AxisData 等数组容量足够，否则编译或运行会越界。",
            instructions = "请在 AutoShop 中保存并完全退出 AutoShop（关闭整个程序窗口），然后调用 autoshop_live_axis_apply(planId=\"" + plan.Id + "\")。应用会结构保留式重写 EtherCat.dat 并备份工程；完成后重新打开工程并用 live_compile 验证。"
        }, JsonOpts);
    }

    private static async Task<JsonElement> ApplyAsync(JsonElement args, WorkerClient worker, CancellationToken ct)
    {
        string planId = ReqStr(args, "planId");
        if (!Regex.IsMatch(planId, "^[0-9a-fA-F]{32}$")) throw new IOException("planId 格式无效");
        string planPath = Path.Combine(PlanRoot, planId + ".json");
        if (!File.Exists(planPath)) throw new IOException("未找到待应用计划：" + planPath);
        using var lease = LivePlanGuard.Acquire(PlanRoot);
        var plan = JsonSerializer.Deserialize<AxisPlan>(File.ReadAllText(planPath, Utf8NoBom), JsonOpts)
                   ?? throw new IOException("计划文件损坏");
        if (plan.Id != planId) throw new IOException("计划编号不一致");
        if (plan.State != "prepared") throw new IOException($"计划状态为 {plan.State}，不能再次应用");
        if (!Directory.Exists(plan.Project)) throw new IOException("工程目录不存在：" + plan.Project);

        var status = LiveEditor.Run("live_status", EmptyArgs());
        using var projectLease = LivePlanGuard.Acquire(plan.Project);
        if (!status.TryGetProperty("ok", out var checkedStatus) || checkedStatus.ValueKind != JsonValueKind.True)
            throw new IOException("无法核对工程窗口，请稍后再试");
        LivePlanGuard.Check(plan.Project, "Axis", plan.BaseHash);
        string normProject = Path.GetFullPath(plan.Project).TrimEnd('\\', '/');
        if (status.TryGetProperty("windows", out var wins) && wins.ValueKind == JsonValueKind.Array)
            foreach (var w in wins.EnumerateArray())
                if (w.TryGetProperty("project", out var pp) && pp.ValueKind == JsonValueKind.String
                    && Path.GetFullPath(pp.GetString()!).TrimEnd('\\', '/').Equals(normProject, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("AutoShop 仍打开着该工程，请先完全退出 AutoShop（关闭整个程序窗口）再执行 live_axis_apply");
        foreach (var hcp in Directory.EnumerateFiles(plan.Project, "*.hcp", SearchOption.TopDirectoryOnly))
        {
            try { using var probe = new FileStream(hcp, FileMode.Open, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) { throw new IOException("工程文件仍被占用，请确认 AutoShop 已完全退出：" + Path.GetFileName(hcp)); }
        }

        string ecatPath = Path.Combine(plan.Project, "EtherCat.dat");
        if (!File.Exists(ecatPath)) throw new IOException("未找到 EtherCat.dat");
        byte[] original = File.ReadAllBytes(ecatPath);
        uint storedCrc = BinaryPrimitives.ReadUInt32LittleEndian(original.AsSpan(original.Length - 4, 4));
        if (Crc32(original.AsSpan(0, original.Length - 4)) != storedCrc)
            throw new IOException("现有 EtherCat.dat CRC 校验失败，拒绝修改");
        var table = ParseAxisTable(original);
        var currentBriefs = table.Records.Select(BriefOf).ToList();
        bool same = currentBriefs.Count == plan.Before.Count && currentBriefs.Zip(plan.Before).All(p =>
            p.First.AxisId == p.Second.AxisId && p.First.Name.Equals(p.Second.Name, StringComparison.OrdinalIgnoreCase));
        if (!same) throw new IOException("准备之后工程的运动轴配置发生了变化，请重新执行 live_axis_prepare");
        if (table.Records.Count == 0) throw new IOException("EtherCat.dat 中没有可作模板的现有轴记录");

        // 1) Backup project through Worker.
        var snapArgs = JsonDocument.Parse(JsonSerializer.Serialize(new { projectPath = plan.Project }, JsonOpts)).RootElement.Clone();
        var snapRes = await worker.CallAsync("snapshot_project", snapArgs, ct);
        bool snapOk = snapRes.TryGetProperty("ok", out var sok) && sok.ValueKind == JsonValueKind.True;
        string? backupPath = snapOk && snapRes.TryGetProperty("backupPath", out var sbp) && sbp.ValueKind == JsonValueKind.String ? sbp.GetString() : null;
        if (!snapOk || string.IsNullOrEmpty(backupPath))
            throw new IOException("工程备份失败，已中止修改：" + (snapRes.TryGetProperty("error", out var se) ? se.GetString() : "unknown"));

        // 2) Build new records (clone template, patch) and rewrite EtherCat.dat with fresh CRC.
        var template = table.Records[0];
        var newRecords = new List<byte[]>();
        var addedNames = new List<string>();
        int addedIndex = 0;
        foreach (var node in plan.Added)
        {
            if (node is not JsonObject jo) throw new IOException("计划中的新增轴数据损坏");
            var specEl = JsonDocument.Parse(jo.ToJsonString()).RootElement.Clone();
            int axisId = GetIntCI(specEl, "axisId") ?? (currentBriefs.Max(x => x.AxisId) + 1 + addedIndex);
            string name = GetStrCI(specEl, "name") ?? "";
            string axisType = GetStrCI(specEl, "axisType") ?? "Virtual";
            newRecords.Add(BuildNewAxisRecord(template, name, axisId, axisType, specEl));
            addedNames.Add(name);
            addedIndex++;
        }

        byte[] final;
        using (var body = new MemoryStream())
        {
            body.Write(table.Prefix);
            body.Write(table.TableHeader);
            byte[] cnt = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(cnt, table.Records.Count + newRecords.Count);
            body.Write(cnt);
            body.Write(table.RecordsRaw);
            foreach (var rec in newRecords) body.Write(rec);
            body.Write(table.TailWithoutCrc);
            byte[] bodyBytes = body.ToArray();
            uint crc = Crc32(bodyBytes);
            final = new byte[bodyBytes.Length + 4];
            Buffer.BlockCopy(bodyBytes, 0, final, 0, bodyBytes.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(final.AsSpan(bodyBytes.Length, 4), crc);
        }

        // Stage the encrypted project counter outside the project; the worker never edits the original.
        var targetHcp = Directory.GetFiles(plan.Project, "*.hcp").Single();
        byte[] originalHcp = File.ReadAllBytes(targetHcp);
        string staged = Path.Combine(PlanRoot, plan.Id + "-" + Guid.NewGuid().ToString("N") + ".hcp");
        LivePlanGuard.AtomicWrite(staged, originalHcp);
        int memberCountAfter = table.Records.Count + newRecords.Count;
        var result = await worker.CallAsync("set_max_mcid",
            JsonSerializer.SerializeToElement(new { projectPath = staged, count = memberCountAfter }), ct);
        if (!result.TryGetProperty("ok", out var mok) || mok.ValueKind != JsonValueKind.True
            || result.GetProperty("maxMCID").GetInt32() != memberCountAfter)
            throw new IOException("临时工程 MaxMCID 校验失败，原工程未写入");
        byte[] nextHcp = File.ReadAllBytes(staged);
        LivePlanGuard.Check(plan.Project, "Axis", plan.BaseHash);
        ct.ThrowIfCancellationRequested();
        try
        {
            LivePlanGuard.CommitAxis(ecatPath, original, final, targetHcp, originalHcp, nextHcp, () =>
            {
                var parsed = ParseAxisTable(File.ReadAllBytes(ecatPath));
                var got = parsed.Records.Select(BriefOf).ToList();
                if (parsed.Count != memberCountAfter || addedNames.Any(n => !got.Any(g => g.Name == n)))
                    throw new IOException("运动轴回读不一致");
                plan.State = "applied";
                plan.AppliedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                plan.BackupPath = backupPath;
                LivePlanGuard.AtomicWrite(planPath, JsonSerializer.SerializeToUtf8Bytes(plan, JsonOpts));
            });
        }
        catch (Exception err) { throw new IOException(err.Message + "。工程备份：" + backupPath, err); }

        return JsonSerializer.SerializeToElement(new
        {
            ok = true,
            planId = plan.Id,
            state = plan.State,
            project = plan.Project,
            appliedAt = plan.AppliedAt,
            backupPath = plan.BackupPath,
            axisCountBefore = table.Records.Count,
            axisCountAfter = memberCountAfter,
            added = addedNames,
            etherCatDat = ecatPath,
            instructions = "运动轴配置已结构保留式写入 EtherCat.dat 并更新 MaxMCID、备份工程。请重新打开 AutoShop 工程并用 live_compile 编译验证；若失败可用 backupPath 恢复。"
        }, JsonOpts);
    }
}
