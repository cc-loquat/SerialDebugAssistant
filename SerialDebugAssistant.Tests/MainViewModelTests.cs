using Moq;
using SerialDebugAssistant.Models;
using SerialDebugAssistant.Services;
using SerialDebugAssistant.ViewModels;
using System.Threading.Tasks;
using Xunit;

namespace SerialDebugAssistant.Tests;

public class MainViewModelTests
{
    private readonly Mock<ISerialService> _serialMock = new();

    [Theory]
    [InlineData("ABC")]
    [InlineData("GG")]
    public async Task SendCommand_InvalidHex_PreservesInputAndCanRetry(string input)
    {
        _serialMock.Setup(s => s.SendAsync(It.IsAny<byte[]>()))
            .ReturnsAsync((byte[] bytes) => bytes.Length);
        using var vm = new MainViewModel(_serialMock.Object, Mock.Of<IUpdateService>())
        {
            IsConnected = true, SendAsHex = true, SendText = input
        };
        await vm.SendCommand.ExecuteAsync(null);
        Assert.Equal(input, vm.SendText);
        Assert.Contains("HEX", vm.SendError);
        Assert.Equal(0, vm.TxByteCount);
        _serialMock.Verify(s => s.SendAsync(It.IsAny<byte[]>()), Times.Never);

        vm.SendText = "01 AB";
        await vm.SendCommand.ExecuteAsync(null);
        Assert.Equal(2, vm.TxByteCount);
        Assert.Empty(vm.SendError);
        Assert.Empty(vm.SendText);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SendCommand_WriteFailure_PreservesInputAndCanRetry(bool timeout)
    {
        _serialMock.Setup(s => s.SendAsync(It.IsAny<byte[]>()))
            .ThrowsAsync(timeout ? new System.TimeoutException() : new System.IO.IOException("设备断开"));
        using var vm = new MainViewModel(_serialMock.Object, Mock.Of<IUpdateService>())
        {
            IsConnected = true, SendText = "hello"
        };
        await vm.SendCommand.ExecuteAsync(null);
        Assert.Equal("hello", vm.SendText);
        Assert.NotEmpty(vm.SendError);
        Assert.Equal(0, vm.TxByteCount);

        _serialMock.Setup(s => s.SendAsync(It.IsAny<byte[]>()))
            .ReturnsAsync((byte[] bytes) => bytes.Length);
        await vm.SendCommand.ExecuteAsync(null);
        Assert.Equal(5, vm.TxByteCount);
        Assert.Empty(vm.SendError);
    }

    [Fact]
    public async Task SendAsync_RepeatedSendWhilePending_WritesOnlyOnce()
    {
        var pending = new TaskCompletionSource<int>();
        _serialMock.Setup(s => s.SendAsync(It.IsAny<byte[]>())).Returns(pending.Task);
        using var vm = new MainViewModel(_serialMock.Object, Mock.Of<IUpdateService>())
        {
            IsConnected = true, SendText = "hello"
        };
        var first = vm.SendAsync();
        await vm.SendAsync();
        vm.SendText = "next message";
        pending.SetResult(5);
        await first;
        _serialMock.Verify(s => s.SendAsync(It.IsAny<byte[]>()), Times.Once);
        Assert.Equal("next message", vm.SendText);
    }

    [Fact]
    public void InitialState_IsDisconnected()
    {
        var vm = new MainViewModel(_serialMock.Object, Mock.Of<IUpdateService>());
        Assert.False(vm.IsConnected);
        Assert.Equal("打开", vm.ConnectButtonText);
    }

    [Fact]
    public async Task ConnectCommand_WhenDisconnected_OpensPort()
    {
        _serialMock.Setup(s => s.OpenAsync(It.IsAny<SerialPortConfig>()))
                   .ReturnsAsync(true);
        var vm = new MainViewModel(_serialMock.Object, Mock.Of<IUpdateService>());
        vm.SelectedPort = "COM3";
        await vm.ConnectCommand.ExecuteAsync(null);
        _serialMock.Verify(s => s.OpenAsync(It.IsAny<SerialPortConfig>()), Times.Once);
        Assert.True(vm.IsConnected);
        Assert.Equal("关闭", vm.ConnectButtonText);
    }

    [Fact]
    public async Task ConnectCommand_OpenFails_StaysDisconnected()
    {
        _serialMock.Setup(s => s.OpenAsync(It.IsAny<SerialPortConfig>()))
                   .ReturnsAsync(false);
        var vm = new MainViewModel(_serialMock.Object, Mock.Of<IUpdateService>());
        vm.SelectedPort = "COM3";
        await vm.ConnectCommand.ExecuteAsync(null);
        Assert.False(vm.IsConnected);
    }

    [Fact]
    public void ClearReceivedCommand_ClearsReceivedText()
    {
        var vm = new MainViewModel(_serialMock.Object, Mock.Of<IUpdateService>());
        vm.ReceivedText = "hello";
        vm.ClearReceivedCommand.Execute(null);
        Assert.Equal(string.Empty, vm.ReceivedText);
    }

    [Fact]
    public async Task ConnectCommand_CloseThrows_StillAllowsReconnect()
    {
        _serialMock.Setup(s => s.CloseAsync()).ThrowsAsync(new System.IO.IOException("设备已拔出"));
        _serialMock.Setup(s => s.OpenAsync(It.IsAny<SerialPortConfig>())).ReturnsAsync(true);
        using var vm = new MainViewModel(_serialMock.Object, Mock.Of<IUpdateService>()) { IsConnected = true };
        await vm.ConnectAsync();
        Assert.False(vm.IsConnected);
        await vm.ConnectAsync();
        Assert.True(vm.IsConnected);
    }
}
