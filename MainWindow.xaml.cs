using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Gst;
using Gst.Video;
using MessageBox = System.Windows.MessageBox;

namespace LanScreenShare
{
    public partial class MainWindow : Window
    {
        private Pipeline? _pipeline;
        private System.Windows.Forms.Panel _videoPanel;
        private System.Windows.Forms.NotifyIcon? _notifyIcon;
        private bool _isSender = true;
        private AppSettings _settings;
        private DispatcherTimer? _statsTimer;
        private DispatcherTimer? _heartbeatTimer;
        private System.DateTime _startTime;
        private bool _isFullscreen = false;
        private WindowState _previousWindowState;
        private WindowStyle _previousWindowStyle;
        private bool _useHardwareEncoder = false;
        private NetworkService? _networkService;
        private int _reconnectAttempts = 0;
        private const int MAX_RECONNECT_ATTEMPTS = 5;
        private bool _isReconnecting = false;
        private string _currentTargetIp = "";

        public MainWindow()
        {
            try
            {
                InitializeComponent();

                // Load settings
                _settings = AppSettings.Load();
                LoadSettingsToUI();

                // Detect hardware encoder
                DetectHardwareEncoder();

                // Setup notify icon for system tray
                SetupNotifyIcon();

                // Setup network service
                SetupNetworkService();

                // Setup bitrate slider event
                SliderBitrate.ValueChanged += SliderBitrate_ValueChanged;
                UpdateBitrateLabel();
            }
            catch (Exception ex)
            {
                string msg = $"初始化错误: {ex.Message}";
                try { System.IO.File.AppendAllText("debug.log", msg + "\n" + ex.StackTrace); } catch { }
                MessageBox.Show(msg, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }

            // Initialize Video Panel
            _videoPanel = new System.Windows.Forms.Panel();
            _videoPanel.BackColor = System.Drawing.Color.Black;
            _videoPanel.Dock = System.Windows.Forms.DockStyle.Fill;
            _videoPanel.DoubleClick += VideoPanel_DoubleClick;
            WfHost.Child = _videoPanel;

            UpdateUIState();
        }

        private void SetupNetworkService()
        {
            _networkService = new NetworkService();
            _networkService.DevicesUpdated += OnDevicesUpdated;
            _networkService.ConnectionLost += OnConnectionLost;
            _networkService.ConnectionStatusChanged += OnConnectionStatusChanged;
        }

        private void OnDevicesUpdated(List<DiscoveredDevice> devices)
        {
            Dispatcher.Invoke(() =>
            {
                CmbDevices.ItemsSource = devices;
                if (devices.Count > 0)
                {
                    TxtDeviceCount.Text = $"🟢 发现 {devices.Count} 台设备";
                    TxtDeviceCount.Foreground = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#4caf50"));
                }
                else
                {
                    TxtDeviceCount.Text = "🔍 搜索中...";
                    TxtDeviceCount.Foreground = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#ff9800"));
                }
            });
        }

        private void OnConnectionLost()
        {
            Dispatcher.Invoke(() =>
            {
                if (_pipeline != null && !_isReconnecting)
                {
                    TxtStatus.Text = "⚠️ 连接丢失，正在重连...";
                    UpdateConnectionStatus(false);
                    TryReconnect();
                }
            });
        }

        private void OnConnectionStatusChanged(bool isOnline)
        {
            Dispatcher.Invoke(() =>
            {
                UpdateConnectionStatus(isOnline);
            });
        }

        private void UpdateConnectionStatus(bool isOnline)
        {
            ConnectionIndicator.Visibility = Visibility.Visible;
            if (isOnline)
            {
                StatusDot.Fill = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#4caf50"));
                TxtConnectionStatus.Text = "已连接";
                _reconnectAttempts = 0;
            }
            else
            {
                StatusDot.Fill = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#f44336"));
                TxtConnectionStatus.Text = "连接断开";
            }
        }

        private void CmbDevices_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (CmbDevices.SelectedItem is DiscoveredDevice device)
            {
                TxtIp.Text = device.Ip;
            }
        }

