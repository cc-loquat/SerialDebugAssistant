using System;
using System.Collections.ObjectModel;
using System.IO.Ports;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using SerialDebugAssistant.Models;
using SerialDebugAssistant.Services;
using SerialDebugAssistant.Utils;
using SerialDebugAssistant.Views.Dialogs;

namespace SerialDebugAssistant.ViewModels;

public enum AppView { Serial, Pid, Ota }

public partial class MainViewModel : ViewModelBase, IDisposable
{
    private readonly ISerialService _serial;
    private readonly LogService _logService = new(new LogSettings { AutoSave = true });
    private readonly IUpdateService _updateService;
    private readonly ObservableCollection<string> _availablePorts = new();
    private readonly object _receiveLock = new();

    public event Action<string, string, string>? DataLineReceived; // (text, direction, timestamp)
    public event Action? ClearReceivedRequested;

    [ObservableProperty] private string _selectedPort = "COM1";
    [ObservableProperty] private int _baudRate = 115200;
    [ObservableProperty] private int _dataBits = 8;
    [ObservableProperty] private StopBits _stopBits = StopBits.One;
    [ObservableProperty] private Parity _parity = Parity.None;
    [ObservableProperty] private Handshake _handshake = Handshake.None;
    [ObservableProperty] private bool _isConnected;
    [ObservableProperty] private string _receivedText = string.Empty;
    [ObservableProperty] private string _sendText = string.Empty;
    [ObservableProperty] private bool _sendAsHex;
    [ObservableProperty] private bool _receiveAsHex;
    [ObservableProperty] private string _sendError = string.Empty;
    private bool _isSending;
    [ObservableProperty] private AppView _selectedView = AppView.Serial;
    [ObservableProperty] private string _selectedTheme = ThemeService.LoadTheme();

    partial void OnSelectedViewChanged(AppView value)
    {
        if (value == AppView.Pid)
        {
            PidViewModel.IsPausedState = false;
        }
    }

    partial void OnSelectedThemeChanged(string value)
    {
        try
        {
            ThemeService.Apply(value);
            StatusMessage = $"已应用主题：{value}";
        }
        catch (Exception ex)
        {
            StatusMessage = $"主题应用失败：{ex.Message}";
        }
    }

    public bool ReceiveAsAscii { get => !ReceiveAsHex; set => ReceiveAsHex = !value; }
    public bool SendAsAscii { get => !SendAsHex; set => SendAsHex = !value; }

    partial void OnReceiveAsHexChanged(bool value) => OnPropertyChanged(nameof(ReceiveAsAscii));
    partial void OnSendAsHexChanged(bool value) => OnPropertyChanged(nameof(SendAsAscii));

    [ObservableProperty] private long _rxByteCount;
    [ObservableProperty] private long _txByteCount;
    [ObservableProperty] private string _statusMessage = "就绪";
    [ObservableProperty] private bool _updateAvailable;
    [ObservableProperty] private string _updateVersion = string.Empty;
    private string _updateReleaseNotes = string.Empty;

