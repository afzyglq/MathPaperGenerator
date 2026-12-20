using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;

namespace MathPaperGenerator.Services.Ai;

/// <summary>
/// 聊天管道：构造请求 → 发送 → 逐事件驱动流式解析 → 汇总结果。
/// <para>
/// 它是"协议差异"与"上层业务"之间的唯一衔接点：
/// 上层只知道"给我一段对话和几个回调"，具体协议形态由 <see cref="ChatProtocolFactory"/> 决定。
/// </para>
/// </summary>
public sealed class ChatPipeline
{
    /// <summary>请求超时（沿用改造前的 300 秒；思考模式下单次响应可能持续很久，因此设得较宽）。</summary>
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(300);

    private static readonly object ClientGate = new();
    private static HttpMessageHandler? _transportOverride;
    private static HttpClient? _client;

    /// <summary>共享的 HttpClient 单例。</summary>
    private static HttpClient Client
    {
        get
        {
            if (_client != null) return _client;

            lock (ClientGate)
            {
                return _client ??= _transportOverride is null
                    ? new HttpClient { Timeout = RequestTimeout }
                    : new HttpClient(_transportOverride, disposeHandler: false) { Timeout = RequestTimeout };
            }
        }
    }

    /// <summary>
    /// 仅供测试替换传输层，用于在无网络环境下验证流式解析、重试与回调线程约定。
    /// 生产代码不要设置它。
    /// </summary>
    internal static HttpMessageHandler? TransportOverride
    {
        get => _transportOverride;
        set
        {
            lock (ClientGate)
            {
                _transportOverride = value;
                _client?.Dispose();
                _client = null;
            }
        }
    }

    /// <summary>
    /// 发起一次流式对话请求。
    /// </summary>
    /// <param name="context">请求上下文（厂商 / 模型 / 思考设置已合并好）</param>
    /// <param name="onReasoningDelta">思考过程增量回调（模型无思考输出时不触发）</param>
    /// <param name="onContentDelta">正文增量回调</param>
    /// <param name="ct">取消令牌</param>
    /// <returns>完整结果（含可选思考过程）</returns>
    /// <remarks>
    /// <b>回调线程约定</b>：流式回调在<b>调用方的同步上下文</b>上触发
    /// （即窗口调用时回调就在 UI 线程）。这是刻意为之——
    /// 回调里通常要更新界面或累加共享缓冲，若在线程池线程触发就会产生竞态
    /// （曾经出现过 <c>StringBuilder.ToString</c> 与 <c>Append</c> 并发导致的概率性崩溃）。
    /// 因此本方法内的流式读取路径<b>不使用</b> <c>ConfigureAwait(false)</c>；
    /// 若将来要在回调里承担长耗时工作，请自行切换线程，不要改动这里的上下文约定。
    /// </remarks>
    /// <exception cref="InvalidOperationException">请求失败，消息为可直接展示的中文提示</exception>
    public async Task<ChatResult> SendAsync(
        ChatRequestContext context,
        Action<string>? onReasoningDelta = null,
        Action<string>? onContentDelta = null,
        Action<string>? onNotice = null,
        CancellationToken ct = default)
    {
        var protocol = ChatProtocolFactory.Resolve(context.ProtocolKind);
        var stopwatch = Stopwatch.StartNew();

        // 不加 ConfigureAwait(false)：后续读取循环要回到调用方上下文触发回调
        using var response = await SendWithThinkingFallbackAsync(protocol, context, onNotice, ct);

        var content = new StringBuilder();
        var reasoning = new StringBuilder();

        var sse = new SseReader();
        var done = false;

        // 同上：这里的 await 保持上下文，保证下面 HandleEvent 里的回调在调用方线程执行
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream);

        while (!done)
        {
            var line = await reader.ReadLineAsync(ct);
            if (line == null) break; // 流结束

            if (!sse.Feed(line, out var evt)) continue;

            done = HandleEvent(protocol, evt, context.ThinkingSpec,
                content, reasoning, onContentDelta, onReasoningDelta);
        }

        // 服务端可能省略最后一个空行，把残留事件补上
        if (!done && sse.Flush(out var tail))
        {
            HandleEvent(protocol, tail, context.ThinkingSpec,
                content, reasoning, onContentDelta, onReasoningDelta);
        }

        AiDebugLog.Request(context.Model, context.ProtocolKind, context.ThinkingSpecId,
            context.Thinking, (int)response.StatusCode, content.Length + reasoning.Length,
            stopwatch.ElapsedMilliseconds);

