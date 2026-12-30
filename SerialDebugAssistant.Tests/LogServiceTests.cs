using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using SerialDebugAssistant.Models;
using SerialDebugAssistant.Services;
using Xunit;

namespace SerialDebugAssistant.Tests;

public class LogServiceTests
{
    [Fact]
    public async Task ClearSession_ThenExport_ExcludesEarlierData()
    {
        var path = Path.Combine(Path.GetTempPath(), $"comm-terminal-test-{Guid.NewGuid():N}.log");
        try
        {
            var log = new LogService(new LogSettings());
            var before = log.AppendSessionAsync(DateTime.Now, DataDirection.Received, Encoding.UTF8.GetBytes("old data"), false);
            var clear = log.ClearSessionAsync();
            var after = log.AppendSessionAsync(DateTime.Now, DataDirection.Received, Encoding.UTF8.GetBytes("new data"), false);
            await Task.WhenAll(before, clear, after);
            await log.ExportSessionAsync(path);
            var result = await File.ReadAllTextAsync(path);
            Assert.DoesNotContain("old data", result);
            Assert.Contains("new data", result);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }
}
