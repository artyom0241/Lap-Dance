using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace LapDance
{
    internal sealed class LiveShare : IDisposable
    {
        internal const int DefaultPort = 48173;
        private const int MaxClients = 4;
        private readonly TcpListener listener;
        private readonly List<UnicastIPAddressInformation> interfaces;
        private readonly HashSet<TcpClient> clients = new HashSet<TcpClient>();
        private volatile bool disposed;
        private volatile byte[] packet;
        private int viewers;

        internal readonly string Code;
        internal readonly int Port;
        internal bool Running { get { return !disposed; } }
        internal int Viewers { get { return Volatile.Read(ref viewers); } }

        internal LiveShare(int port, string initialPacket)
        {
            interfaces = ReadInterfaces();
            Code = PairingCode();
            Publish(initialPacket);
            listener = new TcpListener(IPAddress.Any, port);
            listener.ExclusiveAddressUse = true;
            listener.Start(MaxClients);
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            Task.Run((Func<Task>)Accept);
        }

        internal string[] Endpoints()
        {
            var addresses = new List<string>();
            foreach (UnicastIPAddressInformation info in interfaces)
                addresses.Add(info.Address + ":" + Port);
            return addresses.ToArray();
        }

        internal void Publish(string line) { packet = Encoding.ASCII.GetBytes(line); }

        private async Task Accept()
        {
            try
            {
                while (!disposed)
                {
                    TcpClient client = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                    lock (clients)
                    {
                        if (disposed || clients.Count >= MaxClients || !IsLocal(((IPEndPoint)client.Client.RemoteEndPoint).Address))
                        {
                            client.Close();
                            continue;
                        }
                        clients.Add(client);
                    }
                    ThreadPool.QueueUserWorkItem(delegate { Serve(client); });
                }
            }
            catch (ObjectDisposedException) { }
            catch (SocketException) { Dispose(); }
        }

        private void Serve(TcpClient client)
        {
            bool paired = false;
            try
            {
                client.NoDelay = true;
                client.SendTimeout = 2000;
                client.ReceiveTimeout = 1500;
                using (NetworkStream stream = client.GetStream())
                {
                    if (ReadHello(stream) != "LL1 " + Code)
                    {
                        if (!disposed)
                        {
                            Thread.Sleep(400);
                            Write(stream, "ERR\n");
                        }
                        return;
                    }
                    Write(stream, "OK\n");
                    Interlocked.Increment(ref viewers);
                    paired = true;
                    while (!disposed)
                    {
                        byte[] data = packet;
                        stream.Write(data, 0, data.Length);
                        Thread.Sleep(40);
                    }
                }
            }
            catch (IOException) { }
            catch (SocketException) { }
            catch (ObjectDisposedException) { }
            finally
            {
                if (paired) Interlocked.Decrement(ref viewers);
                lock (clients) clients.Remove(client);
                client.Close();
            }
        }

        private static string ReadHello(Stream stream)
        {
            var deadline = Stopwatch.StartNew();
            var line = new StringBuilder(12);
            while (line.Length < 12 && deadline.ElapsedMilliseconds < 3000)
            {
                int value = stream.ReadByte();
                if (value == '\n') return line.ToString();
                if (value < 32 || value > 126) return null;
                line.Append((char)value);
            }
            return null;
        }

        private static void Write(Stream stream, string line)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(line);
            stream.Write(bytes, 0, bytes.Length);
        }

        private bool IsLocal(IPAddress peer)
        {
            if (IPAddress.IsLoopback(peer)) return true;
            byte[] remote = peer.GetAddressBytes();
            foreach (UnicastIPAddressInformation adapter in interfaces)
            {
                byte[] local = adapter.Address.GetAddressBytes(), mask = adapter.IPv4Mask.GetAddressBytes();
                bool matches = true;
                for (int i = 0; i < 4; i++) matches &= (remote[i] & mask[i]) == (local[i] & mask[i]);
                if (matches) return true;
            }
            return false;
        }

        private static List<UnicastIPAddressInformation> ReadInterfaces()
        {
            var result = new List<UnicastIPAddressInformation>();
            var secondary = new List<UnicastIPAddressInformation>();
            foreach (NetworkInterface item in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (item.OperationalStatus != OperationalStatus.Up || item.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                    item.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                IPInterfaceProperties properties = item.GetIPProperties();
                bool hasGateway = false;
                foreach (GatewayIPAddressInformation gateway in properties.GatewayAddresses)
                    if (gateway.Address.AddressFamily == AddressFamily.InterNetwork && !gateway.Address.Equals(IPAddress.Any))
                        hasGateway = true;
                foreach (UnicastIPAddressInformation info in properties.UnicastAddresses)
                    if (info.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(info.Address) &&
                        info.IPv4Mask != null && !info.IPv4Mask.Equals(IPAddress.Any))
                        (hasGateway ? result : secondary).Add(info);
            }
            result.AddRange(secondary);
            return result;
        }

        private static string PairingCode()
        {
            var bytes = new byte[4];
            using (RandomNumberGenerator random = RandomNumberGenerator.Create()) random.GetBytes(bytes);
            return (BitConverter.ToUInt32(bytes, 0) % 1000000).ToString("D6", CultureInfo.InvariantCulture);
        }

        public void Dispose()
        {
            lock (clients)
            {
                if (disposed) return;
                disposed = true;
                listener.Stop();
                foreach (TcpClient client in clients) client.Close();
            }
        }
    }
}
