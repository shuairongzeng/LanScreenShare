using System.Configuration;
using System.Data;
using System.Windows;

namespace LanScreenShare;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : System.Windows.Application
{
    // 重写启动逻辑
    protected override void OnStartup(StartupEventArgs e)
    {
        // 1. 先配置路径 (最重要的一步！)
        SetupGStreamerPath();

        // 2. 再初始化 GStreamer
        try
        {
            Gst.Application.Init();
        }
        catch (Exception ex)
        {
            System.Windows.Forms.MessageBox.Show($"GStreamer 初始化失败: {ex.Message}\n请检查 gstreamer 文件夹是否完整。", "严重错误");
            Shutdown(); // 无法继续运行，直接退出
            return;
        }

        // 3. 最后才启动主窗口
        base.OnStartup(e);
    }

    // 把那个配置路径的函数放在这里
    private void SetupGStreamerPath()
    {
        // 获取当前 EXE 所在的目录
        string appDir = AppDomain.CurrentDomain.BaseDirectory;

        // 指向 gstreamer 文件夹
        string gstDir = System.IO.Path.Combine(appDir, "gstreamer");
        string binDir = System.IO.Path.Combine(gstDir, "bin");
        string pluginDir = System.IO.Path.Combine(gstDir, "lib", "gstreamer-1.0");

        // 检查文件夹是否存在，防止小白用户没复制对
        if (!System.IO.Directory.Exists(binDir))
        {
            // 如果是开发环境，可能不需要绿色版，直接跳过
            return;
        }

        // 1. 设置 PATH
        string currentPath = Environment.GetEnvironmentVariable("PATH");
        Environment.SetEnvironmentVariable("PATH", binDir + ";" + currentPath);

        // 2. 设置 GST_PLUGIN_PATH
        Environment.SetEnvironmentVariable("GST_PLUGIN_PATH", pluginDir);

        // 3. 设置缓存路径 (可选)
        string cacheDir = System.IO.Path.Combine(appDir, "cache");
        if (!System.IO.Directory.Exists(cacheDir)) System.IO.Directory.CreateDirectory(cacheDir);
        Environment.SetEnvironmentVariable("GST_REGISTRY", System.IO.Path.Combine(cacheDir, "registry.bin"));
    }
}

