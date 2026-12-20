using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using MathPaperGenerator.Services.Ai;

namespace MathPaperGenerator.Services;

/// <summary>
/// Windows 端的 API Key 保护实现：DPAPI（<see cref="ProtectedData"/>，按当前用户加密）。
///
/// <para>密钥的加解密是**平台相关**的：桌面用 DPAPI，Android 用 Keystore。
/// 内核只依赖 <see cref="IAiSecretProtector"/>，因此 AI 子系统的其余部分可以两端共用。</para>
///
/// <para>加密与解密都用 <see cref="DataProtectionScope.CurrentUser"/>：
/// 换一个 Windows 用户登录时密文无法解开（这是期望行为），
/// 此时 <see cref="Unprotect"/> 抛异常，由设置服务降级为"忽略该条凭据"并提示重新填写，
/// 而不是让整个配置读取失败。</para>
/// </summary>
internal sealed class DpapiSecretProtector : IAiSecretProtector
{
    public byte[] Protect(byte[] plain) =>
        ProtectedData.Protect(plain, optionalEntropy: null, DataProtectionScope.CurrentUser);

    public byte[] Unprotect(byte[] encrypted) =>
        ProtectedData.Unprotect(encrypted, optionalEntropy: null, DataProtectionScope.CurrentUser);
}

/// <summary>
/// 通过模块初始化器自动安装 DPAPI 保护器。
///
/// <para><b>为什么用模块初始化器而不是在 App.OnStartup 里显式赋值</b>：
/// 保护器必须在使用之前就位，而这个"之前"散布在若干入口（启动即恢复上次会话、
/// 测试直接调用设置服务等）。模块初始化器由运行时在**本程序集的任何代码执行前**运行，
/// 因此不存在"某条入口忘了安装"的可能 —— 这正是本类要防的失败模式。</para>
///
/// <para>它必须留在桌面工程里：手机端没有 DPAPI，将改用 Android Keystore，
/// 并在自己的启动路径里赋值。</para>
/// </summary>
internal static class DpapiSecretProtectorInstaller
{
    [ModuleInitializer]
    internal static void Install() => AiSecretProtection.Current ??= new DpapiSecretProtector();
}
