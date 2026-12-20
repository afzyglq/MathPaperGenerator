using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using MathPaperGenerator.Services;
using MathPaperGenerator.Services.Ai;
using Xunit;

namespace MathPaperGenerator.Tests;

/// <summary>
/// 聊天管道端到端测试（用替换传输层的方式，无需真实网络）。
/// <para>
/// 这里重点守住一条曾导致概率性崩溃的约定：
/// <b>流式回调必须回到调用方的同步上下文</b>。
/// 若管道内部对读取循环使用 <c>ConfigureAwait(false)</c>，回调就会落到线程池，
/// 调用方在回调里累加的缓冲就会与界面线程的读取并发，
/// 表现为 <c>StringBuilder.ToString</c> 抛 <c>ArgumentOutOfRangeException(chunkLength)</c>。
/// </para>
/// </summary>
public class ChatPipelineTests : IDisposable
{
    private readonly StubHandler _handler = new();

    public ChatPipelineTests() => ChatPipeline.TransportOverride = _handler;

    public void Dispose()
    {
        ChatPipeline.TransportOverride = null;
        GC.SuppressFinalize(this);
    }

    private static ChatRequestContext Context(params ChatMessage[] messages) => new()
    {
        ProtocolKind = AiProtocolKind.OpenAiCompat,
        Endpoint = new Uri("https://api.example.com/v1/chat/completions"),
        ApiKey = "sk-test",
        Model = "test-model",
        ThinkingSpec = AiThinkingSpecs.GetOrDefault(AiThinkingSpecs.ThinkingTypeEffortId),
        ThinkingSpecId = AiThinkingSpecs.ThinkingTypeEffortId,
        Thinking = new ThinkingRequest(ThinkingMode.Enabled, "high"),
        Messages = messages.Length > 0
            ? messages
            : new[] { new ChatMessage { Role = "user", Content = "你好" } },
    };

    [Fact]
    public async Task 流式响应_正文与思考分别聚合并通过回调透出()
    {
        _handler.Respond(_ => StubHandler.Sse(
            """data: {"choices":[{"delta":{"reasoning_content":"想"}}]}""",
            "",
            """data: {"choices":[{"delta":{"content":"答"}}]}""",
            "",
            "data: [DONE]",
            ""));

        var reasoning = new List<string>();
        var content = new List<string>();

        var result = await new ChatPipeline().SendAsync(
            Context(),
            onReasoningDelta: reasoning.Add,
            onContentDelta: content.Add);

        Assert.Equal("想", result.Reasoning);
        Assert.Equal("答", result.Content);
        Assert.Equal(new[] { "想" }, reasoning);
        Assert.Equal(new[] { "答" }, content);
    }

    [Fact]
    public async Task 换行单独作为一个增量时_必须原样保留()
    {
        // 真实故障场景：模型逐 token 流式输出，换行经常单独成一个增量。
        // 若把"纯空白"当空内容丢掉，脚本里相邻两行会被粘起来，
        // 表现为 "tick1label"（tick1 + label）、"S D-AA"（S D-A + A）这类伪指令，
        // 最终预览报一堆"未知指令 / 未定义的点"。
        _handler.Respond(_ => StubHandler.Sse(
            """data: {"choices":[{"delta":{"content":"tick1"}}]}""",
            "",
            """data: {"choices":[{"delta":{"content":"\n"}}]}""",
            "",
            """data: {"choices":[{"delta":{"content":"label on"}}]}""",
            "",
            "data: [DONE]",
            ""));

        var result = await new ChatPipeline().SendAsync(Context());

        Assert.Equal("tick1\nlabel on", result.Content);
    }

    [Fact]
    public async Task 流式回调_必须回到调用方的同步上下文()
    {
        // 关键：用"逐块异步产出"的响应流，让读取真正发生异步挂起。
        // 若用内存里的 StringContent，ReadLineAsync 几乎总是同步完成，
        // ConfigureAwait(false) 根本不生效，这条断言就会空转通过。
        _handler.Respond(_ => StubHandler.SseSlow(
            """data: {"choices":[{"delta":{"content":"答"}}]}""",
            "",
            "data: [DONE]",
            ""));

        var original = SynchronizationContext.Current;
        var context = new TrackingSyncContext();

        // 只统计"回调执行时正处于本上下文投递的委托内"的次数。
        // 不能简单地统计 Post 次数：测试自己的 await 也会 Post，
        // 那样即使管道用了 ConfigureAwait(false)，断言依然会通过（空转的测试）。
        var callbacksUnderContext = 0;

        SynchronizationContext.SetSynchronizationContext(context);

        try
        {
            await new ChatPipeline().SendAsync(
                Context(),
                onContentDelta: _ =>
                {
                    if (context.IsInsidePostedDelegate) callbacksUnderContext++;
                });
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(original);
        }

        Assert.True(callbacksUnderContext > 0,
            "流式回调没有回到调用方的同步上下文；调用方在回调里访问界面或共享缓冲会并发崩溃");
    }

