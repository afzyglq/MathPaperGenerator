namespace MathPaperGenerator.Services.Ai;

/// <summary>
/// API Key 的本地加密/解密（**平台相关**，由各端实现）。
///
/// <para>桌面端用 Windows DPAPI（<c>ProtectedData</c>，按当前用户加密）；
/// 手机端用 Android Keystore 或等价机制。内核只依赖这个接口，
/// 因此不再被 Windows 专属 API 锁住。</para>
/// </summary>
public interface IAiSecretProtector
{
    byte[] Protect(byte[] plain);

    byte[] Unprotect(byte[] encrypted);
}

/// <summary>
/// 当前生效的密钥保护器（**必须在启动时安装，否则读取/保存设置会直接失败**）。
///
/// <para><b>为什么默认是 null 而不是"不加密直存"</b>：如果没装保护器时退化成明文存储，
/// 用户界面上一切正常，但磁盘上会静静多出一个装着 API Key 的明文文件 ——
/// 这类"看起来没坏、实际更危险"的降级是本项目一贯要避免的。
/// 因此这里选择**响亮地失败**：读取/保存 AI 设置时抛出带明确指引的异常，
/// 让问题在开发阶段就暴露，而不是变成用户机器上的静默泄露。</para>
/// </summary>
public static class AiSecretProtection
{
    /// <summary>由平台层在启动时赋值（桌面端见 <c>DpapiSecretProtector</c>）。</summary>
    public static IAiSecretProtector? Current { get; set; }

    /// <summary>
    /// 取得保护器；未安装时抛出可诊断的异常。
    /// </summary>
    /// <exception cref="InvalidOperationException">平台层没有安装密钥保护实现。</exception>
    public static IAiSecretProtector Require() =>
        Current ?? throw new InvalidOperationException(
            "尚未安装 API Key 保护实现（IAiSecretProtector）。"
            + "各端必须在启动时安装：桌面端由 DpapiSecretProtector 通过模块初始化器自动安装，"
            + "手机端需在应用启动时用 Android Keystore 实现并赋值给 AiSecretProtection.Current。");
}
