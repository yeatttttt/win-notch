using System.Linq;
using WinNotch.Settings;
using WinNotch.Widgets;

namespace WinNotch.Integration;

// One local-feed decision for the existing LiveData dispatcher; a hidden game
// has no game demand. Ordinary background history policy is independent.
internal readonly record struct GameOverlayDemand(GameMetrics SampleMetrics,bool NormalDetails,bool VideoMemory,bool Charge)
{
    internal const GameMetrics Basic=GameMetrics.Cpu|GameMetrics.Gpu|GameMetrics.Ram;
    internal const GameMetrics SampleMask=Basic|GameMetrics.Clock;
    internal static GameOverlayDemand For(bool normalHistory,bool active,GameMetrics requested,bool normalCharge,int batteryThreshold)
    {
        var game=active?requested&GameMetrics.All:GameMetrics.None;
        return new((normalHistory?Basic:GameMetrics.None)|(game&SampleMask),normalHistory,
            game.HasFlag(GameMetrics.Vram),active&&(normalCharge||(game.HasFlag(GameMetrics.Battery)&&batteryThreshold>0)));
    }
    internal static GameMetrics Visible(bool visible,bool gaming,bool expanded,bool sliding,bool wantsVisible,GameMetrics requested)=>
        visible&&gaming&&!expanded&&!sliding&&wantsVisible?requested&GameMetrics.All:GameMetrics.None;
    internal static bool OutsideObserver(bool visible,bool sliding,bool changing,bool gaming,bool expanded,bool preview)=>
        visible&&!sliding&&!changing&&!gaming&&expanded&&!preview;
}

// Actual values only. A null means unavailable, not zero. Nothing here contains
// a process name or alternate GPU/FPS estimate. Consumers never collect data.
internal readonly record struct GameOverlaySnapshot(GameMetrics Metrics,PerformanceSample.Values Load,
    VideoMemory.Usage VerifiedVram,PeripheralCharge.Reading? LowBattery,bool BatteryKnown)
{
    static double? Percent(double? value)=>value is double p&&double.IsFinite(p)&&p>=0&&p<=100?p:null;
    internal GameOverlaySnapshot WithLoad(PerformanceSample.Values sample)=>this with {Load=new(
        Metrics.HasFlag(GameMetrics.Cpu)?Percent(sample.Cpu):null,
        Metrics.HasFlag(GameMetrics.Gpu)?Percent(sample.Gpu):null,
        Metrics.HasFlag(GameMetrics.Ram)?Percent(sample.Ram):null,
        Metrics.HasFlag(GameMetrics.Clock)&&sample.Mhz is >0?sample.Mhz:null)};
    internal GameOverlaySnapshot WithVram(VideoMemory.Usage single)=>this with {VerifiedVram=
        Metrics.HasFlag(GameMetrics.Vram)&&single.Used is ulong used&&single.Total is ulong total&&total>0&&used<=total?single:default};
    internal GameOverlaySnapshot WithBatteries(PeripheralCharge.Reading[]? observed,int threshold)
    {
        if(!Metrics.HasFlag(GameMetrics.Battery)||threshold<=0||observed==null)return this with {LowBattery=null,BatteryKnown=false};
        var valid=observed.Where(d=>d.Level is >=0 and <=100).ToArray();
        var low=PeripheralCharge.Low(valid,threshold);
        return this with {LowBattery=low.Length>0?low[0]:null,BatteryKnown=valid.Length>0};
    }
}