        return BuildResult(content.ToString(), reasoning.ToString());
    }

    /// <summary>
    /// 发送请求。
    /// <para>
    /// 若服务商因为"不接受思考参数"而拒绝（不少中转服务与旧型号会这样），
    /// 自动去掉思考参数重试一次，而不是把失败直接抛给用户——
    /// 用户很可能并不清楚是这个开关导致的。
    /// </para>
    /// </summary>
    private static async Task<HttpResponseMessage> SendWithThinkingFallbackAsync(
        IChatProtocol protocol,
        ChatRequestContext context,
        Action<string>? onNotice,
        CancellationToken ct)
    {
        var current = context;

        for (var attempt = 1; ; attempt++)
        {
            HttpResponseMessage response;

            // ResponseHeadersRead：拿到响应头立即返回，之后逐行读取 SSE 流，避免整体缓冲
            using (var request = protocol.BuildChatRequest(current))
            {
                response = await Client
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
                    .ConfigureAwait(false);
            }

            if (response.IsSuccessStatusCode)
                return response;

            var errorBody = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var error = AiErrorNormalizer.Normalize((int)response.StatusCode, errorBody);
            response.Dispose();

            // 注意判断条件是"该形态会不会下发思考参数"，而不是"思考是否开启"：
            // thinking:{type} 这类形态在关闭时同样会下发 {"type":"disabled"}，
            // 遇到"强制思考、不可关闭"的型号时该字段一样会被拒绝。
            if (attempt == 1 &&
                current.ThinkingSpec.IsEnabled &&
                AiErrorNormalizer.LooksLikeThinkingRejection(errorBody))
            {
                AiDebugLog.Write($"思考参数被拒绝，自动去掉思考参数后重试（{error.Message}）");

                // 必须让用户看见：参数被静默丢弃会表现为"模型好像变笨了"，极难自行排查
                onNotice?.Invoke("该模型不接受思考参数，已自动改为普通模式重试（思考设置本次未生效）");

                // 注意要连同"思考形态"一起换成 None：
                // thinking:{type} 这类形态即使关闭也会下发 {"type":"disabled"}，
                // 而拒绝该字段的服务商同样会报错，只把开关置为 Off 是重试不成功的。
                current = current with
                {
                    ThinkingSpec = AiThinkingSpecs.GetOrDefault(AiThinkingSpecs.NoneId),
                    ThinkingSpecId = AiThinkingSpecs.NoneId,
                    Thinking = ThinkingRequest.Off,
                    Temperature = TemperaturePolicy.Resolve(current.Model, null, thinkingOn: false),
                };
                continue;
            }

            AiDebugLog.Request(current.Model, current.ProtocolKind, current.ThinkingSpecId,
                current.Thinking, error.StatusCode ?? 0, errorBody.Length);

            throw new InvalidOperationException(error.ToString());
        }
    }

    /// <summary>处理单个 SSE 事件。</summary>
    /// <returns>是否收到流结束标记</returns>
    private static bool HandleEvent(
        IChatProtocol protocol,
        SseEvent evt,
        ThinkingSpec spec,
        StringBuilder content,
        StringBuilder reasoning,
        Action<string>? onContentDelta,
        Action<string>? onReasoningDelta)
    {
        var result = protocol.ParseStreamEvent(evt.Name, evt.Data, spec);

        if (!string.IsNullOrEmpty(result.Error))
        {
            var error = AiErrorNormalizer.Normalize(null, result.Error);
            throw new InvalidOperationException(error.ToString());
        }

        if (result.IsDone) return true;

        if (!string.IsNullOrEmpty(result.ReasoningDelta))
        {
            reasoning.Append(result.ReasoningDelta);
            onReasoningDelta?.Invoke(result.ReasoningDelta!);
        }

        if (!string.IsNullOrEmpty(result.ContentDelta))
        {
            content.Append(result.ContentDelta);
            onContentDelta?.Invoke(result.ContentDelta!);
        }

        return false;
    }

    /// <summary>汇总最终结果，并对"只有思考没有答案"这类情况给出可读说明。</summary>
    private static ChatResult BuildResult(string content, string reasoning)
    {
        if (string.IsNullOrWhiteSpace(content) && !string.IsNullOrWhiteSpace(reasoning))
        {
            content = "（模型仅输出了思考过程，未生成最终答案，可能输出长度上限不足）";
        }

        if (string.IsNullOrWhiteSpace(content) && string.IsNullOrWhiteSpace(reasoning))
        {
            throw new InvalidOperationException(
                "服务端返回了空内容（流式响应中未收到任何数据）。请检查模型 ID 是否正确，或稍后重试。");
        }

        return new ChatResult { Content = content, Reasoning = reasoning };
    }
}
