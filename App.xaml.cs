using System.Windows;
using System.IO;

namespace LanScreenShare;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : System.Windows.Application
{
    // GStreamer 是否已成功初始化
    public static bool IsGStreamerInitialized { get; private set; } = false;

    // 重写启动逻辑
    protected override void OnStartup(StartupEventArgs e)
    {
        // 1. 先设置 GStreamer 路径（必须在 Gst.Application.Init() 之前）
        SetupGStreamerPath();

        // 2. 初始化 GStreamer
        if (!TryInitializeGStreamer(out string? initError))
        {
            ShowGStreamerError(initError ?? "未知错误");
            Shutdown();
            return;
        }

        IsGStreamerInitialized = true;

        // 3. 启动主窗口
        base.OnStartup(e);
    }

    /// <summary>
    /// 设置 GStreamer 环境变量（适配 GstSharpBundle 的目录结构）
    /// </summary>
    private void SetupGStreamerPath()
    {
        string appDir = AppDomain.CurrentDomain.BaseDirectory;
        
        // GstSharpBundle 的目录结构: gstreamer/win-x64/bin/ 和 gstreamer/win-x64/lib/gstreamer-1.0/
        string gstBinDir = Path.Combine(appDir, "gstreamer", "win-x64", "bin");
        string gstPluginDir = Path.Combine(appDir, "gstreamer", "win-x64", "lib", "gstreamer-1.0");

        // 如果 GstSharpBundle 目录存在，设置环境变量
        if (Directory.Exists(gstBinDir))
        {
            // 将 GStreamer bin 目录添加到 PATH
            string? currentPath = Environment.GetEnvironmentVariable("PATH");
            Environment.SetEnvironmentVariable("PATH", gstBinDir + ";" + currentPath);

            // 设置插件路径
            if (Directory.Exists(gstPluginDir))
            {
                Environment.SetEnvironmentVariable("GST_PLUGIN_PATH", gstPluginDir);
            }

            // 设置缓存目录
            string cacheDir = Path.Combine(appDir, "cache");
            if (!Directory.Exists(cacheDir))
            {
                Directory.CreateDirectory(cacheDir);
            }
            Environment.SetEnvironmentVariable("GST_REGISTRY", Path.Combine(cacheDir, "registry.bin"));
        }
    }

    /// <summary>
    /// 尝试初始化 GStreamer
    /// </summary>
    private bool TryInitializeGStreamer(out string? errorMessage)
    {
        try
        {
            Gst.Application.Init();
            errorMessage = null;
            return true;
        }
        catch (DllNotFoundException ex)
        {
            errorMessage = $"找不到 GStreamer DLL: {ex.Message}\n\n请确保 gstreamer 文件夹完整";
            return false;
        }
        catch (TypeInitializationException ex)
        {
            errorMessage = $"GStreamer 类型初始化失败: {ex.InnerException?.Message ?? ex.Message}";
            return false;
        }
        catch (Exception ex)
        {
            errorMessage = $"GStreamer 初始化失败: {ex.Message}";
            return false;
        }
    }

    /// <summary>
    /// 显示 GStreamer 错误对话框
    /// </summary>
    private void ShowGStreamerError(string message)
    {
        System.Windows.MessageBox.Show(
            message,
            "GStreamer 初始化失败",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
    }
}



