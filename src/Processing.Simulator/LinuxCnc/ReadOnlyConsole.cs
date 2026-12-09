using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using Processing.Devices.LinuxCnc;

namespace Processing.Simulator.LinuxCnc;

internal static class ReadOnlyConsole
{
    private static readonly JsonSerializerOptions ReportFormat = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        WriteIndented = true
    };

    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Length is < 1 or > 2 || args.Length == 2 && args[1] != "--mock" ||
            !Uri.TryCreate(args[0], UriKind.Absolute, out var address))
        {
            Console.Error.WriteLine("用法：cnc-snapshot <回环服务地址> [--mock]");
            return 2;
        }

        try
        {
            using var client = new LinuxCncClient(address);
            var expectedMode = args.Length == 2 ? "mock" : "read_only";
            var health = await client.GetHealthAsync();
            if (health.Mode != expectedMode || expectedMode == "read_only" &&
                (health.Capabilities.Command || health.Capabilities.JogIncrement || health.Capabilities.FeedOverride))
                throw new LinuxCncProtocolException("unexpected_mode", $"需要 {expectedMode} 服务，当前模式为 {health.Mode}。");

            var status = await client.GetStatusAsync();
            if (status.ServiceId != health.ServiceId || status.Mode != health.Mode || status.Capabilities != health.Capabilities)
                throw new LinuxCncProtocolException("service_changed", "采样期间服务实例或能力已变化，请重新读取。");

            // 只记录读取时刻的服务状态、控制器状态和端子质量。
            var qualities = status.Signals.GroupBy(signal => signal.Quality, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
            Console.WriteLine(JsonSerializer.Serialize(new { health, status, signalQualities = qualities }, ReportFormat));
            return status.Machine.Connected ? 0 : 1;
        }
        catch (ArgumentException error)
        {
            Console.Error.WriteLine(error.Message);
            return 2;
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or JsonException or LinuxCncProtocolException)
        {
            Console.Error.WriteLine($"LinuxCNC 快照读取失败。{error.Message}");
            return 1;
        }
    }
}