    [Fact]
    public async Task 思考参数被拒_自动彻底去掉思考参数后重试()
    {
        _handler.Respond(_ => StubHandler.Error(HttpStatusCode.BadRequest,
            """{"error":{"message":"Unrecognized request argument supplied: thinking"}}"""));
        _handler.Respond(_ => StubHandler.Sse(
            """data: {"choices":[{"delta":{"content":"答"}}]}""",
            "",
            "data: [DONE]",
            ""));

        var result = await new ChatPipeline().SendAsync(Context());

        Assert.Equal("答", result.Content);
        Assert.Equal(2, _handler.CallCount);

        // 第一次确实带了思考参数
        Assert.Contains("\"thinking\"", _handler.RequestBodies[0]);
        Assert.Contains("reasoning_effort", _handler.RequestBodies[0]);

        // 重试必须"彻底去掉"，而不是只把开关置为关闭——
        // thinking:{type} 形态即使关闭也会下发 {"type":"disabled"}，同样会被该服务商拒绝
        Assert.DoesNotContain("\"thinking\"", _handler.RequestBodies[1]);
        Assert.DoesNotContain("reasoning_effort", _handler.RequestBodies[1]);
        Assert.DoesNotContain("enable_thinking", _handler.RequestBodies[1]);
    }

    [Fact]
    public async Task 思考参数被拒_只重试一次_第二次仍失败则抛出()
    {
        _handler.Respond(_ => StubHandler.Error(HttpStatusCode.BadRequest,
            """{"error":{"message":"unknown field: reasoning_effort"}}"""));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => new ChatPipeline().SendAsync(Context()));

