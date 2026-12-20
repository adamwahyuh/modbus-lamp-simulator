using System.Net;
using System.Net.Sockets;

namespace ModbusLampSimulator;

/// <summary>
/// Minimal Modbus TCP server (slave) that mimics an 8-channel relay module.
/// Supports FC01 Read Coils, FC05 Write Single Coil, FC15 Write Multiple Coils.
/// </summary>
public sealed class ModbusTcpServer
{
    public const int RelayCount = 8;

    readonly bool[] _coils = new bool[RelayCount];
    readonly object _lock = new();
    readonly HashSet<TcpClient> _clients = [];
    TcpListener? _listener;
    CancellationTokenSource? _cts;

    public byte UnitId { get; set; } = 1;
    public bool IsRunning => _listener != null;

    // Fault simulation
    public int ResponseDelayMs { get; set; }
    public bool Hang { get; set; }

    public event Action<string>? Log;
    public event Action? CoilsChanged;

    public bool GetCoil(int address)
    {
        lock (_lock) return _coils[address];
    }

    public void ResetRelays()
    {
        lock (_lock) Array.Clear(_coils);
        CoilsChanged?.Invoke();
    }

    public void Start(IPAddress host, int port)
    {
        var listener = new TcpListener(host, port);
        listener.Start();
        _listener = listener;
        _cts = new CancellationTokenSource();
        _ = AcceptLoopAsync(listener, _cts.Token);
    }

    public void Stop()
    {
        _cts?.Cancel();
        _listener?.Stop();
        _listener = null;
        DisconnectAll();
    }

    public int DisconnectAll()
    {
        TcpClient[] clients;
        lock (_clients) clients = [.. _clients];
        foreach (var client in clients)
            client.Close();
        return clients.Length;
    }

    async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(ct);
                _ = HandleClientAsync(client, ct);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException) { }
    }

    async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        var remote = client.Client.RemoteEndPoint;
        lock (_clients) _clients.Add(client);
        Log?.Invoke($"Client connected: {remote}");
        try
        {
            var stream = client.GetStream();
            var header = new byte[7]; // MBAP: transaction(2) protocol(2) length(2) unit(1)
            while (!ct.IsCancellationRequested)
            {
                await stream.ReadExactlyAsync(header, ct);
                int length = (header[4] << 8) | header[5];
                if (length < 2 || length > 254)
                    break;
                var pdu = new byte[length - 1];
                await stream.ReadExactlyAsync(pdu, ct);

                byte unit = header[6];
                if (unit != UnitId)
                {
                    Log?.Invoke($"Request to Unit ID {unit} ignored (simulator = {UnitId})");
                    continue;
                }
                if (Hang)
                {
                    Log?.Invoke($"Hang mode: request FC{pdu[0]:D2} not answered");
                    continue;
                }

                var response = Process(pdu);
                if ((response[0] & 0x80) != 0)
                    Log?.Invoke($"Error reply FC{pdu[0]:D2}: code {response[1]:D2}");
                if (ResponseDelayMs > 0)
                    await Task.Delay(ResponseDelayMs, ct);

                var frame = new byte[7 + response.Length];
                header.AsSpan(0, 4).CopyTo(frame);
                frame[4] = (byte)((response.Length + 1) >> 8);
                frame[5] = (byte)(response.Length + 1);
                frame[6] = unit;
                response.CopyTo(frame, 7);
                await stream.WriteAsync(frame, ct);
            }
        }
        catch (Exception e) when (e is EndOfStreamException or IOException or OperationCanceledException or ObjectDisposedException or InvalidOperationException) { }
        finally
        {
            lock (_clients) _clients.Remove(client);
            client.Dispose();
        }
        Log?.Invoke($"Client disconnected: {remote}");
    }

    byte[] Process(byte[] pdu)
    {
        byte fc = pdu[0];
        switch (fc)
        {
            case 0x01 when pdu.Length == 5: // Read Coils
            {
                int start = U16(pdu, 1), count = U16(pdu, 3);
                if (count < 1 || count > 2000) return Error(fc, 0x03);
                if (start + count > RelayCount) return Error(fc, 0x02);
                int byteCount = (count + 7) / 8;
                var res = new byte[2 + byteCount];
                res[0] = fc;
                res[1] = (byte)byteCount;
                lock (_lock)
                    for (int i = 0; i < count; i++)
                        if (_coils[start + i]) res[2 + i / 8] |= (byte)(1 << (i % 8));
                Log?.Invoke(count == 1 ? $"Read coil {start}" : $"Read coils {start}-{start + count - 1}");
                return res;
            }
            case 0x05 when pdu.Length == 5: // Write Single Coil
            {
                int address = U16(pdu, 1), value = U16(pdu, 3);
                if (value != 0xFF00 && value != 0x0000) return Error(fc, 0x03);
                if (address >= RelayCount) return Error(fc, 0x02);
                lock (_lock) _coils[address] = value == 0xFF00;
                Log?.Invoke($"Write coil {address} (R{address + 1}) = {(value == 0xFF00 ? "ON" : "OFF")}");
                CoilsChanged?.Invoke();
                return pdu; // FC05 response = echo of the request
            }
            case 0x0F when pdu.Length >= 6: // Write Multiple Coils
            {
                int start = U16(pdu, 1), count = U16(pdu, 3), byteCount = pdu[5];
                if (count < 1 || count > 1968 || byteCount != (count + 7) / 8 || pdu.Length != 6 + byteCount)
                    return Error(fc, 0x03);
                if (start + count > RelayCount) return Error(fc, 0x02);
                lock (_lock)
                    for (int i = 0; i < count; i++)
                        _coils[start + i] = (pdu[6 + i / 8] & (1 << (i % 8))) != 0;
                Log?.Invoke($"Write {count} coils starting at address {start}");
                CoilsChanged?.Invoke();
                return pdu[..5];
            }
            default:
                return Error(fc, 0x01); // Illegal Function
        }
    }

    static int U16(byte[] b, int i) => (b[i] << 8) | b[i + 1];

    static byte[] Error(byte fc, byte code) => [(byte)(fc | 0x80), code];
}
