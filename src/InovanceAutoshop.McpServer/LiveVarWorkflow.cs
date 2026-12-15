using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace InovanceAutoshop.McpServer;

/// <summary>
/// Semi-automatic global variable / FB-instance editing for an open AutoShop project.
/// Step 1 (prepare): validate requested variables and persist a plan (no file changes).
/// Step 2 (apply): after the user exits AutoShop, call the Worker's offline upsert_variables
/// (which snapshots the project and updates .gvt / 功能块实例.fbi).
/// </summary>
internal static class LiveVarWorkflow
{
    private sealed class VarDef
    {
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("dataType")] public string DataType { get; set; } = "";
        [JsonPropertyName("tableName")] public string TableName { get; set; } = "";
        [JsonPropertyName("initValue")] public string InitValue { get; set; } = "";
        [JsonPropertyName("comment")] public string Comment { get; set; } = "";
        [JsonPropertyName("retain")] public bool Retain { get; set; }
        [JsonPropertyName("softElem")] public string SoftElem { get; set; } = "";
        [JsonPropertyName("isFbInstance")] public bool IsFbInstance { get; set; }
    }

    private sealed class VarPlan
    {
        [JsonPropertyName("baseHash")] public string? BaseHash { get; set; }
        [JsonPropertyName("id")] public string Id { get; set; } = "";
        [JsonPropertyName("createdAt")] public string CreatedAt { get; set; } = "";
        [JsonPropertyName("state")] public string State { get; set; } = "prepared";
        [JsonPropertyName("project")] public string Project { get; set; } = "";
        [JsonPropertyName("variables")] public List<VarDef> Variables { get; set; } = new();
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
        "AutoShopShared", "LiveVarPlans");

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

    private static bool BoolProp(JsonElement obj, string key)
    {
        if (!obj.TryGetProperty(key, out var v)) return false;
        if (v.ValueKind == JsonValueKind.True) return true;
        if (v.ValueKind == JsonValueKind.String) return bool.TryParse(v.GetString(), out var b) && b;
        return false;
    }

    private static List<VarDef> ParseVariables(JsonElement arr, string defaultTable)
    {
        if (arr.ValueKind != JsonValueKind.Array) throw new IOException("variables 必须是数组");
        var list = new List<VarDef>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in arr.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) throw new IOException("variables 元素必须是对象 {name,dataType,tableName?,initValue?,comment?,retain?,softElem?,isFbInstance?}");
            var v = new VarDef
            {
                Name = StrProp(item, "name").Trim(),
                DataType = StrProp(item, "dataType").Trim(),
                TableName = Path.GetFileNameWithoutExtension(StrProp(item, "tableName").Trim()),
                InitValue = StrProp(item, "initValue"),
                Comment = StrProp(item, "comment"),
                Retain = BoolProp(item, "retain"),
                SoftElem = StrProp(item, "softElem").Trim(),
                IsFbInstance = BoolProp(item, "isFbInstance")
            };
            if (!Regex.IsMatch(v.Name, @"^[A-Za-z_][A-Za-z0-9_]*$"))
                throw new IOException($"变量名不合法：'{v.Name}'");
            if (v.DataType.Length == 0) throw new IOException($"变量 '{v.Name}' 缺少 dataType");
            if (!seen.Add(v.Name)) throw new IOException($"同一计划中变量名重复：'{v.Name}'");
            if (v.TableName.Length == 0) v.TableName = defaultTable;
            if (v.TableName.Length == 0) v.TableName = "MainVar";
            list.Add(v);
        }
        if (list.Count == 0) throw new IOException("variables 不能为空");
        return list;
    }

    public static async Task<JsonElement> RunAsync(string action, JsonElement args, WorkerClient worker, CancellationToken ct = default)
    {
        try
        {
            return action switch
            {
                "live_variables_prepare" => await PrepareAsync(args, worker, ct),
                "live_variables_apply" => await ApplyAsync(args, worker, ct),
                _ => Err("未知操作：" + action)
            };
        }
        catch (Exception ex)
        {
            return Err(ex.Message);
        }
    }

    private static Task<JsonElement> PrepareAsync(JsonElement args, WorkerClient worker, CancellationToken ct)
    {
        string session = ReqStr(args, "session");
        string defaultTable = args.TryGetProperty("tableName", out var tn) && tn.ValueKind == JsonValueKind.String
            ? Path.GetFileNameWithoutExtension(tn.GetString()!.Trim())
            : "";

        // 1) live window checks (same safety rules as ST live edit).
        var status = LiveEditor.Run("live_status", EmptyArgs());
        JsonElement? win = null;
        if (status.TryGetProperty("windows", out var wins) && wins.ValueKind == JsonValueKind.Array)
            foreach (var w in wins.EnumerateArray())
                if (w.TryGetProperty("session", out var sp) && sp.GetString() == session) { win = w; break; }
        if (win == null) throw new IOException("活动工程或程序已变化，请重新查询 live_status");
        if (!win.Value.TryGetProperty("offline", out var off) || off.ValueKind != JsonValueKind.True)
            throw new IOException("仅支持未登录且未连接的离线工程，请检查状态或对话框");
        bool isSt = win.Value.TryGetProperty("st", out var stp) && stp.ValueKind == JsonValueKind.True;
        string project = win.Value.GetProperty("project").GetString() ?? throw new IOException("无法确定工程路径");
        string baseHash = LivePlanGuard.Capture(project, "Var");

        // 变量表/功能块实例页本身不是 ST；只有当前恰好是 ST 页时才检查未保存改动。
        if (isSt)
        {
            var verify = LiveEditor.Run("live_verify", JsonDocument.Parse(JsonSerializer.Serialize(new { session })).RootElement.Clone());
            if (!verify.TryGetProperty("ok", out var vok) || vok.ValueKind != JsonValueKind.True
                || !verify.TryGetProperty("modified", out var mod) || mod.ValueKind != JsonValueKind.False)
                throw new IOException("当前程序有未保存改动，请先执行 live_compile（保存工程）后再准备变量表修改");
        }

        if (!args.TryGetProperty("variables", out var varsEl) || varsEl.ValueKind != JsonValueKind.Array)
            throw new IOException("缺少 variables 数组");
        var variables = ParseVariables(varsEl, defaultTable);

        var dir = Directory.CreateDirectory(PlanRoot);
        if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("计划目录不能是链接");
        LivePlanGuard.Check(project, "Var", baseHash);
        var plan = new VarPlan
        {
            Id = Guid.NewGuid().ToString("N"),
            CreatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            State = "prepared",
            BaseHash = baseHash,
            Project = project,
            Variables = variables
        };
        string planPath = Path.Combine(dir.FullName, plan.Id + ".json");
        File.WriteAllText(planPath, JsonSerializer.Serialize(plan, JsonOpts), Utf8NoBom);

        return Task.FromResult(JsonSerializer.SerializeToElement(new
        {
            ok = true,
            planId = plan.Id,
            state = plan.State,
            project,
            variableCount = variables.Count,
            variables = variables.Select(v => new
            {
                name = v.Name,
                dataType = v.DataType,
                tableName = v.IsFbInstance ? "功能块实例" : v.TableName,
                initValue = v.InitValue,
                comment = v.Comment,
                retain = v.Retain,
                softElem = v.SoftElem,
                isFbInstance = v.IsFbInstance
            }).ToArray(),
            planFile = planPath,
            instructions = "请在 AutoShop 中保存并完全退出 AutoShop（关闭整个程序窗口），然后调用 autoshop_live_variables_apply(planId=\"" + plan.Id + "\")。应用会离线写入 .gvt / 功能块实例.fbi 并备份工程；完成后重新打开工程并用 live_compile 验证。"
        }, JsonOpts));
    }

    private static async Task<JsonElement> ApplyAsync(JsonElement args, WorkerClient worker, CancellationToken ct)
    {
        string planId = ReqStr(args, "planId");
        if (!Regex.IsMatch(planId, "^[0-9a-fA-F]{32}$")) throw new IOException("planId 格式无效");
        string planPath = Path.Combine(PlanRoot, planId + ".json");
        if (!File.Exists(planPath)) throw new IOException("未找到待应用计划：" + planPath);
        using var lease = LivePlanGuard.Acquire(PlanRoot);
        var plan = JsonSerializer.Deserialize<VarPlan>(File.ReadAllText(planPath, Utf8NoBom), JsonOpts)
                   ?? throw new IOException("计划文件损坏");
        if (plan.Id != planId) throw new IOException("计划编号不一致");
        if (plan.State != "prepared") throw new IOException($"计划状态为 {plan.State}，不能再次应用");
        if (!Directory.Exists(plan.Project)) throw new IOException("工程目录不存在：" + plan.Project);

        // Refuse while AutoShop still has this project open or any .hcp is locked.
        var status = LiveEditor.Run("live_status", EmptyArgs());
        using var projectLease = LivePlanGuard.Acquire(plan.Project);
        if (!status.TryGetProperty("ok", out var checkedStatus) || checkedStatus.ValueKind != JsonValueKind.True)
            throw new IOException("无法核对工程窗口，请稍后再试");
        LivePlanGuard.Check(plan.Project, "Var", plan.BaseHash);
        string normProject = Path.GetFullPath(plan.Project).TrimEnd('\\', '/');
        if (status.TryGetProperty("windows", out var wins) && wins.ValueKind == JsonValueKind.Array)
        {
            foreach (var w in wins.EnumerateArray())
            {
                if (w.TryGetProperty("project", out var pp) && pp.ValueKind == JsonValueKind.String)
                {
                    string wp = Path.GetFullPath(pp.GetString()!).TrimEnd('\\', '/');
                    if (wp.Equals(normProject, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("AutoShop 仍打开着该工程，请先完全退出 AutoShop（关闭整个程序窗口）再执行 live_variables_apply");
                }
            }
        }
        foreach (var hcp in Directory.EnumerateFiles(plan.Project, "*.hcp", SearchOption.TopDirectoryOnly))
        {
            try { using var probe = new FileStream(hcp, FileMode.Open, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException)
            {
                throw new IOException("工程文件仍被占用，请确认 AutoShop 已完全退出：" + Path.GetFileName(hcp));
            }
        }

        var varsNode = new JsonArray();
        foreach (var v in plan.Variables)
        {
            var o = new JsonObject
            {
                ["name"] = v.Name,
                ["dataType"] = v.DataType,
                ["tableName"] = v.TableName,
                ["initValue"] = v.InitValue,
                ["comment"] = v.Comment,
                ["retain"] = v.Retain,
                ["softElem"] = v.SoftElem,
                ["isFbInstance"] = v.IsFbInstance
            };
            varsNode.Add(o);
        }
        var argObj = new JsonObject
        {
            ["projectPath"] = plan.Project,
            ["packHcpp"] = false,
            ["variables"] = varsNode
        };
        var upsertArgs = JsonDocument.Parse(argObj.ToJsonString()).RootElement.Clone();
        LivePlanGuard.Check(plan.Project, "Var", plan.BaseHash);
        var workerResult = await worker.CallAsync("upsert_variables", upsertArgs, ct);
        bool ok = workerResult.TryGetProperty("ok", out var okProp) && okProp.ValueKind == JsonValueKind.True;
        if (!ok)
        {
            string err = workerResult.TryGetProperty("error", out var ep) ? ep.GetString() ?? "upsert_variables 失败" : "upsert_variables 失败";
            throw new IOException("写入变量失败：" + err);
        }

        plan.State = "applied";
        plan.AppliedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        plan.BackupPath = workerResult.TryGetProperty("backupPath", out var bp) && bp.ValueKind == JsonValueKind.String ? bp.GetString() : null;
        File.WriteAllText(planPath, JsonSerializer.Serialize(plan, JsonOpts), Utf8NoBom);

        return JsonSerializer.SerializeToElement(new
        {
            ok = true,
            planId = plan.Id,
            state = plan.State,
            project = plan.Project,
            appliedAt = plan.AppliedAt,
            backupPath = plan.BackupPath,
            workerResult,
            instructions = "变量已离线写入工程并备份。请重新打开 AutoShop 工程，待窗口稳定后用 live_compile 编译验证；若失败可用 backupPath 恢复工程快照。"
        }, JsonOpts);
    }
}
