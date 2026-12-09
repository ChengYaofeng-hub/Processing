using System.Net.Http.Json;
using System.Net.Http.Headers;
using System.Text.Json;
using Processing.Devices.LinuxCnc.Protocol;

namespace Processing.Devices.LinuxCnc;

public sealed class LinuxCncClient : IDisposable
{
    private const string Api = "api/v1/";
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        RespectRequiredConstructorParameters = true
    };
    private readonly HttpClient _http;

    public LinuxCncClient(Uri address)
    {
        if (!address.IsAbsoluteUri || address.Scheme != "http" || address.Host != "127.0.0.1" ||
            address.AbsolutePath != "/" || address.UserInfo.Length != 0 || address.Query.Length != 0 || address.Fragment.Length != 0)
            throw new ArgumentException("请输入回环地址，例如 http://127.0.0.1:8765/。", nameof(address));

        // 开发机连本地模拟服务。上位机的现场连接使用 SSH 转发后的本地端口。
        _http = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
        {
            BaseAddress = address,
            Timeout = TimeSpan.FromSeconds(3)
        };
    }

    public Task<LinuxCncHealth> GetHealthAsync(CancellationToken token = default) => GetAsync<LinuxCncHealth>("health", token);

    public Task<LinuxCncStatus> GetStatusAsync(CancellationToken token = default) => GetAsync<LinuxCncStatus>("status", token);

    public async Task<CncSignal> GetSignalAsync(string signal, CancellationToken token = default) =>
        (await GetAsync<CncSignalResponse>("signals/" + Uri.EscapeDataString(signal), token).ConfigureAwait(false)).Signal;

    public async Task<CncCommandResult> SendAsync(string serviceId, LinuxCncCommand command, CancellationToken token = default)
    {
        var body = new { ServiceId = serviceId, command.CommandId, command.Name, command.Parameters };
        using var content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(body, Json));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        using var response = await _http.PostAsync(Api + "commands", content, token).ConfigureAwait(false);
        var data = await ReadAsync<CncCommandResponse>(response, token).ConfigureAwait(false);
        RequireService(serviceId, data.ServiceId);
        return data.Result;
    }

    public async Task<CncCommandResult> GetCommandAsync(string serviceId, string commandId, CancellationToken token = default)
    {
        var data = await GetAsync<CncCommandResponse>("commands/" + Uri.EscapeDataString(commandId), token).ConfigureAwait(false);
        RequireService(serviceId, data.ServiceId);
        return data.Result;
    }

    public async Task<CncLaserTransaction> GetLaserTransactionAsync(string serviceId, string transactionId, CancellationToken token = default)
    {
        var data = await GetAsync<CncLaserResponse>("laser/" + Uri.EscapeDataString(transactionId), token).ConfigureAwait(false);
        RequireService(serviceId, data.ServiceId);
        return data.Transaction;
    }

    private async Task<T> GetAsync<T>(string resource, CancellationToken token) where T : class, ILinuxCncResponse
    {
        using var response = await _http.GetAsync(Api + resource, token).ConfigureAwait(false);
        return await ReadAsync<T>(response, token).ConfigureAwait(false);
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken token) where T : class, ILinuxCncResponse
    {
        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadFromJsonAsync<ProtocolError>(Json, token).ConfigureAwait(false);
            throw new LinuxCncProtocolException(error?.Code ?? "http_error",
                error?.Message ?? $"通信服务返回 HTTP {(int)response.StatusCode}。");
        }
        var data = await response.Content.ReadFromJsonAsync<T>(Json, token).ConfigureAwait(false);
        if (data is null || data.ProtocolVersion != 1 || string.IsNullOrWhiteSpace(data.ServiceId))
            throw new LinuxCncProtocolException("invalid_response", "响应缺少有效的协议版本或服务实例 ID。");
        return data;
    }

    private static void RequireService(string expected, string actual)
    {
        if (expected != actual)
            throw new LinuxCncProtocolException("service_changed", "服务实例已变更。请按原运行记录核对。");
    }

    public void Dispose() => _http.Dispose();

    private sealed record ProtocolError(string Code, string Message);
}

public sealed class LinuxCncProtocolException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}
