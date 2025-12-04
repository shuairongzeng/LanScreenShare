using System;
using System.Windows;
using System.Windows.Controls;
using Gst;
using Gst.Video;
using MessageBox = System.Windows.MessageBox;

namespace LanScreenShare
{
    public partial class MainWindow : Window
    {
        private Pipeline? _pipeline;
        private System.Windows.Forms.Panel _videoPanel;
        private bool _isSender = true;

        public MainWindow()
        {
            try
            {
                System.IO.File.WriteAllText("debug.log", "MainWindow Constructor Started.\n");
                
                InitializeComponent();
                System.IO.File.AppendAllText("debug.log", "InitializeComponent Success.\n");

                // Initialize GStreamer
                System.IO.File.AppendAllText("debug.log", "Init GStreamer...\n");
                string p = Environment.GetEnvironmentVariable("PATH") ?? "";
                System.IO.File.AppendAllText("debug.log", $"PATH: {p}\n");
                
                Gst.Application.Init();
                
                System.IO.File.AppendAllText("debug.log", "GStreamer initialized.\n");
            }
            catch (Exception ex)
            {
                string msg = $"Error: {ex.Message}\nStack: {ex.StackTrace}\n";
                try { System.IO.File.AppendAllText("debug.log", msg); } catch { }
                MessageBox.Show($"Failed to initialize: {ex.Message}\nSee debug.log for details.", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }

            // Initialize Video Panel
            _videoPanel = new System.Windows.Forms.Panel();
            _videoPanel.BackColor = System.Drawing.Color.Black;
            _videoPanel.Dock = System.Windows.Forms.DockStyle.Fill;
            WfHost.Child = _videoPanel;

            UpdateUIState();
        }

        private void Mode_Checked(object sender, RoutedEventArgs e)
        {
            if (RadioSender == null || TxtIp == null) return;

            if (RadioSender.IsChecked == true)
            {
                _isSender = true;
                TxtIp.IsEnabled = true;
            }
            else
            {
                _isSender = false;
                TxtIp.IsEnabled = false;
            }
        }

        private void BtnStart_Click(object sender, RoutedEventArgs e)
        {
            string ip = TxtIp.Text.Trim();
            string port = TxtPort.Text.Trim();
            
            if (_isSender && string.IsNullOrEmpty(ip))
            {
                MessageBox.Show("Please enter a target IP address.");
                return;
            }

            try
            {
                string pipelineStr;
                if (_isSender)
                {
                    // Sender Pipeline
                    // Check OS for capture method
                    bool isWin10OrLater = Environment.OSVersion.Version.Major >= 10;
                    string captureSrc = isWin10OrLater ? "dxgiscreencapsrc" : "gdiscreencapsrc";

                    // User requested pipeline:
                    // src ! videoconvert ! x264enc ! rtph264pay ! udpsink
                    pipelineStr = $@"
                        {captureSrc} ! 
                        videoconvert ! video/x-raw,format=I420 ! 
                        x264enc tune=zerolatency bitrate=4000 speed-preset=ultrafast key-int-max=30 ! 
                        rtph264pay config-interval=1 ! 
                        udpsink host={ip} port={port} sync=false";
                }
                else
                {
                    // Receiver Pipeline
                    // udpsrc ! rtph264depay ! avdec_h264 ! videoconvert ! autovideosink
                    pipelineStr = $@"
                        udpsrc port={port} caps=""application/x-rtp, media=(string)video, clock-rate=(int)90000, encoding-name=(string)H264"" ! 
                        rtph264depay ! 
                        avdec_h264 ! 
                        videoconvert ! 
                        autovideosink name=video_sink sync=false";
                }

                TxtStatus.Text = $"Starting pipeline: {pipelineStr.Replace("\n", " ").Replace("\r", "")}";
                
                _pipeline = (Pipeline)Parse.Launch(pipelineStr);

                if (!_isSender)
                {
                    // Handle 'prepare-window-handle' message synchronously
                    // This is the robust way to handle window embedding for autovideosink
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
                            catch (Exception ex)
                            {
                                try { System.IO.File.AppendAllText("debug.log", $"Overlay Error: {ex}\n"); } catch {}
                            }
                        }
                    };
                }

                var ret = _pipeline.SetState(State.Playing);
                if (ret == StateChangeReturn.Failure)
                {
                    MessageBox.Show("Failed to set pipeline to playing state.");
                    return;
                }

                BtnStart.IsEnabled = false;
                BtnStop.IsEnabled = true;
                RadioSender.IsEnabled = false;
                RadioReceiver.IsEnabled = false;
                TxtIp.IsEnabled = false;
                TxtPort.IsEnabled = false;
                TxtStatus.Text = "Running...";
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error starting pipeline: {ex.Message}");
                TxtStatus.Text = "Error";
            }
        }

        private void BtnStop_Click(object sender, RoutedEventArgs e)
        {
            if (_pipeline != null)
            {
                _pipeline.SetState(State.Null);
                _pipeline.Dispose();
                _pipeline = null;
            }

            BtnStart.IsEnabled = true;
            BtnStop.IsEnabled = false;
            RadioSender.IsEnabled = true;
            RadioReceiver.IsEnabled = true;
            TxtStatus.Text = "Stopped";
            UpdateUIState();
        }

        private void UpdateUIState()
        {
            if (RadioSender.IsChecked == true)
            {
                TxtIp.IsEnabled = true;
            }
            else
            {
                TxtIp.IsEnabled = false;
            }
        }

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (_pipeline != null)
            {
                _pipeline.SetState(State.Null);
                _pipeline.Dispose();
            }
        }
    }
}