        private async void TryReconnect()
        {
            if (_isReconnecting || _reconnectAttempts >= MAX_RECONNECT_ATTEMPTS)
            {
                if (_reconnectAttempts >= MAX_RECONNECT_ATTEMPTS)
                {
                    TxtStatus.Text = "❌ 重连失败，已达到最大尝试次数";
                    StopPipeline();
                }
                return;
            }

            _isReconnecting = true;
            _reconnectAttempts++;
            TxtStatus.Text = $"🔄 正在重连... ({_reconnectAttempts}/{MAX_RECONNECT_ATTEMPTS})";

            // Wait a bit before reconnecting
            await System.Threading.Tasks.Task.Delay(2000);

            try
            {
                // Stop current pipeline
                if (_pipeline != null)
                {
                    _pipeline.SetState(State.Null);
                    _pipeline.Dispose();
                    _pipeline = null;
                }

                // Restart pipeline
                RestartPipeline();
                
                _isReconnecting = false;
            }
            catch (Exception ex)
            {
                _isReconnecting = false;
                TxtStatus.Text = $"重连失败: {ex.Message}";
                TryReconnect(); // Try again
            }
        }

        private void RestartPipeline()
        {
            string ip = _currentTargetIp;
            string port = TxtPort.Text.Trim();
            int bitrate = (int)SliderBitrate.Value;
            int framerate = GetSelectedFramerate();

            string pipelineStr;
            if (_isSender)
            {
                bool isWin10OrLater = Environment.OSVersion.Version.Major >= 10;
                string captureSrc = isWin10OrLater ? "d3d11screencapturesrc" : "gdiscreencapsrc";
                string encoderStr = _useHardwareEncoder 
                    ? $"d3d11h264enc bitrate={bitrate}"
                    : $"x264enc tune=zerolatency bitrate={bitrate} speed-preset=ultrafast key-int-max={framerate}";

                pipelineStr = $@"
                    {captureSrc} ! 
                    videorate ! video/x-raw,framerate={framerate}/1 !
                    videoconvert ! video/x-raw,format=I420 ! 
                    {encoderStr} ! 
                    rtph264pay config-interval=1 ! 
                    udpsink host={ip} port={port} sync=false";
            }
            else
            {
                pipelineStr = $@"
                    udpsrc port={port} caps=""application/x-rtp, media=(string)video, clock-rate=(int)90000, encoding-name=(string)H264"" ! 
                    rtph264depay ! 
                    avdec_h264 ! 
                    videoconvert ! 
                    autovideosink name=video_sink sync=false";
            }

            _pipeline = (Pipeline)Parse.Launch(pipelineStr);

            if (!_isSender)
            {
                var bus = _pipeline.Bus;
                bus.EnableSyncMessageEmission();
                bus.SyncMessage += (o, args) =>
                {
                    var msg = args.Message;
                    if (Gst.Video.Global.IsVideoOverlayPrepareWindowHandleMessage(msg))
                    {
                        try 
                        {
                            var src = msg.Src as Element;
                            if (src != null)
                            {
                                var overlay = new VideoOverlayAdapter(src.Handle);
                                overlay.WindowHandle = _videoPanel.Handle;
                            }
                        }
                        catch { }
                    }
                };
            }

            var ret = _pipeline.SetState(State.Playing);
            if (ret != StateChangeReturn.Failure)
            {
                TxtStatus.Text = _isSender ? "✅ 重连成功，正在共享屏幕..." : "✅ 重连成功，正在接收画面...";
                UpdateConnectionStatus(true);
            }
        }

        private void StartHeartbeatTimer()
        {
            _heartbeatTimer = new DispatcherTimer();
            _heartbeatTimer.Interval = TimeSpan.FromSeconds(3);
            _heartbeatTimer.Tick += async (s, e) =>
            {
                if (_isSender && !string.IsNullOrEmpty(_currentTargetIp) && _networkService != null)
                {
                    bool isOnline = await _networkService.SendHeartbeat(_currentTargetIp);
                    // Connection status is handled by the event
                }
            };
            _heartbeatTimer.Start();
        }

