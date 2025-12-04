using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace LanScreenShare
{
    public class DiscoveredDevice
    {
        public string Ip { get; set; } = "";
        public string Name { get; set; } = "";
        public DateTime LastSeen { get; set; }
        public bool IsOnline => (DateTime.Now - LastSeen).TotalSeconds < 10;
    }

    public class NetworkService : IDisposable
    {
        private const int DISCOVERY_PORT = 5001;
        private const int HEARTBEAT_PORT = 5002;
        private const string DISCOVERY_MESSAGE = "LANSCREEN_DISCOVER";
        private const string DISCOVERY_RESPONSE = "LANSCREEN_HERE";
        private const string HEARTBEAT_MESSAGE = "LANSCREEN_PING";
        private const string HEARTBEAT_RESPONSE = "LANSCREEN_PONG";

        private UdpClient? _discoveryListener;
        private UdpClient? _heartbeatListener;
        private CancellationTokenSource? _cts;
        private readonly Dictionary<string, DiscoveredDevice> _devices = new Dictionary<string, DiscoveredDevice>();
        private string _localName;
        private bool _isReceiver = false;

        public event Action<List<DiscoveredDevice>>? DevicesUpdated;
        public event Action<bool>? ConnectionStatusChanged;
        public event Action? ConnectionLost;

        public NetworkService()
        {
            _localName = Environment.MachineName;
        }

        public void StartAsReceiver()
        {
            _isReceiver = true;
            _cts = new CancellationTokenSource();
            
            // Listen for discovery broadcasts and respond
            Task.Run(() => ListenForDiscoveryRequests(_cts.Token));
            
            // Listen for heartbeat pings
            Task.Run(() => ListenForHeartbeat(_cts.Token));
        }

        public void StartAsSender()
        {
            _isReceiver = false;
            _cts = new CancellationTokenSource();
            
            // Periodically broadcast discovery requests
            Task.Run(() => BroadcastDiscovery(_cts.Token));
        }

        private async Task ListenForDiscoveryRequests(CancellationToken token)
        {
            try
            {
                _discoveryListener = new UdpClient();
                _discoveryListener.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                _discoveryListener.Client.Bind(new IPEndPoint(IPAddress.Any, DISCOVERY_PORT));

                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        var result = await _discoveryListener.ReceiveAsync();
                        string message = Encoding.UTF8.GetString(result.Buffer);
                        
                        if (message == DISCOVERY_MESSAGE)
                        {
                            // Respond with our info
                            string response = $"{DISCOVERY_RESPONSE}|{_localName}";
                            byte[] data = Encoding.UTF8.GetBytes(response);
                            await _discoveryListener.SendAsync(data, data.Length, result.RemoteEndPoint);
                        }
                    }
                    catch (SocketException) { }
                }
            }
            catch (Exception) { }
        }

        private async Task ListenForHeartbeat(CancellationToken token)
        {
            try
            {
                _heartbeatListener = new UdpClient();
                _heartbeatListener.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                _heartbeatListener.Client.Bind(new IPEndPoint(IPAddress.Any, HEARTBEAT_PORT));

                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        var result = await _heartbeatListener.ReceiveAsync();
                        string message = Encoding.UTF8.GetString(result.Buffer);
                        
                        if (message == HEARTBEAT_MESSAGE)
                        {
                            byte[] response = Encoding.UTF8.GetBytes(HEARTBEAT_RESPONSE);
                            await _heartbeatListener.SendAsync(response, response.Length, result.RemoteEndPoint);
                        }
                    }
                    catch (SocketException) { }
                }
            }
            catch (Exception) { }
        }

        private async Task BroadcastDiscovery(CancellationToken token)
        {
            using var client = new UdpClient();
            client.EnableBroadcast = true;
            
            while (!token.IsCancellationRequested)
            {
                try
                {
                    // Send broadcast
                    byte[] data = Encoding.UTF8.GetBytes(DISCOVERY_MESSAGE);
                    await client.SendAsync(data, data.Length, new IPEndPoint(IPAddress.Broadcast, DISCOVERY_PORT));
                    
                    // Wait for responses (with timeout)
                    client.Client.ReceiveTimeout = 1000;
                    
                    try
                    {
                        for (int i = 0; i < 10; i++) // Collect up to 10 responses
                        {
                            IPEndPoint? remoteEP = null;
                            byte[] response = client.Receive(ref remoteEP);
                            string message = Encoding.UTF8.GetString(response);
                            
                            if (message.StartsWith(DISCOVERY_RESPONSE) && remoteEP != null)
                            {
                                string[] parts = message.Split('|');
                                string name = parts.Length > 1 ? parts[1] : "Unknown";
                                string ip = remoteEP.Address.ToString();
                                
                                lock (_devices)
                                {
                                    _devices[ip] = new DiscoveredDevice
                                    {
                                        Ip = ip,
                                        Name = name,
                                        LastSeen = DateTime.Now
                                    };
                                }
                            }
                        }
                    }
                    catch (SocketException) { } // Timeout is expected
                    
                    // Notify UI
                    lock (_devices)
                    {
                        // Remove stale devices
                        var staleKeys = new List<string>();
                        foreach (var kvp in _devices)
                        {
                            if (!kvp.Value.IsOnline)
                                staleKeys.Add(kvp.Key);
                        }
                        foreach (var key in staleKeys)
                            _devices.Remove(key);
                        
                        DevicesUpdated?.Invoke(new List<DiscoveredDevice>(_devices.Values));
                    }
                }
                catch (Exception) { }
                
                await Task.Delay(3000, token); // Scan every 3 seconds
            }
        }

        public async Task<bool> SendHeartbeat(string targetIp)
        {
            try
            {
                using var client = new UdpClient();
                client.Client.ReceiveTimeout = 2000;
                
                byte[] data = Encoding.UTF8.GetBytes(HEARTBEAT_MESSAGE);
                await client.SendAsync(data, data.Length, new IPEndPoint(IPAddress.Parse(targetIp), HEARTBEAT_PORT));
                
                IPEndPoint? remoteEP = null;
                byte[] response = client.Receive(ref remoteEP);
                string message = Encoding.UTF8.GetString(response);
                
                bool isOnline = message == HEARTBEAT_RESPONSE;
                ConnectionStatusChanged?.Invoke(isOnline);
                return isOnline;
            }
            catch
            {
                ConnectionStatusChanged?.Invoke(false);
                ConnectionLost?.Invoke();
                return false;
            }
        }

        public void Stop()
        {
            _cts?.Cancel();
            _discoveryListener?.Close();
            _heartbeatListener?.Close();
            _discoveryListener = null;
            _heartbeatListener = null;
        }

        public void Dispose()
        {
            Stop();
            _cts?.Dispose();
        }
    }
}
