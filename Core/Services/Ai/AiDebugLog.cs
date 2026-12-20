using MathPaperGenerator.Services;

namespace MathPaperGenerator.Services.Ai;

/// <summary>
/// AI 调试日志（默认关闭，避免无谓落盘）。
/// <para>
/// 只记录请求摘要——模型、思考形态、状态码、耗时与响应长度，
/// <b>绝不记录 API Key、也不记录完整响应体</b>。
/// </para>
/// <para>
/// 本类现在只是 <see cref="AppLog"/> 的薄转发层：日志统一落到
/// <c>%LOCALAPPDATA%\MathPaperGenerator\logs\app.log</c>，
/// 开关也统一由"帮助 - 日志"菜单控制。保留本类是为了不改动既有调用点。
/// </para>
/// </summary>
public static class AiDebugLog
{
    /// <summary>是否启用调试日志（转发到统一日志开关）。</summary>
    public static bool Enabled
    {
        get => AppLog.Enabled;
        set => AppLog.Enabled = value;
    }

    /// <summary>写入一条摘要日志；未启用时忽略。</summary>
    public static void Write(string message) => AppLog.Debug(message);

    /// <summary>记录一次请求的结果摘要。</summary>
    /// <param name="model">模型 Id</param>
    /// <param name="protocol">协议形态</param>
    /// <param name="thinkingSpecId">思考形态 Id</param>
    /// <param name="thinking">本次思考设置</param>
    /// <param name="statusCode">HTTP 状态码</param>
    /// <param name="responseLength">响应（或错误体）长度</param>
    /// <param name="elapsedMs">耗时（毫秒）</param>
    public static void Request(
        string model,
        AiProtocolKind protocol,
        string thinkingSpecId,
        ThinkingRequest thinking,
        int statusCode,
        int responseLength,
        long elapsedMs = 0)
    {
        Write(
            $"Model={model} Protocol={protocol} Spec={thinkingSpecId} " +
            $"Thinking={thinking.Mode}/{thinking.Level}/{(thinking.BudgetTokens?.ToString() ?? "-")} " +
            $"Status={statusCode} RespLen={responseLength} ElapsedMs={elapsedMs}");
    }
}