        private void DetectHardwareEncoder()
        {
            try
            {
                bool isWin10 = Environment.OSVersion.Version.Major >= 10;
                
                if (isWin10)
                {
                    _useHardwareEncoder = true;
                    TxtEncoder.Text = "🚀 硬件编码 (D3D11)";
                }
                else
                {
                    _useHardwareEncoder = false;
                    TxtEncoder.Text = "💻 软件编码 (x264)";
                }
            }
            catch
            {
                _useHardwareEncoder = false;
                TxtEncoder.Text = "💻 软件编码 (x264)";
            }
        }

        private void SetupNotifyIcon()
        {
            _notifyIcon = new System.Windows.Forms.NotifyIcon();
            _notifyIcon.Icon = System.Drawing.SystemIcons.Application;
            _notifyIcon.Text = "局域网屏幕共享";
            _notifyIcon.DoubleClick += (s, e) => RestoreFromTray();
            
            var menu = new System.Windows.Forms.ContextMenuStrip();
            menu.Items.Add("显示窗口", null, (s, e) => RestoreFromTray());
            menu.Items.Add("退出", null, (s, e) => { _notifyIcon.Visible = false; System.Windows.Application.Current.Shutdown(); });
            _notifyIcon.ContextMenuStrip = menu;
        }

        private void RestoreFromTray()
        {
            Show();
            WindowState = WindowState.Normal;
            _notifyIcon!.Visible = false;
        }

        private void LoadSettingsToUI()
        {
            TxtIp.Text = _settings.TargetIp;
            TxtPort.Text = _settings.Port;
            SliderBitrate.Value = _settings.Bitrate;
            CmbFramerate.SelectedIndex = _settings.FramerateIndex;
            
            if (_settings.IsSenderMode)
            {
                RadioSender.IsChecked = true;
                _isSender = true;
            }
            else
            {
                RadioReceiver.IsChecked = true;
                _isSender = false;
            }
        }

        private void SaveSettings()
        {
            _settings.TargetIp = TxtIp.Text.Trim();
            _settings.Port = TxtPort.Text.Trim();
            _settings.IsSenderMode = _isSender;
            _settings.Bitrate = (int)SliderBitrate.Value;
            _settings.FramerateIndex = CmbFramerate.SelectedIndex;
            _settings.Save();
        }

        private void SliderBitrate_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            UpdateBitrateLabel();
        }

        private void UpdateBitrateLabel()
        {
            if (TxtBitrate != null)
            {
                int kbps = (int)SliderBitrate.Value;
                TxtBitrate.Text = kbps >= 1000 ? $"{kbps / 1000} Mbps" : $"{kbps} Kbps";
            }
        }

        private int GetSelectedFramerate()
        {
            switch (CmbFramerate.SelectedIndex)
            {
                case 0: return 30;
                case 2: return 60;
                default: return 50;
            }
        }

        private void Mode_Checked(object sender, RoutedEventArgs e)
        {
            if (RadioSender == null || TxtIp == null) return;

            _isSender = RadioSender.IsChecked == true;
            UpdateUIState();

            // Toggle network service mode
            _networkService?.Stop();
            if (_isSender)
            {
                _networkService?.StartAsSender();
            }
            else
            {
                _networkService?.StartAsReceiver();
            }
        }

        private void UpdateUIState()
        {
            if (RadioSender == null) return;

            bool isSender = RadioSender.IsChecked == true;
            TxtIp.IsEnabled = isSender;
            CmbDevices.Visibility = isSender ? Visibility.Visible : Visibility.Collapsed;
            TxtDeviceCount.Visibility = isSender ? Visibility.Visible : Visibility.Collapsed;
            QualityPanel.Visibility = isSender ? Visibility.Visible : Visibility.Collapsed;
            BtnFullscreen.Visibility = isSender ? Visibility.Collapsed : Visibility.Visible;
        }

