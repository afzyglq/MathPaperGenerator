using System.Net;
using System.Net.Sockets;

namespace MathPaperGenerator.Services.Ai;

/// <summary>
/// 端点安全校验。聊天请求与模型清单请求都必须先过这一关。
/// <para>
/// 规则：允许 HTTPS 任意地址；允许 HTTP 且目标为<b>本机 / 内网</b>地址
/// （本地代理、Ollama / llama.cpp、内网推理服务等场景，流量不离开本机或局域网，
/// 用户通常也无法为这些服务配置证书）；拒绝 HTTP 且目标是公网地址。
/// </para>
/// <para>
/// 这段逻辑原先内联在 <c>AiService</c> 里，现提取为共享组件，
/// 供聊天、模型清单、用户自定义厂商地址三处复用，避免出现多份实现而逐渐分歧。
/// </para>
/// </summary>
public static class EndpointSecurity
{
    /// <summary>公网端点使用明文 HTTP 时给出的统一错误提示。</summary>
    public const string InsecureEndpointMessage =
        "为保护 API Key 不被明文传输，公网端点必须使用 HTTPS（本机 / 内网地址允许 HTTP）";

    /// <summary>端点格式非法的统一错误提示。</summary>
    public const string InvalidEndpointMessage =
        "API 端点格式无效，请填写完整 URL（如 https://api.deepseek.com/chat/completions）";

    /// <summary>
    /// 校验端点是否可用于携带密钥的请求。
    /// 失败时返回 <c>false</c> 并通过 <paramref name="error"/> 给出可读的中文原因。
    /// </summary>
    public static bool TryValidate(string? endpoint, out string error)
    {
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            error = "未配置 API 端点";
            return false;
        }

        if (!Uri.TryCreate(endpoint.Trim(), UriKind.Absolute, out var uri))
        {
            error = InvalidEndpointMessage;
            return false;
        }

        if (!IsSecure(uri))
        {
            error = InsecureEndpointMessage;
            return false;
        }

        error = "";
        return true;
    }

    /// <summary>判断 URI 是否允许携带密钥（HTTPS，或指向本机/内网的 HTTP）。</summary>
    public static bool IsSecure(Uri uri)
    {
        if (uri == null) return false;
        if (uri.Scheme == Uri.UriSchemeHttps) return true;
        if (uri.Scheme != Uri.UriSchemeHttp) return false;

        return uri.IsLoopback || IsPrivateHost(uri.Host);
    }

    /// <summary>判断主机名是否为本机 / 内网地址。</summary>
    public static bool IsPrivateHost(string? host)
    {
        if (string.IsNullOrEmpty(host)) return false;
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return true;
        if (host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)) return true;

        if (!IPAddress.TryParse(host, out var ip)) return false;

        var bytes = ip.GetAddressBytes();
        if (ip.AddressFamily == AddressFamily.InterNetwork && bytes.Length == 4)
        {
            // 10.0.0.0/8、172.16.0.0/12、192.168.0.0/16、127.0.0.0/8、169.254.0.0/16
            if (bytes[0] == 10) return true;
            if (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) return true;
            if (bytes[0] == 192 && bytes[1] == 168) return true;
            if (bytes[0] == 127) return true;
            if (bytes[0] == 169 && bytes[1] == 254) return true;
        }
        else if (ip.AddressFamily == AddressFamily.InterNetworkV6 && bytes.Length == 16)
        {
            if (IPAddress.IPv6Loopback.Equals(ip)) return true;
            if (ip.IsIPv6LinkLocal) return true;
            if ((bytes[0] & 0xFE) == 0xFC) return true; // fc00::/7 唯一本地地址
        }

        return false;
    }
}
