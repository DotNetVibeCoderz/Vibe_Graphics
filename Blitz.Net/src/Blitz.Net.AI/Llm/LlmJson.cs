using System.Text.Json.Serialization;

namespace Blitz.Net.AI.Llm;

// Wire DTOs for the provider APIs. Kept internal: the public surface is the provider-neutral LlmRequest/LlmResponse.
// Serialized with the source-generated LlmJsonContext (no reflection: Native AOT and trimming safe).

internal sealed class OaiMessage
{
    [JsonPropertyName("role")] public string Role { get; set; } = "";
    [JsonPropertyName("content")] public string? Content { get; set; }
}

internal sealed class OaiResponseFormat
{
    [JsonPropertyName("type")] public string Type { get; set; } = "json_object";
}

internal sealed class OaiStreamOptions
{
    [JsonPropertyName("include_usage")] public bool IncludeUsage { get; set; } = true;
}

internal sealed class OaiChatRequest
{
    [JsonPropertyName("model")] public string Model { get; set; } = "";
    [JsonPropertyName("messages")] public List<OaiMessage> Messages { get; set; } = new();
    [JsonPropertyName("temperature")] public float? Temperature { get; set; }
    [JsonPropertyName("max_tokens")] public int? MaxTokens { get; set; }
    [JsonPropertyName("max_completion_tokens")] public int? MaxCompletionTokens { get; set; }
    [JsonPropertyName("reasoning_effort")] public string? ReasoningEffort { get; set; }
    [JsonPropertyName("response_format")] public OaiResponseFormat? ResponseFormat { get; set; }
    [JsonPropertyName("stream")] public bool? Stream { get; set; }
    [JsonPropertyName("stream_options")] public OaiStreamOptions? StreamOptions { get; set; }
}

internal sealed class OaiUsage
{
    [JsonPropertyName("prompt_tokens")] public int PromptTokens { get; set; }
    [JsonPropertyName("completion_tokens")] public int CompletionTokens { get; set; }
}

internal sealed class OaiChoice
{
    [JsonPropertyName("index")] public int Index { get; set; }
    [JsonPropertyName("message")] public OaiMessage? Message { get; set; }
    [JsonPropertyName("delta")] public OaiMessage? Delta { get; set; }
    [JsonPropertyName("finish_reason")] public string? FinishReason { get; set; }
}

internal sealed class OaiError
{
    [JsonPropertyName("message")] public string? Message { get; set; }
    [JsonPropertyName("type")] public string? Type { get; set; }
    [JsonPropertyName("param")] public string? Param { get; set; }
    [JsonPropertyName("code")] public System.Text.Json.JsonElement? Code { get; set; }
}

internal sealed class OaiChatResponse
{
    [JsonPropertyName("id")] public string? Id { get; set; }
    [JsonPropertyName("model")] public string? Model { get; set; }
    [JsonPropertyName("choices")] public List<OaiChoice>? Choices { get; set; }
    [JsonPropertyName("usage")] public OaiUsage? Usage { get; set; }
    [JsonPropertyName("error")] public OaiError? Error { get; set; }
}

// ------------------------------------------------------------------ Anthropic Messages API

internal sealed class AntMessage
{
    [JsonPropertyName("role")] public string Role { get; set; } = "";
    [JsonPropertyName("content")] public string Content { get; set; } = "";
}

internal sealed class AntOutputConfig
{
    [JsonPropertyName("effort")] public string? Effort { get; set; }
}

internal sealed class AntRequest
{
    [JsonPropertyName("model")] public string Model { get; set; } = "";
    [JsonPropertyName("max_tokens")] public int MaxTokens { get; set; }
    [JsonPropertyName("system")] public string? System { get; set; }
    [JsonPropertyName("messages")] public List<AntMessage> Messages { get; set; } = new();
    [JsonPropertyName("temperature")] public float? Temperature { get; set; }
    [JsonPropertyName("output_config")] public AntOutputConfig? OutputConfig { get; set; }
    [JsonPropertyName("fallbacks")] public string? Fallbacks { get; set; }
    [JsonPropertyName("stream")] public bool? Stream { get; set; }
}

internal sealed class AntContentBlock
{
    [JsonPropertyName("type")] public string? Type { get; set; }
    [JsonPropertyName("text")] public string? Text { get; set; }
}

internal sealed class AntUsage
{
    [JsonPropertyName("input_tokens")] public int InputTokens { get; set; }
    [JsonPropertyName("output_tokens")] public int OutputTokens { get; set; }
}

internal sealed class AntError
{
    [JsonPropertyName("type")] public string? Type { get; set; }
    [JsonPropertyName("message")] public string? Message { get; set; }
}

internal sealed class AntResponse
{
    [JsonPropertyName("id")] public string? Id { get; set; }
    [JsonPropertyName("type")] public string? Type { get; set; }
    [JsonPropertyName("model")] public string? Model { get; set; }
    [JsonPropertyName("content")] public List<AntContentBlock>? Content { get; set; }
    [JsonPropertyName("stop_reason")] public string? StopReason { get; set; }
    [JsonPropertyName("usage")] public AntUsage? Usage { get; set; }
    [JsonPropertyName("error")] public AntError? Error { get; set; }
}

internal sealed class AntDelta
{
    [JsonPropertyName("type")] public string? Type { get; set; }
    [JsonPropertyName("text")] public string? Text { get; set; }
    [JsonPropertyName("stop_reason")] public string? StopReason { get; set; }
}

internal sealed class AntStreamEvent
{
    [JsonPropertyName("type")] public string? Type { get; set; }
    [JsonPropertyName("index")] public int? Index { get; set; }
    [JsonPropertyName("delta")] public AntDelta? Delta { get; set; }
    [JsonPropertyName("content_block")] public AntContentBlock? ContentBlock { get; set; }
    [JsonPropertyName("message")] public AntResponse? Message { get; set; }
    [JsonPropertyName("usage")] public AntUsage? Usage { get; set; }
    [JsonPropertyName("error")] public AntError? Error { get; set; }
}

[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(OaiChatRequest))]
[JsonSerializable(typeof(OaiChatResponse))]
[JsonSerializable(typeof(AntRequest))]
[JsonSerializable(typeof(AntResponse))]
[JsonSerializable(typeof(AntStreamEvent))]
internal sealed partial class LlmJsonContext : JsonSerializerContext;
