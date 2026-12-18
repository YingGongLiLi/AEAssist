using AEAssist4.CombatRoutine.Contracts;

namespace AEAssist4.Framework.Windows;

// 浮层上的一个项被画成哪一类。开关要画两态、动作只派发一次、下拉给有限选项一次点选；
// 其余值类控件（滑块、输入框、列表）没有"按一下有确定后果"的语义，浮层上不画。
public enum OverlayItemRenderKind : byte
{
    /// <summary>开关：画成两态按钮，点一下取反。</summary>
    Toggle,
    /// <summary>动作：点一下派发一次（`Button` 控件与全部热键）。</summary>
    Action,
    /// <summary>下拉：画成当前选项按钮，点开后列出全部候选项（`Select` 控件）。</summary>
    Select,
    /// <summary>不画：值类控件中不适合浮层呈现的成员（滑块 / 文本框 / 整数 / 列表）。</summary>
    Omitted
}

// UiControlKind → 浮层渲染类别纯函数。
internal static class OverlayItemKind
{
    // 显式穷举全部 UiControlKind（不使用 _ 兜底），新增未分类控件时在构建期及时抛异常暴露，而非静默遗漏。
    internal static OverlayItemRenderKind Classify(UiControlKind kind)
    {
        switch (kind)
        {
            case UiControlKind.Toggle:
                return OverlayItemRenderKind.Toggle;
            case UiControlKind.Button:
                return OverlayItemRenderKind.Action;
            case UiControlKind.Select:
                return OverlayItemRenderKind.Select;
            // 其余值类控件：没有"按一下有确定后果"的语义，浮层上静默不画（值在面板上改）。
            case UiControlKind.Slider:
            case UiControlKind.Text:
            case UiControlKind.Integer:
            case UiControlKind.OrderedUniqueList:
            case UiControlKind.StructuredList:
                return OverlayItemRenderKind.Omitted;
            default:
                throw new ArgumentOutOfRangeException(nameof(kind), kind,
                    "Unknown UiControlKind: classify it before drawing it on the overlay.");
        }
    }
}
