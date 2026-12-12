using System;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using AgenLink.Terminal;

namespace AgenLink.Chat
{
    /// <summary>Socket to the chat helper. Reads on a background thread; callbacks arrive on the main thread, in order.</summary>
    internal sealed class ChatClient
    {
        public Action<string> OnEvent;
        public Action OnDisconnected;

        private TcpClient _tcp;
        private NetworkStream _stream;
        private volatile bool _running;
        public bool Connected => _running;

        public bool Connect(int port, string token, out string error)
        {
            error = null;
            try
            {
                _tcp = new TcpClient();
                _tcp.Connect("127.0.0.1", port);
                _stream = _tcp.GetStream();
                _running = true;
                Write(TerminalProtocol.AUTH, token);
                NetworkStream stream = _stream;
                new Thread(() => ReadLoop(stream)) { IsBackground = true, Name = "AgenLink.Chat" }.Start();
                return true;
            }
            catch (Exception e) { error = e.Message; Disconnect(); return false; }
        }

        public void Send(string json) { if (_running) Write(TerminalProtocol.CHAT_CMD, json); }

        public void Disconnect()
        {
            _running = false;
            try { _stream?.Close(); } catch { /* already closed */ }
            try { _tcp?.Close(); } catch { /* already closed */ }
            _stream = null; _tcp = null;
        }

        private void Write(byte type, string text)
        {
            try { byte[] f = TerminalProtocol.Encode(type, Encoding.UTF8.GetBytes(text)); _stream.Write(f, 0, f.Length); }
            catch { /* the read loop reports the disconnect */ }
        }

        private void ReadLoop(NetworkStream stream)
        {
            var buf = new byte[32 * 1024];
            var dec = new TerminalProtocol.Decoder();
            try
            {
                while (_running)
                {
                    int n = stream.Read(buf, 0, buf.Length);
                    if (n <= 0) break;
                    foreach (TerminalProtocol.Frame f in dec.Push(buf, n))
                    {
                        if (f.Type != TerminalProtocol.CHAT_EVT) continue;
                        string json = Encoding.UTF8.GetString(f.Payload);
                        MainThreadDispatcher.RunAsync(() => { if (_running) OnEvent?.Invoke(json); });
                    }
                }
            }
            catch { /* socket closed */ }
            if (!_running) return; // we closed it ourselves
            _running = false;
            MainThreadDispatcher.RunAsync(() => OnDisconnected?.Invoke());
        }
    }
}
