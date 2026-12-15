using System.Text.Json.Serialization;

namespace EtabsMcp.Domain.Contracts;

public sealed record ToolResponse<T>
{
    private ToolResponse(bool isSuccess, T? data, ToolError? error, ToolMeta meta)
    {
        IsSuccess = isSuccess;
        Data = data;
        Error = error;
        Meta = meta;
    }

    [JsonPropertyName("success")]
    public bool IsSuccess { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public T? Data { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ToolError? Error { get; }

    public ToolMeta Meta { get; }

    public int SchemaVersion { get; } = 1;

    public static ToolResponse<T> Success(T data, ToolMeta meta) => new(true, data, null, meta);

    public static ToolResponse<T> Failure(ToolError error, ToolMeta meta) => new(false, default, error, meta);
}
