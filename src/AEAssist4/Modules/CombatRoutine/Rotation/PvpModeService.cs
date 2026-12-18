using AEAssist4.Framework.Di;
using AEAssist4.Framework.Log;
using AEAssist4.Framework.MemApi;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace AEAssist4.CombatRoutine;

// PvP 模式检测：插件加载启动后立即按当前区域判定一次；区域切换（TerritoryChanged / EnterPvP / LeavePvP）时重新检测；
// 每帧由 RotationManager.ProcessFrameRequests 调用 Refresh 兜底。当前区域处于 PvP 区域即切换为 PvP 模式。
[Service]
public sealed class PvpModeService : IDisposable
{
    private const string RecapStoreFolder = "PvpRecap";
    private const string RecapStoreFileName = "last-pvp-recap.md";
    private readonly IMemApiDuty _duty;
    private readonly IClientState? _clientState;
    private readonly string? _recapStorePath;
    private bool _isPvpMode;
    private bool _disposed;

    public PvpModeService(IMemApiDuty duty, IClientState? clientState = null, IDalamudPluginInterface? pluginInterface = null)
    {
        _duty = duty;
        _clientState = clientState;
        _recapStorePath = TryResolveRecapStorePath(pluginInterface);
        LastPvpRecapMarkdown = TryLoadRecap(_recapStorePath);
        if (_clientState is not null)
        {
            _clientState.TerritoryChanged += OnTerritoryChanged;
            _clientState.EnterPvP += OnPvpBoundaryChanged;
            _clientState.LeavePvP += OnPvpBoundaryChanged;
            _clientState.Login += OnPvpBoundaryChanged;
        }

        // 加载/启动后先检测当前区域：若已在 PvP 区域则直接进入 PvP 模式，不等首次区域切换事件。
        _isPvpMode = TryReadPvP(out var initialPvp) && initialPvp;
        if (_isPvpMode)
            CoreLogger.Info("PvP mode enabled on startup: current area is a PvP area.");
    }

    /// <summary>当前是否处于 PvP 模式（加载启动检测、区域切换事件与每帧 Refresh 共同维护）。</summary>
    public bool IsPvpMode => _isPvpMode;

    /// <summary>
    /// 最近一次离开 PvP 模式时留存的上一场 PvP 复盘 Markdown：切回 PvE 后当前 ACR 换成 PvE 包且 PvP ACR 在 PvE 列表不显示，
    /// 但宿主总览仍要让用户打开「PvP 复盘」页复制这份复盘给 AI。没有留存时为空串。
    /// </summary>
    public string LastPvpRecapMarkdown { get; private set; } = string.Empty;

    /// <summary>离开 PvP 模式前缓存当前 PvP ACR 的复盘文本，并落盘以便重载/重启后在 PvE 仍可复制；空复盘不覆盖上一次有效留存。</summary>
    public void RememberPvpRecap(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
            return;
        LastPvpRecapMarkdown = markdown;
        TrySaveRecap(_recapStorePath, markdown);
    }

    private static string? TryResolveRecapStorePath(IDalamudPluginInterface? pluginInterface)
    {
        if (pluginInterface is null)
            return null;
        try
        {
            var configDir = pluginInterface.GetPluginConfigDirectory();
            return string.IsNullOrWhiteSpace(configDir)
                ? null
                : Path.Combine(configDir, RecapStoreFolder, RecapStoreFileName);
        }
        catch (Exception ex)
        {
            CoreLogger.Warning($"PvP recap store path unavailable: {ex.Message}");
            return null;
        }
    }

    private static string TryLoadRecap(string? path)
    {
        if (path is null || !File.Exists(path))
            return string.Empty;
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            CoreLogger.Warning($"Failed to read stored PvP recap: {ex.Message}");
            return string.Empty;
        }
    }

    private static void TrySaveRecap(string? path, string markdown)
    {
        if (path is null)
            return;
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllText(path, markdown);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            CoreLogger.Warning($"Failed to persist PvP recap: {ex.Message}");
        }
    }

    /// <summary>模式切换时触发：参数为切换后的模式（true = PvP）。</summary>
    public event Action<bool>? ModeChanged;

    /// <summary>重新检测当前区域是否为 PvP 区域，并在状态变化时记录日志与触发 <see cref="ModeChanged"/>。</summary>
    public bool Refresh()
    {
        if (_disposed)
            return _isPvpMode;
        if (!TryReadPvP(out var isPvp))
            return _isPvpMode;
        if (isPvp == _isPvpMode)
            return _isPvpMode;
        _isPvpMode = isPvp;
        CoreLogger.Info(isPvp
            ? "PvP mode enabled: entered a PvP area."
            : "PvP mode disabled: left the PvP area.");
        ModeChanged?.Invoke(isPvp);
        return isPvp;
    }

    // 无头测试或游戏地址尚未解析时 IsInPvPArea 会抛异常：读取失败按"未变化"处理，不打断启动与每帧流程。
    private bool TryReadPvP(out bool isPvp)
    {
        try
        {
            isPvp = _duty.IsPvP();
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or TypeInitializationException or DllNotFoundException or EntryPointNotFoundException)
        {
            isPvp = false;
            return false;
        }
    }

    private void OnTerritoryChanged(uint territoryId) => Refresh();

    private void OnPvpBoundaryChanged() => Refresh();

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (_clientState is null)
            return;
        _clientState.TerritoryChanged -= OnTerritoryChanged;
        _clientState.EnterPvP -= OnPvpBoundaryChanged;
        _clientState.LeavePvP -= OnPvpBoundaryChanged;
        _clientState.Login -= OnPvpBoundaryChanged;
    }
}
