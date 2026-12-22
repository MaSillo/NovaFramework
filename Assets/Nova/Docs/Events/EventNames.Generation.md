# 导出事件常量清单

使用 [generate_event_names.ps1](generate_event_names.ps1) 读取 [EventDefine.cs](../../Runtime/Framework/Events/EventDefine.cs) 中的字符串常量，并导出包含 `name` 和 `value` 的 JSON 清单。脚本只写入指定的清单文件。

在 Unity 工程根目录打开 PowerShell，运行以下命令。

```powershell
.\Assets\Nova\Docs\Events\generate_event_names.ps1 -ProjectPath . -SourcePath .\Assets\Nova\Runtime\Framework\Events\EventDefine.cs -OutputPath Temp\event_names.json
```

`ProjectPath` 指向 Unity 工程根目录，`SourcePath` 指向 C# 源文件。省略 `OutputPath` 时，结果写入工程内的 `Assets/Nova/Docs/Events/generated_event_names.json`。重复运行会覆盖指定输出。

脚本匹配单行的 `public const string NAME = "value";` 或 `const string NAME = "value";` 声明，按名称排序。它适用于直接赋值的非空字符串常量。

新业务事件优先使用强类型事件。字符串事件的注册、派发和清理见 [nova-events](../../Skills/nova-events/SKILL.md)。
