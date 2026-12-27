using System.Net;
using System.Net.Sockets;

namespace VRCRouter;

/// <summary>
/// Receives UDP packets and sends each one, unchanged, to every target. Runs on its own thread,
/// because face tracking can produce a lot of traffic. Targets can be replaced while running.
/// </summary>
public sealed class Forwarder : IDisposable
{
    public sealed class Target
    {
        public Target(string name, IPEndPoint endpoint) { Name = name; EndPoint = endpoint; }
        public string Name { get; }
        public IPEndPoint EndPoint { get; }
        internal long Sent;
        public long PacketsSent => Interlocked.Read(ref Sent);
        public string? LastError { get; internal set; }
    }

    private readonly Socket _receive;
    private readonly Socket _sendV4 = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
    private readonly Socket? _sendV6 = Socket.OSSupportsIPv6 ? new(AddressFamily.InterNetworkV6, SocketType.Dgram, ProtocolType.Udp) : null;
    private readonly Thread _thread;
    private volatile Target[] _targets = [];
    private volatile bool _stopped;
    private long _received;
    private long _lastTicks;

    /// <summary>Raised on the receive thread.</summary>
    public event Action<string>? Error;

    public long PacketsReceived => Interlocked.Read(ref _received);
    public DateTimeOffset? LastReceived =>
        Interlocked.Read(ref _lastTicks) is var t and > 0 ? new DateTimeOffset(t, TimeSpan.Zero) : null;
    public IReadOnlyList<Target> Targets => _targets;

    /// <summary>Throws SocketException if the address cannot be listened on.</summary>
    public Forwarder(IPEndPoint listen)
    {
        _receive = new Socket(listen.AddressFamily, SocketType.Dgram, ProtocolType.Udp) { ReceiveBufferSize = 1 << 20 };
        try { _receive.Bind(listen); }
        catch { Dispose(); throw; }
        _thread = new Thread(Run) { IsBackground = true, Name = "OSC router" };
    }

    public void Start(IEnumerable<Target> targets)
    {
        SetTargets(targets);
        _thread.Start();
    }

    public void SetTargets(IEnumerable<Target> targets) => _targets = targets.ToArray();

    private void Run()
    {
        var buffer = new byte[65535];
        EndPoint any = new IPEndPoint(_receive.AddressFamily == AddressFamily.InterNetwork ? IPAddress.Any : IPAddress.IPv6Any, 0);
        while (!_stopped)
        {
            int length;
            try
            {
                var from = any;
                length = _receive.ReceiveFrom(buffer, ref from);
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException)
            {
                if (_stopped) return;
                Error?.Invoke("Receiving failed: " + e.Message);
                Thread.Sleep(500);
                continue;
            }

            Interlocked.Increment(ref _received);
            Interlocked.Exchange(ref _lastTicks, DateTimeOffset.UtcNow.UtcTicks);

            foreach (var target in _targets)
            {
                try
                {
                    var socket = target.EndPoint.AddressFamily == AddressFamily.InterNetwork ? _sendV4 : _sendV6;
                    socket?.SendTo(buffer, 0, length, SocketFlags.None, target.EndPoint);
                    Interlocked.Increment(ref target.Sent);
                    target.LastError = null;
                }
                catch (Exception e) when (e is SocketException or ObjectDisposedException)
                {
                    if (_stopped) return;
                    // One bad target must not stop the others, and is reported once, not for every packet.
                    if (target.LastError == null) Error?.Invoke($"Could not send to {target.Name}: {e.Message}");
                    target.LastError = e.Message;
                }
            }
        }
    }

    public void Dispose()
    {
        _stopped = true;
        _receive.Dispose();
        if (_thread is { IsAlive: true }) _thread.Join(1000);
        _sendV4.Dispose();
        _sendV6?.Dispose();
    }
}
