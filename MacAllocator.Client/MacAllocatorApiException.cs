using System.Net;

namespace MacAllocator.Client;

/// <summary>服务器返回的非成功状态。网络故障和取消分别保留 HttpRequestException 和 OperationCanceledException。</summary>
public sealed class MacAllocatorApiException : Exception
{
    internal MacAllocatorApiException(HttpStatusCode statusCode, ApiProblem? problem)
        : base($"HTTP {(int)statusCode} · {problem?.Title ?? statusCode.ToString()}")
    {
        StatusCode = statusCode;
        Code = problem?.Code;
        Detail = problem?.Detail;
        TraceId = problem?.TraceId;
        Errors = problem?.Errors ?? new Dictionary<string, string[]>();
    }

    public HttpStatusCode StatusCode { get; }
    public string? Code { get; }
    public string? Detail { get; }
    public string? TraceId { get; }
    public IReadOnlyDictionary<string, string[]> Errors { get; }
}

internal sealed class ApiProblem
{
    public string? Title { get; set; }
    public string? Code { get; set; }
    public string? Detail { get; set; }
    public string? TraceId { get; set; }
    public Dictionary<string, string[]>? Errors { get; set; }
}
