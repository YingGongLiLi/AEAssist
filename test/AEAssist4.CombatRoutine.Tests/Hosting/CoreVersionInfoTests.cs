using AEAssist4.Framework;
using Xunit;

namespace AEAssist4.CombatRoutine.Tests.Hosting;

// 版本显示由本次实际加载的 Core 决定，不取启动器的程序集版本。
public sealed class CoreVersionInfoTests
{
    [Theory]
    [InlineData(true, "1.0.2", "v1.0.3 Debug · 2026-12-13")]
    [InlineData(false, "1.0.2", "v1.0.2 · 2026-12-13")]
    [InlineData(false, null, "v1.0.3 · 2026-12-13")]
    public void HeaderCombinesSelectedVersionAndCoreBuildDate(bool debug, string? installed, string expected)
        => Assert.Equal(expected, CoreVersionInfo.Format("1.0.3", installed, debug, "2026-12-13"));

    [Fact]
    public void HeaderKeepsPvpSuffixForDisplayWhileVersionNumberStaysNumeric()
    {
        Assert.Equal("v1.0.8-pvp · 2026-12-18", CoreVersionInfo.Format("1.0.8-pvp", null, false, "2026-12-18"));
        Assert.Equal("v1.0.8-pvp Debug · 2026-12-18", CoreVersionInfo.Format("1.0.8-pvp", null, true, "2026-12-18"));
        Assert.Equal("1.0.8", CoreVersionInfo.Numeric("1.0.8-pvp"));
        Assert.Equal("1.0.8", CoreVersionInfo.Numeric("1.0.8"));
    }

    [Fact]
    public void LocalCoreHasStampedVersionAndDate()
    {
        var header = CoreVersionInfo.Create(null).DisplayText;
#if DEBUG
        Assert.Matches(@"^v\d+\.\d+\.\d+(-pvp)? Debug · \d{4}-\d{2}-\d{2}$", header);
#else
        Assert.Matches(@"^v\d+\.\d+\.\d+(-pvp)? · \d{4}-\d{2}-\d{2}$", header);
#endif
    }
}
