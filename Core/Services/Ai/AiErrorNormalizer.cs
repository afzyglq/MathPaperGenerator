using System.IO;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace MathPaperGenerator.Services.Ai;

/// <summary>归一化后的错误类别。</summary>
public enum AiErrorKind
{
    /// <summary>未能归类。</summary>
    Unknown = 0,

    /// <summary>上下文超长。</summary>
    ContextOverflow = 1,

    /// <summary>密钥无效或未授权。</summary>
    Authentication = 2,

    /// <summary>密钥有效但无权访问该模型 / 功能。</summary>
    Permission = 3,

    /// <summary>触发限流。</summary>
    RateLimited = 4,

    /// <summary>请求参数不被接受（含模型不支持思考参数）。</summary>
    InvalidRequest = 5,

    /// <summary>该协议形态尚未实现。</summary>
    ProtocolUnsupported = 6,

    /// <summary>网络层失败（连接、DNS、超时）。</summary>
    Network = 7,

    /// <summary>服务端错误。</summary>
    ServerError = 8,

    /// <summary>响应为空。</summary>
    EmptyResponse = 9,
}

/// <summary>归一化后的错误信息。</summary>
/// <param name="Kind">错误类别</param>
/// <param name="Message">可直接展示给用户的中文提示</param>
/// <param name="StatusCode">HTTP 状态码（无则 null）</param>
/// <param name="IsRetryable">是否值得重试</param>
/// <param name="RawSnippet">服务端返回原文的截断片段（便于排查，不含密钥）</param>
public sealed record AiErrorInfo(
    AiErrorKind Kind,
    string Message,
    int? StatusCode = null,
    bool IsRetryable = false,
    string? RawSnippet = null)
{
    /// <summary>拼成异常消息（把服务端原文附在后面便于定位）。</summary>
    public override string ToString()
        => string.IsNullOrWhiteSpace(RawSnippet)
            ? Message
            : $"{Message}\n\n服务端返回：{RawSnippet}";
}

/// <summary>
/// 多厂商错误归一化。对应 opencode 的 <c>error.ts</c>：
/// 各厂商的报错文案千差万别，尤其"上下文超长"就有十几种说法，
/// 这里用正则表统一识别，转成可读的中文提示，而不是把原始 JSON 甩给用户。
/// </summary>
public static class AiErrorNormalizer
{
    /// <summary>服务端返回原文保留的最大长度。</summary>
    private const int SnippetLength = 400;

    /// <summary>各厂商"上下文超长"的报错特征（覆盖 Anthropic/Bedrock/OpenAI/Gemini/xAI/Copilot 与通用回退）。</summary>
    private static readonly Regex[] ContextOverflowPatterns =
    {
        new(@"prompt is too long", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"input is too long for requested model", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"exceeds the context window", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"input token count.*exceeds the maximum", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"maximum prompt length is \d+", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"exceeds the limit of \d+", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"context[_ ]length[_ ]exceeded", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"maximum context length", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"too many tokens", RegexOptions.IgnoreCase | RegexOptions.Compiled),
    };

    /// <summary>"思考参数不被接受"的报错特征。</summary>
    private static readonly Regex[] ThinkingRejectedPatterns =
    {
        new(@"\bthinking\b", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"reasoning_effort", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"thinking_budget", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"enable_thinking", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"budget_tokens", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"reasoning", RegexOptions.IgnoreCase | RegexOptions.Compiled),
    };

    /// <summary>按 HTTP 状态码与响应体归一化错误。</summary>
    public static AiErrorInfo Normalize(int? statusCode, string? responseBody)
    {
        var snippet = Snippet(responseBody);
        var body = responseBody ?? "";

        foreach (var pattern in ContextOverflowPatterns)
        {
            if (pattern.IsMatch(body))
            {
                return new AiErrorInfo(
                    AiErrorKind.ContextOverflow,
                    "对话内容已超出该模型的上下文长度上限。请精简脚本内容，或改用上下文更长的模型。",
                    statusCode, false, snippet);
            }
        }

        switch (statusCode)
        {
            case 401:
                return new AiErrorInfo(
                    AiErrorKind.Authentication,
                    "API Key 无效或已失效，请到「添加/编辑服务商」里重新填写。",
                    statusCode, false, snippet);

            case 403:
                return new AiErrorInfo(
                    AiErrorKind.Permission,
                    "该密钥没有访问此模型或功能的权限，请确认账号已开通对应模型。",
                    statusCode, false, snippet);

            case 404:
                return new AiErrorInfo(
                    AiErrorKind.InvalidRequest,
                    "接口或模型不存在（也可能是密钥无权访问该模型）。请检查模型 ID 与端点地址是否正确。",
                    statusCode, false, snippet);

            case 429:
                return new AiErrorInfo(
                    AiErrorKind.RateLimited,
                    "请求过于频繁或已超出配额，请稍后重试。",
                    statusCode, true, snippet);
        }

        if (statusCode is >= 500)
        {
            return new AiErrorInfo(
                AiErrorKind.ServerError,
                "服务端暂时出错，请稍后重试。",
                statusCode, true, snippet);
        }

        // 思考参数是最常见的 400 来源：厂商不支持该字段，或取值不被接受
        if (statusCode is 400 or 422 && LooksLikeThinkingRejection(body))
        {
            return new AiErrorInfo(
                AiErrorKind.InvalidRequest,
                "该模型不接受当前的思考参数。请把「思考模式」改为\"标准 OpenAI 协议\"，或换用支持思考的模型。",
                statusCode, false, snippet);
        }

        return new AiErrorInfo(
            AiErrorKind.Unknown,
            statusCode.HasValue ? $"请求失败（HTTP {statusCode}）。" : "请求失败。",
            statusCode, statusCode is 408 or 409, snippet);
    }

    /// <summary>
    /// 判断响应体是否像"服务商不接受思考参数"。
    /// 供请求管道在遇到此类拒绝时自动去掉思考参数重试一次。
    /// </summary>
    public static bool LooksLikeThinkingRejection(string? responseBody)
    {
        if (string.IsNullOrWhiteSpace(responseBody)) return false;

        foreach (var pattern in ThinkingRejectedPatterns)
        {
            if (pattern.IsMatch(responseBody)) return true;
        }

        return false;
    }

    /// <summary>把本地异常归一化为可读提示。</summary>
    public static AiErrorInfo FromException(Exception ex)
    {
        switch (ex)
        {
            case OperationCanceledException:
                return new AiErrorInfo(AiErrorKind.Network, "请求已取消。");

            case TimeoutException:
                return new AiErrorInfo(AiErrorKind.Network, "请求超时。思考模式耗时较长，可尝试关闭思考或稍后重试。", IsRetryable: true);

            case NotSupportedException:
                return new AiErrorInfo(AiErrorKind.ProtocolUnsupported, ex.Message);

            case SocketException:
                return new AiErrorInfo(AiErrorKind.Network, "网络连接失败，请检查网络或代理设置。", IsRetryable: true);

            case HttpRequestException httpEx:
                return new AiErrorInfo(
                    AiErrorKind.Network,
                    "网络请求失败，请检查网络、代理或端点地址。",
                    IsRetryable: true,
                    RawSnippet: Snippet(httpEx.Message));

            default:
                return new AiErrorInfo(AiErrorKind.Unknown, ex.Message);
        }
    }

    /// <summary>截断服务端返回原文，避免把大段 JSON 甩到界面上。</summary>
    internal static string? Snippet(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;

        var text = body.Trim();
        return text.Length <= SnippetLength ? text : text[..SnippetLength] + "…";
    }
}
