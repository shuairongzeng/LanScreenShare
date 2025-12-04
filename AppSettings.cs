using System;
using System.IO;

namespace LanScreenShare
{
    public class AppSettings
    {
        public string TargetIp { get; set; } = "192.168.1.100";
        public string Port { get; set; } = "5000";
        public bool IsSenderMode { get; set; } = true;
        public int Bitrate { get; set; } = 8000; // kbps
        public int FramerateIndex { get; set; } = 1; // 0=30, 1=50, 2=60

        private static readonly string SettingsFilePath = Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory, "settings.ini");

        public static AppSettings Load()
        {
            var settings = new AppSettings();
            try
            {
                if (File.Exists(SettingsFilePath))
                {
                    foreach (var line in File.ReadAllLines(SettingsFilePath))
                    {
                        var parts = line.Split('=');
                        if (parts.Length == 2)
                        {
                            var key = parts[0].Trim();
                            var value = parts[1].Trim();
                            switch (key)
                            {
                                case "TargetIp": settings.TargetIp = value; break;
                                case "Port": settings.Port = value; break;
                                case "IsSenderMode": settings.IsSenderMode = value.ToLower() == "true"; break;
                                case "Bitrate": int.TryParse(value, out int br); settings.Bitrate = br > 0 ? br : 8000; break;
                                case "FramerateIndex": int.TryParse(value, out int fr); settings.FramerateIndex = fr; break;
                            }
                        }
                    }
                }
            }
            catch { }
            return settings;
        }

        public void Save()
        {
            try
            {
                var lines = new[]
                {
                    $"TargetIp={TargetIp}",
                    $"Port={Port}",
                    $"IsSenderMode={IsSenderMode}",
                    $"Bitrate={Bitrate}",
                    $"FramerateIndex={FramerateIndex}"
                };
                File.WriteAllLines(SettingsFilePath, lines);
            }
            catch { }
        }
    }
}
