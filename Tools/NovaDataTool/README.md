# Nova C# 打表工具

NovaDataTool 按清单读取 CSV 和 Excel 工作簿，生成 Unity 可编译的 C# 行类型与 JSON 配置数据。默认随包的清单只有 Source/AppSetting.csv，生产项目可以替换清单并增加自己的表。

## 一键打表

在工程根目录运行 Tools/NovaDataTool/打表.bat。生成的 C# 放到 Assets/Nova/Runtime/Business/Generated/ConfigTables，JSON 放到 Assets/Resources/Nova/ConfigTables。重复执行会覆盖同名生成文件，manifest 会清理上一次清单中已经移除的生成表。唯一性可通过 --unique-index-tables 指定。

生成后在代码中调用 GameSchame.Init()，然后用 GameSchame.AppSetting_0(1) 查询。更多表格字段和 API 见[配置表打表与读取](../../Assets/Nova/Docs/24_配置表打表与读取.md)。

## 自定义命令

    Tools\NovaDataTool\Build-NovaDataTool.bat
    Tools\NovaDataTool\bin\NovaDataTool.exe 打表 --input "Tools\NovaDataTool\Source" --code-out "Temp\Tables\Code" --data-out "Temp\Tables\Data" --namespace Nova.Generated.Config --filter c --encoding auto

输入可以是一份 CSV、一份 xls/xlsx、文件夹或清单。清单相对路径以清单所在目录为基准。auto 编码先尝试 UTF-8，再回退到 GBK。旧命令 generate 仍兼容。

## 验证

运行 Tools/NovaDataTool/Test-NovaDataTool.ps1。它在临时目录验证中文命令、重复打表、失败保护、唯一性、清单刷新、CSV/XLSX 优先级和生成 C# 编译，不写入 Assets。
