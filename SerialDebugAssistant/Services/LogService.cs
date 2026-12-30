using System;
using System.IO;
using System.Threading.Tasks;
using System.Text;
using SerialDebugAssistant.Models;
using SerialDebugAssistant.Utils;

namespace SerialDebugAssistant.Services;

public class LogService
{
    private readonly LogSettings _settings;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _sessionPath = Path.Combine(Path.GetTempPath(), $"CommTerminal-{Guid.NewGuid():N}.log");

    public LogService(LogSettings settings)
    {
        _settings = settings;
        Directory.CreateDirectory(settings.LogDirectory);
    }

    public async Task AppendAsync(ReceivedData data)
    {
        if (!_settings.AutoSave) return;
        var path = _settings.GetDailyLogFile(data.Timestamp);
        var line = _settings.IncludeTimestamp
            ? $"[{data.Timestamp:HH:mm:ss.fff}] {GetDisplayText(data)}{Environment.NewLine}"
            : $"{GetDisplayText(data)}{Environment.NewLine}";
        await AppendLineAsync(path, line);
    }

    public async Task AppendSessionAsync(DateTime timestamp, DataDirection direction, byte[] bytes, bool asHex)
    {
        var text = asHex ? HexConverter.BytesToHexString(bytes) : HexConverter.BytesToAscii(bytes);
        var line = $"[{timestamp:yyyy-MM-dd HH:mm:ss.fff}] [{(direction == DataDirection.Received ? "RX" : "TX")}] {text}{Environment.NewLine}";
        await AppendLineAsync(_sessionPath, line);
    }

    public async Task ExportSessionAsync(string destinationPath)
    {
        await _gate.WaitAsync();
        try
        {
            if (!File.Exists(_sessionPath)) await File.WriteAllTextAsync(_sessionPath, "", Encoding.UTF8);
            File.Copy(_sessionPath, destinationPath, true);
        }
        finally { _gate.Release(); }
    }

    public async Task ClearSessionAsync()
    {
        await _gate.WaitAsync();
        try { await File.WriteAllTextAsync(_sessionPath, "", Encoding.UTF8); }
        finally { _gate.Release(); }
    }

    private async Task AppendLineAsync(string path, string line)
    {
        await _gate.WaitAsync();
        try { await File.AppendAllTextAsync(path, line, Encoding.UTF8); }
        finally { _gate.Release(); }
    }

    private string GetDisplayText(ReceivedData data)
    {
        return _settings.UseHexFormat
            ? HexConverter.BytesToHexString(data.RawBytes)
            : HexConverter.BytesToAscii(data.RawBytes);
    }
}
