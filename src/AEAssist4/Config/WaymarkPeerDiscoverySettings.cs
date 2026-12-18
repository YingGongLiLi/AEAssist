namespace AEAssist4.Config;

// 标点侧信道队友发现设置：支持总开关（关闭后不应答且禁止查询）与进本开圈自动查询开关。
public sealed class WaymarkPeerDiscoverySettings
{
    // 是否启用同队 AE 用户查询与自动应答（关闭后不应答他人查询，也不允许自己发起查询）。
    public bool Enabled { get; set; } = true;

    // 是否在进入副本且起始限制圈解除时自动发起一次队友查询（每次副本仅触发一次）。
    public bool AutoQueryOnDutyStart { get; set; } = true;
}
