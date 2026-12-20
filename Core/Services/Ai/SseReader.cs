using System.Text;

namespace MathPaperGenerator.Services.Ai;

/// <summary>一个已解析完成的 SSE 事件。</summary>
/// <param name="Name">event: 字段的值（可能为空）</param>
/// <param name="Data">data: 字段的值（多行以 \n 连接）</param>
public readonly record struct SseEvent(string Name, string Data);

/// <summary>
/// 通用 SSE（Server-Sent Events）解析器。
/// <para>
/// 相比原先"只认 <c>data:</c> 前缀逐行读取"的做法，这里补上了 <c>event:</c> 行的解析——
/// 这是支持 Anthropic 原生协议的前提（它的每个事件都必须靠 <c>event:</c> 区分类型）。
/// </para>
/// <para>
/// 派发规则：
/// <list type="bullet">
/// <item>遇到空行 → 派发已累积的事件（标准 SSE 行为）；</item>
/// <item>累积到 <c>[DONE]</c> → 立即派发（它是终止标记，后面通常还有空行）；</item>
/// <item>已有未派发的 data 时又收到新的 <c>data:</c> 行 → 先派发上一个事件。
/// 这条是为了兼容"省略空行分隔符"的部分 OpenAI 兼容服务端。</item>
/// </list>
/// 因此单个事件请保持 data 为单行（实际的 JSON 负载本就是单行），
/// 多行 data 会被当作多个事件——这是与上述兼容性之间的取舍。
/// </para>
/// </summary>
public sealed class SseReader
{
    private readonly StringBuilder _data = new();
    private string _eventName = "";
    private bool _hasData;

    /// <summary>
    /// 喂入一行文本。
    /// </summary>
    /// <param name="line">已去掉行尾换行符的一行；null 表示流已结束</param>
    /// <param name="evt">派发的事件（返回 true 时有效）</param>
    /// <returns>是否派发了一个事件</returns>
    public bool Feed(string? line, out SseEvent evt)
    {
        evt = default;

        if (line == null)
            return Flush(out evt);

        // 空行 = 事件分隔符
        if (line.Length == 0)
            return Dispatch(out evt);

        // 注释行（心跳等），例如 ": keep-alive"
        if (line[0] == ':')
            return false;

        if (line.StartsWith("event:", StringComparison.Ordinal))
        {
            _eventName = line["event:".Length..].Trim();
            return false;
        }

        if (line.StartsWith("data:", StringComparison.Ordinal))
        {
            var value = line["data:".Length..].TrimStart(' ');

            // 上一条数据还没被空行终结，就先把它发出去（兼容省略空行的服务端）
            if (_hasData && Dispatch(out evt))
            {
                AppendData(value);
                if (value == "[DONE]")
                    return Dispatch(out evt);
                return true;
            }

            AppendData(value);

            // 终止标记无需等待空行
            if (value == "[DONE]")
                return Dispatch(out evt);

            return false;
        }

        // 其它字段（id: / retry: 等）当前用不到，忽略
        return false;
    }

    /// <summary>流结束时把尚未派发的事件吐出。</summary>
    public bool Flush(out SseEvent evt) => Dispatch(out evt);

    private void AppendData(string value)
    {
        if (_hasData) _data.Append('\n');
        _data.Append(value);
        _hasData = true;
    }

    private bool Dispatch(out SseEvent evt)
    {
        if (!_hasData)
        {
            // 只有 event: 没有 data: 时同样视为无事件（SSE 规范要求 data 才产生事件）
            _eventName = "";
            evt = default;
            return false;
        }

        evt = new SseEvent(_eventName, _data.ToString());
        _data.Clear();
        _eventName = "";
        _hasData = false;
        return true;
    }
}