    public string AppVersion => $"Comm Terminal v{System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.1"}";
    public PidViewModel PidViewModel { get; }
    public OtaViewModel OtaViewModel { get; }

    public ObservableCollection<string> AvailablePorts => _availablePorts;
    public IReadOnlyList<string> ThemeOptions { get; } = new[] { "深色", "浅色", "Lumin", "Mellow", "跟随系统" };

    public string ConnectButtonText => IsConnected ? "关闭" : "打开";

    public MainViewModel(ISerialService serial, IUpdateService? updateService = null)
    {
        _serial = serial;
        _updateService = updateService ?? new UpdateService();
        PidViewModel = new PidViewModel(serial);
        OtaViewModel = new OtaViewModel(serial);
        _serial.DataReceived += OnDataReceived;
        _serial.ErrorOccurred += OnErrorOccurred;
        _serial.ConnectionChanged += OnConnectionChanged;
        RefreshPorts();
        _ = CheckUpdatesOnStartupAsync();
    }

    [RelayCommand]
    public void RefreshPorts()
    {
        _availablePorts.Clear();
        foreach (var p in _serial.GetAvailablePorts())
            _availablePorts.Add(p);
        if (_availablePorts.Count > 0 && string.IsNullOrEmpty(SelectedPort))
            SelectedPort = _availablePorts[0];
    }

    [RelayCommand]
    public async Task ConnectAsync()
    {
        if (IsConnected)
        {
            try { await _serial.CloseAsync(); }
            catch (Exception ex) { IsConnected = false; StatusMessage = $"关闭串口时出错：{ex.Message}"; }
        }
        else
        {
            if (!SerialPortConfig.IsValidBaudRate(BaudRate) ||
                !SerialPortConfig.IsValidDataBits(DataBits))
            {
                StatusMessage = "参数非法";
                return;
            }
            var cfg = new SerialPortConfig
            {
                PortName = SelectedPort,
                BaudRate = BaudRate,
                DataBits = DataBits,
                StopBits = StopBits,
                Parity = Parity,
                Handshake = Handshake
            };
            var ok = await _serial.OpenAsync(cfg);
            IsConnected = ok;
            if (!ok) StatusMessage = "打开失败";
        }
    }

    [RelayCommand]
    public async Task SendAsync()
    {
        if (_isSending) return;
        SendError = string.Empty;
        if (!IsConnected)
        {
            SendError = "请先打开串口，再发送数据。";
            StatusMessage = SendError;
            return;
        }
        _isSending = true;
        var input = SendText;
        try
        {
            var data = SendAsHex
                ? HexConverter.HexStringToBytes(input)
                : HexConverter.AsciiToBytes(input);
            if (data.Length == 0)
            {
                SendError = "请输入要发送的内容。";
                StatusMessage = SendError;
                return;
            }
            var sent = await _serial.SendAsync(data);
            if (sent != data.Length)
                throw new System.IO.IOException($"仅发送了 {sent}/{data.Length} 字节，请检查设备后重试。");
            TxByteCount += sent;
            var hex = HexConverter.BytesToHexString(data);
            lock (_receiveLock)
            {
                ReceivedText += $"[TX] {hex}\n";
                DataLineReceived?.Invoke(hex, "TX", DateTime.Now.ToString("HH:mm:ss.fff"));
                _ = _logService.AppendSessionAsync(DateTime.Now, DataDirection.Sent, data, true);
            }
            if (SendText == input) SendText = string.Empty;
            StatusMessage = $"已发送 {sent} 字节";
        }
        catch (FormatException)
        {
            SendError = "HEX 格式错误：每个字节需要两位十六进制字符（0–9、A–F），例如 01 AB FF。";
            StatusMessage = SendError;
        }
        catch (TimeoutException)
        {
            SendError = "发送超时，部分数据可能已发送。请检查设备连接和流控设置，再决定是否重试。";
            StatusMessage = SendError;
        }
        catch (Exception ex)
        {
            SendError = $"发送失败：{ex.Message} 请检查串口连接；输入内容已保留。";
            StatusMessage = SendError;
        }
        finally
        {
            _isSending = false;
        }
    }

    [RelayCommand]
    public void ClearReceived()
    {
        lock (_receiveLock)
        {
            ReceivedText = string.Empty;
            ClearReceivedRequested?.Invoke();
            _ = _logService.ClearSessionAsync();
        }
    }

    [RelayCommand]
    public async Task SaveLogAsync()
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "日志文件 (*.log)|*.log|文本文件 (*.txt)|*.txt",
            FileName = $"serial-log-{DateTime.Now:yyyyMMdd-HHmmss}.log",
            AddExtension = true
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            await _logService.ExportSessionAsync(dialog.FileName);
            StatusMessage = $"日志已保存：{dialog.FileName}";
        }
        catch (Exception ex) { StatusMessage = $"保存日志失败：{ex.Message}"; }
    }

    [RelayCommand]
    public void SwitchToSerial() => SelectedView = AppView.Serial;

    [RelayCommand]
    public void SwitchToPid() => SelectedView = AppView.Pid;

    [RelayCommand]
    public void SwitchToOta() => SelectedView = AppView.Ota;

    private async Task CheckUpdatesOnStartupAsync()
    {
        try
        {
            var info = await _updateService.CheckForUpdatesAsync();
            if (info != null)
            {
                UpdateAvailable = true;
                UpdateVersion = info.Version;
                _updateReleaseNotes = info.ReleaseNotes;
                StatusMessage = $"发现新版本: {info.Version}";

                // 在 UI 线程弹窗
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(async () =>
                {
                    var dialog = new UpdateDialog(info.Version, info.ReleaseNotes)
                    {
                        Owner = System.Windows.Application.Current.MainWindow
                    };
                    dialog.ShowDialog();
                    if (dialog.ShouldUpdate)
                    {
                        await _updateService.DownloadAndInstallUpdateAsync();
                    }
                });
            }
        }
        catch
        {
            // Silently fail — update check is best-effort
        }
    }

    [RelayCommand]
    public async Task ApplyUpdateAsync()
    {
        await _updateService.DownloadAndInstallUpdateAsync();
    }

    private void OnDataReceived(object? sender, DataReceivedEventArgs e)
    {
        string text;
        var ts = e.Timestamp;
        lock (_receiveLock)
        {
            RxByteCount += e.Data.Length;
            var asHex = ReceiveAsHex;
            text = asHex ? HexConverter.BytesToHexString(e.Data) : HexConverter.BytesToAscii(e.Data);
            DataLineReceived?.Invoke(text, "RX", ts.ToString("HH:mm:ss.fff"));
            _ = _logService.AppendSessionAsync(ts, DataDirection.Received, e.Data, asHex);
        }
        if (SelectedView == AppView.Pid)
            PidViewModel.OnDataReceived(text, ts.ToString("HH:mm:ss.fff"));
        _ = _logService.AppendAsync(new ReceivedData
        {
            Timestamp = ts,
            Direction = DataDirection.Received,
            RawBytes = e.Data,
            DisplayText = text
        });
    }

    private void OnErrorOccurred(object? sender, SerialErrorEventArgs e)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.CheckAccess())
            dispatcher.BeginInvoke(() => StatusMessage = e.Message);
        else StatusMessage = e.Message;
    }

    private void OnConnectionChanged(object? sender, EventArgs e)
    {
        void UpdateState()
        {
            IsConnected = _serial.IsOpen;
            OnPropertyChanged(nameof(ConnectButtonText));
            StatusMessage = IsConnected ? $"已连接 {SelectedPort}" : "已断开";
        }
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.CheckAccess()) dispatcher.BeginInvoke(UpdateState);
        else UpdateState();
    }

    partial void OnIsConnectedChanged(bool value) => OnPropertyChanged(nameof(ConnectButtonText));

    public void Dispose()
    {
        OtaViewModel.Dispose();
        _serial?.Dispose();
        GC.SuppressFinalize(this);
    }
}
