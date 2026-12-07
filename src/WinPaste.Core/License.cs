namespace WinPaste.Core;

public enum Edition
{
    Free,
    Pro
}

/// <summary>
/// 授权状态。现在恒为 Free 且不启用任何限制，
/// 将来接入激活码时只需要改这里，界面和业务代码不用动。
/// </summary>
public static class License
{
    /// <summary>当前版本。接入激活码后由验签结果决定。</summary>
    public static Edition Current { get; private set; } = Edition.Free;

    /// <summary>
    /// 是否真的执行限制。现在是 false —— 全功能免费，
    /// 避免"半成品就开始收费"的口碑风险。
    /// </summary>
    public static bool Enforced { get; private set; }

    /// <summary>历史条数上限。未启用限制时一律用服务层的大值。</summary>
    public static int HistoryLimit => !Enforced ? int.MaxValue : Current == Edition.Pro ? int.MaxValue : 100;

    public static string Describe() => Enforced
        ? (Current == Edition.Pro ? "已激活" : "免费版")
        : "免费全功能";
}