        private void BtnCopyIp_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string localIp = GetLocalIPAddress();
                System.Windows.Clipboard.SetText(localIp);
                TxtStatus.Text = $"已复制本机IP: {localIp}";
            }
            catch (Exception ex)
            {
                MessageBox.Show($"获取IP失败: {ex.Message}");
            }
        }

        private string GetLocalIPAddress()
        {
            var host = Dns.GetHostEntry(Dns.GetHostName());
            var ip = host.AddressList.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
            return ip?.ToString() ?? "127.0.0.1";
        }

        private void BtnStart_Click(object sender, RoutedEventArgs e)
        {
            string ip = TxtIp.Text.Trim();
            string port = TxtPort.Text.Trim();
            int bitrate = (int)SliderBitrate.Value;
            int framerate = GetSelectedFramerate();
            
            if (_isSender && string.IsNullOrEmpty(ip))
            {
                MessageBox.Show("请输入目标IP地址。", "提示");
                return;
            }

            _currentTargetIp = ip;
            _reconnectAttempts = 0;

            try
            {
                string pipelineStr;
                if (_isSender)
                {
                    bool isWin10OrLater = Environment.OSVersion.Version.Major >= 10;
                    string captureSrc = isWin10OrLater ? "d3d11screencapturesrc" : "gdiscreencapsrc";

                    string encoderStr;
                    if (_useHardwareEncoder)
                    {
                        encoderStr = $"d3d11h264enc bitrate={bitrate}";
                    }
                    else
                    {
                        encoderStr = $"x264enc tune=zerolatency bitrate={bitrate} speed-preset=ultrafast key-int-max={framerate}";
                    }

                    pipelineStr = $@"
                        {captureSrc} ! 
                        videorate ! video/x-raw,framerate={framerate}/1 !
                        videoconvert ! video/x-raw,format=I420 ! 
                        {encoderStr} ! 
                        rtph264pay config-interval=1 ! 
                        udpsink host={ip} port={port} sync=false";
                }
                else
                {
                    pipelineStr = $@"
                        udpsrc port={port} caps=""application/x-rtp, media=(string)video, clock-rate=(int)90000, encoding-name=(string)H264"" ! 
                        rtph264depay ! 
                        avdec_h264 ! 
                        videoconvert ! 
                        autovideosink name=video_sink sync=false";
                }

                TxtStatus.Text = "正在启动管道...";
                
                try
                {
                    _pipeline = (Pipeline)Parse.Launch(pipelineStr);
                }
                catch (Exception parseEx)
                {
                    if (_useHardwareEncoder && parseEx.Message.Contains("d3d11h264enc"))
                    {
                        _useHardwareEncoder = false;
                        TxtEncoder.Text = "💻 软件编码 (x264)";
                        
                        string fallbackPipeline = $@"
                            {(Environment.OSVersion.Version.Major >= 10 ? "d3d11screencapturesrc" : "gdiscreencapsrc")} ! 
                            videorate ! video/x-raw,framerate={framerate}/1 !
                            videoconvert ! video/x-raw,format=I420 ! 
                            x264enc tune=zerolatency bitrate={bitrate} speed-preset=ultrafast key-int-max={framerate} ! 
                            rtph264pay config-interval=1 ! 
                            udpsink host={ip} port={port} sync=false";
                        
                        _pipeline = (Pipeline)Parse.Launch(fallbackPipeline);
                    }
                    else
                    {
                        throw;
                    }
                }

                if (!_isSender)
                {
                    var bus = _pipeline.Bus;
                    bus.EnableSyncMessageEmission();
                    bus.SyncMessage += (o, args) =>
                    {
                        var msg = args.Message;
                        if (Gst.Video.Global.IsVideoOverlayPrepareWindowHandleMessage(msg))
                        {
                            try 
                            {
                                var src = msg.Src as Element;
                                if (src != null)
                                {
                                    var overlay = new VideoOverlayAdapter(src.Handle);
                                    overlay.WindowHandle = _videoPanel.Handle;
                                }
                            }
                            catch { }
                        }
                    };
                }

                var ret = _pipeline.SetState(State.Playing);
                if (ret == StateChangeReturn.Failure)
                {
                    MessageBox.Show("启动管道失败。", "错误");
                    return;
                }

                // Success! Save settings
                SaveSettings();
                _startTime = System.DateTime.Now;

                // Start timers
                StartStatsTimer();
                if (_isSender)
                {
                    StartHeartbeatTimer();
                }

                // Update UI
                ConnectionIndicator.Visibility = Visibility.Visible;
                UpdateConnectionStatus(true);

                BtnStart.IsEnabled = false;
                BtnStop.IsEnabled = true;
                RadioSender.IsEnabled = false;
                RadioReceiver.IsEnabled = false;
                TxtIp.IsEnabled = false;
                TxtPort.IsEnabled = false;
                CmbDevices.IsEnabled = false;
                SliderBitrate.IsEnabled = false;
                CmbFramerate.IsEnabled = false;
                TxtStatus.Text = _isSender ? "正在共享屏幕..." : "正在接收画面...";
            }
            catch (Exception ex)
            {
                MessageBox.Show($"启动错误: {ex.Message}", "错误");
                TxtStatus.Text = "错误";
            }
        }

        private void StartStatsTimer()
        {
            _statsTimer = new DispatcherTimer();
            _statsTimer.Interval = TimeSpan.FromSeconds(1);
            _statsTimer.Tick += (s, e) =>
            {
                var elapsed = System.DateTime.Now - _startTime;
                string timeStr = elapsed.ToString(@"hh\:mm\:ss");
                
                if (_isSender)
                {
                    int bitrate = (int)SliderBitrate.Value;
                    int fps = GetSelectedFramerate();
                    TxtStats.Text = $"⏱ {timeStr}  |  📊 {bitrate / 1000}Mbps @ {fps}FPS";
                }
                else
                {
                    TxtStats.Text = $"⏱ {timeStr}  |  📥 接收中";
                }
            };
            _statsTimer.Start();
        }

        private void BtnStop_Click(object sender, RoutedEventArgs e)
        {
            StopPipeline();
        }

        private void StopPipeline()
        {
            _statsTimer?.Stop();
            _statsTimer = null;
            _heartbeatTimer?.Stop();
            _heartbeatTimer = null;

            if (_pipeline != null)
            {
                _pipeline.SetState(State.Null);
                _pipeline.Dispose();
                _pipeline = null;
            }

            ConnectionIndicator.Visibility = Visibility.Collapsed;
            _reconnectAttempts = 0;
            _isReconnecting = false;

            BtnStart.IsEnabled = true;
            BtnStop.IsEnabled = false;
            RadioSender.IsEnabled = true;
            RadioReceiver.IsEnabled = true;
            CmbDevices.IsEnabled = true;
            SliderBitrate.IsEnabled = true;
            CmbFramerate.IsEnabled = true;
            TxtStatus.Text = "已停止";
            TxtStats.Text = "";
            UpdateUIState();
        }

        private void BtnFullscreen_Click(object sender, RoutedEventArgs e)
        {
            ToggleFullscreen();
        }

        private void ToggleFullscreen()
        {
            if (!_isFullscreen)
            {
                _previousWindowState = WindowState;
                _previousWindowStyle = WindowStyle;
                
                WindowStyle = WindowStyle.None;
                WindowState = WindowState.Maximized;
                ControlPanel.Visibility = Visibility.Collapsed;
                _isFullscreen = true;
            }
            else
            {
                WindowStyle = _previousWindowStyle;
                WindowState = _previousWindowState;
                ControlPanel.Visibility = Visibility.Visible;
                _isFullscreen = false;
            }
        }

        private void VideoPanel_DoubleClick(object? sender, EventArgs e)
        {
            if (!_isSender)
            {
                ToggleFullscreen();
            }
        }

        private void Window_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            // Already handled by VideoPanel
        }

        private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == Key.Escape && _isFullscreen)
            {
                ToggleFullscreen();
            }
            else if (e.Key == Key.F11)
            {
                if (!_isSender)
                {
                    ToggleFullscreen();
                }
            }
        }

        private void BtnMinimize_Click(object sender, RoutedEventArgs e)
        {
            Hide();
            _notifyIcon!.Visible = true;
            _notifyIcon.ShowBalloonTip(2000, "局域网屏幕共享", "程序已最小化到系统托盘", System.Windows.Forms.ToolTipIcon.Info);
        }

        private void Window_StateChanged(object sender, EventArgs e)
        {
            // Optional: auto-minimize to tray when minimized (disabled by default)
        }

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            StopPipeline();
            _networkService?.Stop();
            _networkService?.Dispose();
            
            if (_notifyIcon != null)
            {
                _notifyIcon.Visible = false;
                _notifyIcon.Dispose();
            }
        }
    }
}