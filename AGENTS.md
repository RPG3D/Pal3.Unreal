# SharpDemo 工作约定

本仓库主要开发和验证 UnrealSharp 移动版，关注 Android、iOS 的运行时、绑定、互操作、热重载、托管程序集发布和真机性能。五款仙剑提供回归场景。Gameplay 主要在 DotNetPal 开发，通用修复优先回到上游。

## 工程边界

- 与 DotNetPal 保持相同目录和工程名。根解决方案为 `DotNetPal.sln`，UE 工程为 `View/Unreal/PalUnreal.uproject`，原生模块为 `PalUnreal`，托管入口为 `ManagedPalUnreal`。
- `ModelController/` 保持纯 .NET。共享渲染和 UI 放在 `View/Shared/`，UE 适配放在 `View/Unreal/`。保持相对项目引用。插件子模块位于 `View/Unreal/Plugins/UnrealSharp`，版本由本仓库单独管理。
- 同步排除 Godot、Unity 前端和古剑三专属目录、资源及工具。仅允许同步 `Docs/images/` 下用于 README 预览的古剑三原图和缩略图。允许共享代码保留相关分支或名称。发布目录、程序集装载顺序、Cook 和测试只包含五款仙剑。原版数据、密钥、签名材料、抓帧、设备日志和本地运行库均不得入库。

## 更新 gameplay

从仓库根运行。脚本默认查找相邻的 DotNetPal 工作区，可用 `--source` 指定路径。

```powershell
python Tools/sync-dotnetpal.py
python Tools/sync-dotnetpal.py --apply
python Tools/sync-dotnetpal.py --check
```

先审阅预览，特别关注删除、插件接口和移动端配置。脚本只管理 [清单](Tools/dotnetpal-files.txt) 内的导入文件及新进入范围的上游文件。保留本地移动端工具和插件。上游改到本地已修改文件时，先整合差异再重试。同步脚本和 [UE 兼容补丁](Tools/ue-compat.patch) 由本仓库维护。随同步结果一起保存更新后的清单和[同步历史](Tools/dotnetpal-sync-history.txt)。禁止整目录镜像删除。

## 验证

- 运行 `dotnet build DotNetPal.sln`、`dotnet run --project View/Cli/DotNetPal.Cli -- validate` 和 `./Tools/verify-boundaries.ps1`。
- 改动 UE 时，用本项目的 UHT 生成绑定，构建 `PalUnrealEditor` 后运行 `dotnet run --project View/Unreal/Tools/ManagedModules/Tests`。移动端发布按 [Android 构建说明](Docs/ANDROID_BUILD.md) 和 [托管程序集说明](Docs/MANAGED_GAME_MODULES.md) 核对目标平台与 Editor 的输出。
- 只在用户要求时提交或推送。

## Optional interop regression

The mobile plugin revision in this checkout predates the indexed marshalling helper. For an UnrealSharp branch containing that helper, use the following command and set the property to the source file under test.

    dotnet run --project View/Unreal/Tools/InteropTests -p:MarshallingSource=PATH_TO_MARSHALLING_COLLECTION_CS

The two editor-only projects under View/Unreal/Script/PluginRegression cover the currently pinned plugin's ordinary project discovery and hot reload.
