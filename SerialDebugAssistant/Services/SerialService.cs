using System;
using System.IO.Ports;
using System.Threading.Tasks;
using System.Threading;
using SerialDebugAssistant.Models;

namespace SerialDebugAssistant.Services;

public class SerialService : ISerialService
{
    private SerialPort? _port;
    private bool _disposed;

    public bool IsOpen => Volatile.Read(ref _port)?.IsOpen ?? false;

    public event EventHandler<DataReceivedEventArgs>? DataReceived;
    public event EventHandler<SerialErrorEventArgs>? ErrorOccurred;
    public event EventHandler? ConnectionChanged;

    public string[] GetAvailablePorts() => SerialPort.GetPortNames();

    public Task<bool> OpenAsync(SerialPortConfig config)
    {
        if (IsOpen) throw new InvalidOperationException("串口已打开");
        _port = new SerialPort(
            config.PortName,
            config.BaudRate,
            config.Parity,
            config.DataBits,
            config.StopBits)
        {
            Handshake = config.Handshake,
            ReadTimeout = config.ReadTimeout,
            WriteTimeout = config.WriteTimeout,
            ReadBufferSize = 4096,
            WriteBufferSize = 4096
        };
        _port.DataReceived += OnDataReceived;
        _port.ErrorReceived += OnErrorReceived;

        try
        {
            _port.Open();
            ConnectionChanged?.Invoke(this, EventArgs.Empty);
            return Task.FromResult(true);
        }
        catch (Exception ex)
        {
            var failedPort = Interlocked.Exchange(ref _port, null);
            if (failedPort != null)
            {
                failedPort.DataReceived -= OnDataReceived;
                failedPort.ErrorReceived -= OnErrorReceived;
                failedPort.Dispose();
            }
            ErrorOccurred?.Invoke(this, new SerialErrorEventArgs { Message = ex.Message });
            return Task.FromResult(false);
        }
    }

    public async Task CloseAsync()
    {
        var port = Interlocked.Exchange(ref _port, null);
        if (port is null) return;
        port.DataReceived -= OnDataReceived;
        port.ErrorReceived -= OnErrorReceived;
        ConnectionChanged?.Invoke(this, EventArgs.Empty);
        try
        {
            await Task.Run(() => port.Dispose());
        }
        catch (Exception ex) when (ex is System.IO.IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            ErrorOccurred?.Invoke(this, new SerialErrorEventArgs { Message = $"串口已断开：{ex.Message}" });
        }
    }

    public async Task<int> SendAsync(byte[] data)
    {
        if (!IsOpen || _port is null) throw new InvalidOperationException("串口未打开");
        var port = _port;
        await Task.Run(() =>
        {
            port.Write(data, 0, data.Length);
            port.BaseStream.Flush();
        });
        return data.Length;
    }

    private void OnDataReceived(object sender, SerialDataReceivedEventArgs e)
    {
        var port = sender as SerialPort;
        if (port is null || !ReferenceEquals(port, _port)) return;
        if (e.EventType != SerialData.Chars) return;
        try
        {
            var bytesToRead = port.BytesToRead;
            if (bytesToRead <= 0) return;
            var buffer = new byte[bytesToRead];
            var count = port.BaseStream.Read(buffer, 0, bytesToRead);
            if (count <= 0) return;
            if (count != buffer.Length) Array.Resize(ref buffer, count);
            DataReceived?.Invoke(this, new DataReceivedEventArgs { Data = buffer });
        }
        catch (Exception ex) when (ex is System.IO.IOException or InvalidOperationException or UnauthorizedAccessException or ObjectDisposedException)
        {
            if (ReferenceEquals(port, _port))
            {
                ErrorOccurred?.Invoke(this, new SerialErrorEventArgs { Message = $"串口读取失败，设备可能已断开：{ex.Message}" });
                _ = CloseAsync();
            }
        }
    }

    private void OnErrorReceived(object sender, SerialErrorReceivedEventArgs e)
    {
        ErrorOccurred?.Invoke(this, new SerialErrorEventArgs { Message = $"串口错误: {e.EventType}" });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CloseAsync().GetAwaiter().GetResult();
    }
}
