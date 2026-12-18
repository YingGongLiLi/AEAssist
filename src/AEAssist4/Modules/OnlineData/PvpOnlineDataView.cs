using AEAssist4.Framework.MemApi;
using AEAssist4.Framework.OnlineData;
using AEAssist4.Framework.Services;
using AEAssist4.ImGuiEx.Controls;
using AEAssist4.ImGuiEx.Layout;
using AEAssist4.ImGuiEx.Primitives;

namespace AEAssist4.OnlineData;

// PvP 在线数据视图：全部 PvP 状态（减伤/护盾/免控/无敌合并）与各分类名单、控制状态。
// 仅在 PvP 模式的 ACR 总览「PvP 在线数据」页出现，主设置界面的在线数据中心不再展示任何 PvP 内容。
// 内置名单不联网同步：只显示来源标记，不提供 GitHub 链接与刷新按钮。
internal sealed class PvpOnlineDataView(OnlineDataCenter dataCenter, IMemApiData data)
{
    private readonly OnlineDataListView _statuses = new(data.GetStatusName, showStatuses: true);
    private int _source;

    public void Draw()
    {
        UiBanner.Info(App.Loc("online_data.pvp_hint")); // PvP 数据说明
        UiLayout.Spacer();

        string[] labels =
        [
            App.Loc("online_data.pvp_all"), // 全部 PvP 状态
            App.Loc("online_data.pvp_damage_reduction"), // 减伤
            App.Loc("online_data.pvp_barrier"), // 护盾
            App.Loc("online_data.pvp_control_immunity"), // 免控
            App.Loc("online_data.pvp_invincible"), // 无敌 / 免死
            App.Loc("online_data.pvp_control_status") // 控制状态
        ];
        _source = DrawSourcePicker("##PvpOnlineDataSource", labels, Math.Clamp(_source, 0, labels.Length - 1));

        StatusBadge.Info(App.Loc("online_data.builtin_status")); // 内置名单
        switch (_source)
        {
            case 1:
                _statuses.Draw("BuiltinPvpDamageReduction", dataCenter.PvpDamageReductionStatus);
                break;
            case 2:
                _statuses.Draw("BuiltinPvpBarrier", dataCenter.PvpBarrierStatus);
                break;
            case 3:
                _statuses.Draw("BuiltinPvpControlImmunity", dataCenter.PvpControlImmunityStatus);
                break;
            case 4:
                _statuses.Draw("BuiltinPvpInvincible", dataCenter.PvpInvincibleStatus);
                break;
            case 5:
                _statuses.Draw("BuiltinPvpControl", dataCenter.PvpControlStatus);
                break;
            default:
                _statuses.Draw("BuiltinPvpStatus", dataCenter.PvpStatus);
                break;
        }
    }

    private static int DrawSourcePicker(string id, string[] options, int selected)
    {
        UiLayout.Width(160, () =>
        {
            UiSelect.Combo(id, options[selected], () =>
            {
                for (var i = 0; i < options.Length; i++)
                    if (UiSelect.Selectable(options[i], i == selected))
                        selected = i;
            });
        });
        return selected;
    }
}
