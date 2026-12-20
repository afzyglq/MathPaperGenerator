using MathPaperGenerator.Services.Ai;
using Xunit;

namespace MathPaperGenerator.Tests;

/// <summary>SSE 解析测试（支持 event: 行是支持 Anthropic 原生协议的前提）。</summary>
public class SseReaderTests
{
    private static List<SseEvent> FeedAll(params string[] lines)
    {
        var reader = new SseReader();
        var events = new List<SseEvent>();

        foreach (var line in lines)
        {
            if (reader.Feed(line, out var evt)) events.Add(evt);
        }

        if (reader.Flush(out var tail)) events.Add(tail);
        return events;
    }

    [Fact]
    public void 标准SSE_以空行分隔事件()
    {
        var events = FeedAll("data: {\"a\":1}", "", "data: {\"a\":2}", "");

        Assert.Equal(2, events.Count);
        Assert.Equal("{\"a\":1}", events[0].Data);
        Assert.Equal("{\"a\":2}", events[1].Data);
    }

    [Fact]
    public void 带event名的事件_应保留事件名()
    {
        var evt = Assert.Single(FeedAll("event: content_block_delta", "data: {\"x\":1}", ""));

        Assert.Equal("content_block_delta", evt.Name);
        Assert.Equal("{\"x\":1}", evt.Data);
    }

    [Fact]
    public void DONE标记_无需空行即可派发()
    {
        var evt = Assert.Single(FeedAll("data: [DONE]"));

        Assert.Equal("[DONE]", evt.Data);
    }

    [Fact]
    public void 注释行_被忽略()
    {
        var evt = Assert.Single(FeedAll(": keep-alive", "", "data: x", ""));

        Assert.Equal("x", evt.Data);
    }

    [Fact]
    public void 省略空行的服务端_新data会先派发上一条()
    {
        var events = FeedAll("data: a", "data: b", "");

        Assert.Equal(2, events.Count);
        Assert.Equal("a", events[0].Data);
        Assert.Equal("b", events[1].Data);
    }

    [Fact]
    public void 只有event没有data_不产生事件()
    {
        Assert.Empty(FeedAll("event: ping", ""));
    }

    [Fact]
    public void 流结束时_残留事件会被吐出()
    {
        var evt = Assert.Single(FeedAll("data: tail"));

        Assert.Equal("tail", evt.Data);
    }

    [Fact]
    public void 事件名不会串到下一条事件上()
    {
        var events = FeedAll("event: first", "data: 1", "", "data: 2", "");

        Assert.Equal(2, events.Count);
        Assert.Equal("first", events[0].Name);
        Assert.Equal("", events[1].Name);
    }

    [Fact]
    public void data冒号后的空格会被去掉()
    {
        var evt = Assert.Single(FeedAll("data:  {\"a\": 1}", ""));

        Assert.Equal("{\"a\": 1}", evt.Data);
    }
}
