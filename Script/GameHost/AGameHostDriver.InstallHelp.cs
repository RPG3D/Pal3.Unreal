using UnrealSharp.Engine;
using UnrealSharp.RuntimeWidgetLayout;
using UnrealSharp.UMG;

namespace GameHost;

public partial class AGameHostDriver
{
    private URuntimeJsonWidget? _installHelp;
    private string _installPrompt = "";
    private bool _helpForIos;

    private void OpenInstallHelp()
    {
        _installHelp = URuntimeJsonWidgetLibrary.CreateJsonWidgetFromFile(
            "Script/GameHost/Resources/InstallHelp.json", 160, true)
            ?? throw new InvalidOperationException("Cannot load InstallHelp.json.");
        // The launcher also polls pointer geometry in PIE. Hide it while the modal owns input.
        _launcher!.Visibility = ESlateVisibility.Collapsed;
        _installHelp.SetElementVisible("host_help_switch", CanSwitchHelpPlatform);
        ShowInstallPrompt(UGameplayStatics.PlatformName == "IOS");
    }

    private static bool CanSwitchHelpPlatform => UGameplayStatics.PlatformName is not ("IOS" or "Android");

    private void ShowInstallPrompt(bool ios)
    {
        _helpForIos = ios;
        string device = ios
            ? Localized("host.help.ios", """
                请将我电脑上的正版《仙剑》数据复制到 iPhone 或 iPad 的 SharpDemo。先确认游戏和设备，提示我解锁并信任电脑。
                用 Python 的 pymobiledevice3 按 UDID 连接，通过 HouseArrest（documents_only=True）写入 rpg3d.SharpDemo 的 /Documents/。
                """)
            : Localized("host.help.android", """
                请将我电脑上的正版《仙剑》数据复制到已装 SharpDemo 的 Android 设备。先确认游戏，指导我开启 USB 调试并授权。
                用 adb devices 确认设备，按序列号用 adb -s 传到 /sdcard/Download/ 下。
                """);
        string games = Localized("host.help.games", """
            搜索各 Steam 库的 steamapps/common，找不到再问我路径。
            仙三 PAL3、问情篇 PAL3A：只复制 basedata、scene、music、movie、snd 到各自同名游戏目录，检查 basedata/basedata.cpk。
            仙四：Chinese Paladin 4/gamedata 整目录复制为 PAL4/gamedata，检查 script.cpk 和 scenedata.cpk。
            """);
        string extra = ios
            ? Localized("host.help.ios.extra", """
                仙五 Chinese Paladin 5、前传 Chinese Paladin 5 Prequel：分别放入 Documents/PAL5、Documents/PAL5Q。复制 Config、Map、Model、Texture、Sound、Music、Movie（前传为 movie）、script、UI、Mouse、flash，检查 Config/Data/MapInfo.ini。
                复制完成后提醒我：打开 SharpDemo 启动器的「数据文件夹」，选择「文件 > 我的 iPad」里的共享文件夹（例如 Downloads），再点「导入 App 内数据」，把 Documents 中的数据移入共享文件夹。卸载应用前务必完成导入。
                """)
            : Localized("host.help.android.extra", """
                仙五 Chinese Paladin 5、前传 Chinese Paladin 5 Prequel：分别放入 PAL5、PAL5Q。复制 Config、Map、Model、Texture、Sound、Music、Movie、script、UI、Mouse、flash，检查 Config/Data/MapInfo.ini。
                """);
        string sync = Localized("host.help.sync", """
            保留路径和大小写，只补缺失或大小不同的文件。勿删除文件或覆盖存档。核对路径与大小，报告复制、跳过和失败数。无法代办时请给出本机可用的命令。
            """);
        _installPrompt = $"{device}\n\n{games}\n{extra}\n\n{sync}";
        if (!ios) _installPrompt += "\n" + Localized("host.help.permission",
            "提醒我首次启动游戏时授予 SharpDemo“所有文件访问”权限。");

        _installHelp!.SetElementText("host_help_text", _installPrompt);
        _installHelp.SetElementText("host_help_copy", Localized("host.help.copy", "复制"));
        if (CanSwitchHelpPlatform)
            _installHelp.SetElementText("host_help_switch", ios
                ? Localized("host.help.to_android", "切换到 Android")
                : Localized("host.help.to_ios", "切换到 iOS"));
    }

    private void HandleInstallHelp(string action)
    {
        switch (action)
        {
            case "host_help_copy":
                SystemLibrary.ClipboardCopy(_installPrompt);
                _installHelp!.SetElementText("host_help_copy", Localized("host.help.copied", "已复制"));
                break;
            case "host_help_switch" when CanSwitchHelpPlatform:
                ShowInstallPrompt(!_helpForIos);
                break;
            case "host_help_close":
                CloseInstallHelp();
                break;
        }
    }

    private void CloseInstallHelp()
    {
        if (_installHelp == null) return;
        URuntimeJsonWidgetLibrary.RemoveJsonWidget(_installHelp);
        _installHelp = null;
        _installPrompt = "";
        _launcher!.Visibility = ESlateVisibility.SelfHitTestInvisible;
    }
}
