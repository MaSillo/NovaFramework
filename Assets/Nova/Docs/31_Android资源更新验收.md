# Android 资源更新验收

测试使用完整仓库中的 Unity 2022.3.62f3c1、Android Build Support、IL2CPP、Node.js 20 或更高版本和支持 adb reverse 的 Android 设备或模拟器。以仓库根目录为工作目录。将 `NOVA_UNITY_EDITOR`、`NOVA_ADB`、`NOVA_AAPT` 设为对应可执行文件的绝对路径，`NOVA_DEVICE` 设为 adb 列出的目标序列号。MuMu 环境请使用模拟器自带的 adb，避免混用不同版本。

~~~powershell
$stamp = Get-Date -Format yyyyMMdd-HHmmss
$project = Join-Path (Split-Path $PWD.Path -Parent) "NovaTest-$stamp"
$out = Join-Path $PWD.Path "Builds/Validation/AB-$stamp"
New-Item -ItemType Directory -Force (Split-Path $out -Parent) | Out-Null
node Tools/AndroidProbe/build.mjs $env:NOVA_UNITY_EDITOR $project
if ($LASTEXITCODE) { throw "查看 $project/Builds/AbProbe/build.log" }
& $env:NOVA_ADB devices
node Tools/AndroidProbe/test.mjs $project $env:NOVA_DEVICE $out $env:NOVA_ADB $env:NOVA_AAPT
if ($LASTEXITCODE) { throw "查看 $out 内的各阶段日志" }
~~~

构建工具只在新副本中导入 `Tools/AndroidProbe/Runtime` 与 `Editor`。它跳过原有 StreamingAssets 和临时测试场景，构建内容为 v1、v2 的同名 TextAsset 和两个同名 Android Bundle。每次构建都在 Node 进程内生成一次性签名身份，仅公钥进入测试 APK。模拟 HTTP 使用回环端口 28765。允许明文 HTTP 的设置仅在副本生效。禁止将该测试包用于发布。

运行器只安装 `com.nova.validation.abhttp`，如已有此包、输出目录已存在或反向端口已占用，会停止。结束时移除本次创建的映射和测试应用。复测同一 APK 时，保留配套 fixture 并更换输出目录。框架源码发生变化时应重新构建至新目录。

| 进程 | 必须成立的条件 |
|---|---|
| PREPARED_V1 | 下载并验证带签名的清单，校验 CRC32 与 SHA-256，用 AssetBundleProvider 读取 v1，释放后已加载包数归零 |
| PREPARED_V2 | 重启读回 v1。预取 V2 的 0–127 字节写入 .tmp，BundleUpdater 从 128 续传，服务端返回两次 206。切换为 v2 并移除旧版本 |
| PREPARED_FAILURE | 拒绝无效签名且不请求其 Bundle。内容损坏与 404 分别尝试 3 次，失败后仍能读回 v2 |
| PASS | 撤销端口映射并关停服务。重新启动后从磁盘加载并释放 v2。比较 V2 的活动指针、Catalog 和 Bundle 摘要。相机遮罩隐藏测试物体，停用组件后深度和可见性恢复 |

`result.json` 保存 APK 摘要、阶段及缓存摘要，`access.jsonl` 保存服务器请求顺序和 Range。各阶段 .log 记录 Player 事件，`PASS.log` 另含两次中心像素读回、质量档、分辨率和 60 帧采样。`frame.png` 与 `memory.txt` 供复核。

## 2026-12-24 本地结果

基于 `4b3a8d0` 和本轮工作区改动，MuMu Android 15、Vulkan、900×1600、质量档 1。四次独立启动通过。第二次构建的 APK SHA-256 为 `0ba63dd39c6b5f7deb416c25fd6530a66fb7ab605a8c2780fdde19fa165db891`。本机证据目录为 `Builds/Validation/Ordered/AB-154134`。60 帧平均间隔 33.61 ms，单次 PSS 为 239064 KB。场景只有测试相机和简单物体，模拟器数字仅供复现，无法推断实际游戏的真机表现。

另有一次 `NovaStartup.apk` 默认场景启动记录，`boot.complete` 显示资源模式 Null、bundles=0。该次只验证启动。以上均未使用正式签名身份、真实 CDN、HybridCLR 热更 DLL 或实体手机。预取片段验证续传路径，真实弱网中途断连、GPU 帧耗时、温度和长时间性能仍需实测。
