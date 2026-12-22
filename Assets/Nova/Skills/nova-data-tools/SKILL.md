---
name: nova-data-tools
description: 使用 NovaDataTool 打表，读取 CSV、Excel 和 JSON，查询 GameSchame、刷新配置或校验唯一索引。
---

# 打表与配置读取

## 打表流程

1. 打开 [NovaDataTool 手册](../../../../Tools/NovaDataTool/README.md)。将表源放在 `Tools/NovaDataTool/Source`，并将表路径加入 [client_csv_list_csharp.txt](../../../../Tools/NovaDataTool/client_csv_list_csharp.txt)。清单相对路径以清单所在目录为基准。CSV、XLS 和 XLSX 的读取规则见工具说明。
2. 基于 [AppSetting.csv](../../../../Tools/NovaDataTool/Source/AppSetting.csv) 的 `{name}`、`{type}`、`{desc}`、`{filter}` 和 `{index}` 行定义字段。每个有效索引行按出现顺序生成 `_0`、`_1` 等查询，唯一性检查针对最终索引。`--unique-index-tables AppSetting` 只限制指定表，新表按需加入逗号分隔的名单。允许重复值的表不适合全局 `--unique-index`。
3. 从工程根目录运行 `.\Tools\NovaDataTool\打表.bat`，检查退出码，等待 Unity 刷新。传参将替换默认参数。每组稳定的全表清单使用独立输出目录，重复生成会覆盖同名输出并依据 `NovaDataTool.manifest.txt` 清除失效文件。不要手改生成物。
4. [ProjectApplication](../../Runtime/Business/ProjectApplication.cs) 启动时调用 `GameSchame.Init()`，初始化失败需检查生成的 JSON 和索引约束。释放时调用 `GameSchame.Clear()`。`GameScheme` 与 `GameSchame` 共享静态状态。

```csharp
using Nova.Generated.Config;

// 在应用 LoadConfig 完成后调用
var row = GameSchame.AppSetting_0(1);
var label = row?.value;
var count = GameSchame.AppSetting_nums();
var first = GameSchame.AppSetting(0);
```

默认模板预期 `label` 为 `NovaFramework`，`count` 为 1。越界和缺失键返回 null。修改源值后重新生成并重进 Play 检查数值。使用临时副本测试重复主键应失败。更多场景见[配置表手册](../../Docs/24_配置表打表与读取.md)。

## 自定义来源和热刷新

- 在一个 `ConfigService` 中按生成表名注册所有 JSON。整型键可用 `RegisterJson<T>`，字符串或宽整数可用 `RegisterJsonByKey<T>`，多列组合键用 `RegisterCompositeJson<T>`，列顺序与表源保持一致。
- 使用 `ConfigTableLoader.FromJsonStrict<T>`、`FromJsonByKeyStrict<T>` 或 `FromJsonCompositeStrict<T>` 先校验新数据。通过 `configs.Replace(next)` 替换后重建查询索引。静态 `GameSchame.Init(configs)` 会切换静态对象。容器中已注册的 `IGameScheme` 引用不会自动重定向，需同步更新注入策略，或在原 `Cgamescheme` 实例上调用 `Create(configs)` 并检查返回值。
- 失败时保留旧数据。刷新成功后重新取行，避免展示旧对象。需要多条匹配时在底层表使用 `LookupAll` 或 `LookupAllByKey`。

## Semantic CSV files

Use `Nova.Framework.Data.SemanticCsvDocument` for CSV files whose name row contains a `{name}` marker, such as `{name}id,displayName`. `Parse` reads text and `Load` reads a file. The marker is removed from the matching column name. The file's preamble is retained for serialization, and `Bias` reports the one-based record number of the semantic header.

```csharp
var document = SemanticCsvDocument.Load(path, Encoding.UTF8);
var row = document.GetRecord(0); // zero-based data-row index
var id = row["id"];
var matchingRows = document.GetRecords("displayName", "Alice");
row.SetValue("displayName", "Updated name");
document.AddRecord(new Dictionary<string, string>
{
    ["id"] = "42",
    ["displayName"] = "New entry",
});
document.Save(outputPath, Encoding.UTF8);
```

Rows support quoted commas, escaped quotes, and quoted line breaks. Missing fields return `null`. Extra fields are ignored. Unknown names passed to `SetValue` or `AddRecord` raise `ArgumentException`. Missing semantic headers, malformed quoted fields, and file I/O failures raise exceptions. `ClearRecords()` removes data rows while retaining the preamble and header.

Keep source parsing and resource loading at the boundary. Convert rows into typed records before gameplay systems consume them. Use `ConfigTableLoader.FromJsonStrict<T>` when central registration is unnecessary. Use `FromCsv` only for the simpler Nova CSV shape with an ordinary header row and an integer first column. Add EditMode tests for each new runtime convention.
