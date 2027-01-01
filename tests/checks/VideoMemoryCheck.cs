using WinNotch.Integration;
using WinNotch.Widgets;

internal static class VideoMemoryCheck
{
    internal static void Run()
    {
        const ulong GiB=1UL<<30;
        const string gpu="luid_0x00000000_0x0000001a_phys_0";
        const string second="luid_0x00000000_0x0000002b_phys_0";
        static void Check(bool success,string label)
        {
            if(!success)throw new Exception("VRAM "+label);
            Console.WriteLine("OK VRAM "+label);
        }
        var adapter=new VideoMemory.Adapter(0,0x1a,16*GiB);
        var other=new VideoMemory.Adapter(0,0x2b,8*GiB);
        var software=new VideoMemory.Adapter(0,0x2b,99*GiB,true);
        Check(VideoMemory.Combine([new(gpu,3*GiB),new("_Total",3*GiB)],[adapter])==new VideoMemory.Usage(3*GiB,16*GiB),
            "64-bit dedicated capacity and no _Total double-count");
        Check(VideoMemory.Combine([new(gpu,3*GiB),new(second,GiB)],[adapter,other])==new VideoMemory.Usage(4*GiB,24*GiB),
            "two matched physical adapters");
        Check(VideoMemory.Combine([new(gpu,3*GiB),new(second,GiB)],[adapter,software])==new VideoMemory.Usage(3*GiB,16*GiB),
            "software adapter excluded");
        Check(VideoMemory.Combine([new(gpu,0)],[adapter])==new VideoMemory.Usage(0,16*GiB),"zero use is not missing");
        Check(VideoMemory.Combine([new(gpu,3*GiB)],[])==new VideoMemory.Usage(3*GiB,null),"missing DXGI capacity");
        Check(VideoMemory.Combine([new(gpu,3*GiB)],[adapter,other])==new VideoMemory.Usage(3*GiB,null),"incomplete PDH scope");
        Check(VideoMemory.Combine([new(gpu,3*GiB),new(second,GiB)],[adapter])==new VideoMemory.Usage(4*GiB,null),"unmatched driver scope");
        Check(VideoMemory.Combine([new(gpu,3*GiB),new(gpu.Replace("phys_0","phys_1"),GiB)],[adapter])==new VideoMemory.Usage(4*GiB,null),
            "linked physical nodes not assigned fabricated denominator");
        Check(VideoMemory.Combine([new(gpu,3*GiB),new(second,null)],[adapter,other])==new VideoMemory.Usage(3*GiB,null),"invalid counter suppresses percentage");
        Check(VideoMemory.Combine([new(gpu,17*GiB)],[adapter])==new VideoMemory.Usage(17*GiB,null),"inconsistent used vs total suppressed");
        Check(VideoMemory.Combine([new(gpu,0)],[adapter with{Capacity=0}])==new VideoMemory.Usage(0,null),"zero capacity unknown");
        Check(PerformancePage.FormatVram(3*GiB,16*GiB).Contains(" / ")&&
            !PerformancePage.FormatVram(3*GiB,null).Contains(" / ")&&PerformancePage.FormatVram(null,16*GiB)=="—","known, used-only, unavailable labels");
    }
}