        Assert.Equal(2, _handler.CallCount); // 首次 + 一次重试，不再无限重试
        Assert.Contains("思考参数", ex.Message);
    }

    [Fact]
    public async Task 上下文超长_给出可读中文提示且不触发重试()
    {
        _handler.Respond(_ => StubHandler.Error(HttpStatusCode.BadRequest,
            """{"error":{"message":"This model's maximum context length is 8192 tokens"}}"""));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => new ChatPipeline().SendAsync(Context()));

        Assert.Contains("上下文长度", ex.Message);
        Assert.Equal(1, _handler.CallCount);
    }

    [Fact]
    public async Task 鉴权失败_提示重新填写密钥()
    {
        _handler.Respond(_ => StubHandler.Error(HttpStatusCode.Unauthorized,
            """{"error":{"message":"Invalid API key"}}"""));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => new ChatPipeline().SendAsync(Context()));

        Assert.Contains("API Key", ex.Message);
    }

    [Fact]
    public async Task 空响应_抛出可读异常而不是返回空结果()
    {
        _handler.Respond(_ => StubHandler.Sse("data: [DONE]", ""));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => new ChatPipeline().SendAsync(Context()));

        Assert.Contains("空内容", ex.Message);
    }

    [Fact]
    public async Task 思考形态不支持时_请求体不含任何思考参数()
    {
        _handler.Respond(_ => StubHandler.Sse(
            """data: {"choices":[{"delta":{"content":"答"}}]}""",
            "",
            "data: [DONE]",
            ""));

        var context = Context() with
        {
            ThinkingSpec = AiThinkingSpecs.GetOrDefault(AiThinkingSpecs.NoneId),
            ThinkingSpecId = AiThinkingSpecs.NoneId,
        };

        await new ChatPipeline().SendAsync(context);

        Assert.DoesNotContain("\"thinking\"", _handler.RequestBodies[0]);
        Assert.DoesNotContain("enable_thinking", _handler.RequestBodies[0]);
        Assert.DoesNotContain("reasoning_effort", _handler.RequestBodies[0]);
    }

    // ==================== 测试替身 ====================

    /// <summary>记录每次请求与响应序列的传输层替身。</summary>
    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly List<Func<HttpRequestMessage, HttpResponseMessage>> _responders = new();
        private int _callIndex;

        public List<string> RequestBodies { get; } = new();

        public int CallCount { get; private set; }

        public StubHandler Respond(Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            _responders.Add(responder);
            return this;
        }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            CallCount++;

            if (request.Content != null)
                RequestBodies.Add(await request.Content.ReadAsStringAsync(cancellationToken));

            // 刻意让出一次线程，保证产生真实的异步挂起：
            // 否则续体可能同步完成，就验证不出"回调回到调用方上下文"这件事
            await Task.Delay(5, cancellationToken);

            if (_responders.Count == 0)
                return new HttpResponseMessage(HttpStatusCode.InternalServerError);

            var index = Math.Min(_callIndex, _responders.Count - 1);
            _callIndex++;
            return _responders[index](request);
        }

        public static HttpResponseMessage Sse(params string[] lines)
        {
            var builder = new StringBuilder();
            foreach (var line in lines) builder.Append(line).Append('\n');

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(builder.ToString(), Encoding.UTF8, "text/event-stream"),
            };
        }

        public static HttpResponseMessage Error(HttpStatusCode status, string body)
            => new(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };

        /// <summary>与 <see cref="Sse"/> 相同，但响应体的读取是真正异步的（用于验证回调线程约定）。</summary>
        public static HttpResponseMessage SseSlow(params string[] lines)
        {
            var builder = new StringBuilder();
            foreach (var line in lines) builder.Append(line).Append('\n');

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new AsyncStreamContent(new ChunkedStream(builder.ToString())),
            };
        }
    }

    /// <summary>每次读取都真正异步挂起的流（用来逼出跨线程的续体）。</summary>
    private sealed class ChunkedStream : Stream
    {
        private readonly byte[] _data;
        private int _position;

        public ChunkedStream(string text) => _data = Encoding.UTF8.GetBytes(text);

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(3, cancellationToken); // 让出线程，产生真实挂起
            return CopyTo(buffer);
        }

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            await Task.Delay(3, cancellationToken);
            return CopyTo(buffer.AsMemory(offset, count));
        }

        private int CopyTo(Memory<byte> buffer)
        {
            var count = Math.Min(buffer.Length, _data.Length - _position);
            if (count <= 0) return 0;

            _data.AsMemory(_position, count).CopyTo(buffer);
            _position += count;
            return count;
        }

        public override int Read(byte[] buffer, int offset, int count)
            => CopyTo(buffer.AsMemory(offset, count));

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _data.Length;
        public override long Position { get => _position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>把指定流直接作为响应体暴露出去的 HttpContent。</summary>
    private sealed class AsyncStreamContent : HttpContent
    {
        private readonly Stream _stream;

        public AsyncStreamContent(Stream stream) => _stream = stream;

        protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult(_stream);

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            => Task.CompletedTask;

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    /// <summary>
    /// 就地执行投递委托的同步上下文（测试无需消息泵）。
    /// 通过 <see cref="IsInsidePostedDelegate"/> 可以判断某段代码是否是"由本上下文调度执行"的，
    /// 从而区分"回调真的回到了调用方上下文"与"只是碰巧在线程池上跑"。
    /// </summary>
    private sealed class TrackingSyncContext : SynchronizationContext
    {
        private int _depth;

        /// <summary>当前是否正处于由本上下文投递的委托内部。</summary>
        public bool IsInsidePostedDelegate => Volatile.Read(ref _depth) > 0;

        public override void Post(SendOrPostCallback d, object? state)
        {
            // 必须像真实的 Dispatcher 那样，在执行期间把 Current 指向自己；
            // 否则续体里 SynchronizationContext.Current 会是 null，
            // 后续的 await 就不再回到本上下文——测试替身会因此掩盖真实行为。
            var previous = Current;

            Interlocked.Increment(ref _depth);
            SetSynchronizationContext(this);
            try
            {
                d(state);
            }
            finally
            {
                SetSynchronizationContext(previous);
                Interlocked.Decrement(ref _depth);
            }
        }

        public override void Send(SendOrPostCallback d, object? state) => Post(d, state);
    }
}
