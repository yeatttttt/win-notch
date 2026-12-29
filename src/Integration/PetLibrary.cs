using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Media.Imaging;
using Windows.Graphics.Imaging;

namespace WinNotch.Integration;

// Sprite data stays in memory. No Codex sessions or browser storage.
internal sealed class PetLibrary
{
    internal sealed record Pet(string Name, ImageSource[] Frames, ImageSource[]? Wave = null,
        ImageSource[]? Jump = null, bool Extended = false, ImageSource[]? Compact = null);
    internal Pet Current { get; private set; } = new("Pixel", []);
    internal event Action? Changed;
    readonly string folder, preference;
    readonly bool useInstalled;
    string? selected;
    string? lastAvatar;
    bool loaded;

    // Only accept a short local ID, never a path from the configuration.
    static string? Avatar(string folder)
    {
        string path = Path.Combine(Path.GetDirectoryName(folder)!,"config.toml");
        if (!File.Exists(path) || new FileInfo(path).Length > 1024*1024) return null;
        bool desktop = false;
        foreach (var raw in File.ReadLines(path))
        {
            var line = raw.Trim();
            if (line.StartsWith('[')) desktop = line == "[desktop]";
            if (!desktop || !line.StartsWith("selected-avatar-id",StringComparison.Ordinal)) continue;
            var parts = line.Split('=',2);
            if (parts.Length != 2 || parts[0].Trim() != "selected-avatar-id") continue;
            var id = parts[1].Split('#')[0].Trim().Trim('"','\'');
            if (id.StartsWith("custom:",StringComparison.Ordinal)) id = id[7..];
            if (id.Length is > 0 and < 128 && id.All(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.')) return id;
        }
        return null;
    }
    // Serialise deliberate cycles with an automatic refresh already in flight.
    // Periodic checks still skip a busy decoder rather than queueing up.
    readonly System.Threading.SemaphoreSlim loadGate = new(1,1);
    int cycleRequested;
    readonly PetRefreshDemand refresh;
    internal void SetAutomaticRefresh(bool enabled) => refresh.SetEnabled(enabled);
    internal void SetViewVisible(object view,bool visible) => refresh.SetVisible(view,visible);
    internal void RefreshVisible() => refresh.Check();

    internal PetLibrary(string? root = null, string? settings = null)
    {
        refresh = new(() => { _ = Load(checkOnly:true); });
        useInstalled = root == null;
        folder = root ?? Path.Combine(Environment.GetEnvironmentVariable("CODEX_HOME") ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex"),"pets");
        preference = settings ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"WinNotch","pet.txt");
    }

    internal async Task Load(bool cycle = false, bool checkOnly = false)
    {
        if (cycle)
        {
            // Keep at most one deliberate request pending/running. Rapid
            // repeat clicks cannot leave a background queue of disk writes.
            if (System.Threading.Interlocked.CompareExchange(ref cycleRequested,1,0)!=0) return;
            await loadGate.WaitAsync();
        }
        else if (System.Threading.Volatile.Read(ref cycleRequested)!=0 || !loadGate.Wait(0)) return;
        try
        {
            var next = await Task.Run(async () =>
            {
                var files = new List<string>();
                string? previous = selected;
                string? avatar = null;
                try
                {
                    avatar = Avatar(folder);
                    if (checkOnly && loaded && avatar == lastAvatar)
                        return (id:selected,pet:Current,avatar);
                    if (File.Exists(preference) && new FileInfo(preference).Length < 1024)
                    {
                        var saved = File.ReadAllLines(preference);
                        if (saved.Length == 2 && saved[0] == (avatar ?? "")) previous ??= saved[1];
                    }
                    if (Directory.Exists(folder))
                        files.AddRange(Directory.EnumerateDirectories(folder).Where(p =>
                            !File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint) && File.Exists(Path.Combine(p,"pet.json")))
                            .OrderBy(p => p,StringComparer.OrdinalIgnoreCase));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                if (useInstalled && avatar != null && !files.Any(p =>
                    string.Equals(Path.GetFileName(p),avatar,StringComparison.OrdinalIgnoreCase)))
                {
                    try
                    {
                        var installed = await CodexPetAssets.Open(avatar);
                        if (installed != null) return (id:avatar,pet:installed,avatar);
                    }
                    catch (Exception e) { Trace.TraceWarning("Codex pet: {0}",e.GetType().Name); }
                }
                if (avatar != null && (!cycle || previous == null || loaded && avatar != lastAvatar))
                {
                    var match = files.Find(p => string.Equals(Path.GetFileName(p),avatar,StringComparison.OrdinalIgnoreCase));
                    if (match != null) previous = Path.GetFileName(match);
                    else if (avatar == "bsod") previous = "@blue";
                }
                if (avatar == "bsod") files.Add("@blue");
                files.Add("");
                int start = files.FindIndex(p => Path.GetFileName(p) == previous);
                if (start < 0) start = 0;
                else if (cycle) start++;
                for (int i = 0; i < files.Count; i++)
                {
                    string path = files[(i+start)%files.Count];
                    try
                    {
                        var pet = path switch { "" => new Pet("Pixel",[]), "@blue" => new Pet("Blue · WinNotch",[]), _ => await Read(path) };
                        var id = Path.GetFileName(path);
                        if (cycle)
                        {
                            try
                            {
                                Directory.CreateDirectory(Path.GetDirectoryName(preference)!);
                                File.WriteAllLines(preference,[avatar ?? "",id]);
                            }
                            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                        }
                        return (id,pet,avatar);
                    }
                    catch (Exception e) { Trace.TraceWarning("Pet unavailable: {0}",e.GetType().Name); }
                }
                return (id:"",pet:new Pet("Pixel",[]),avatar);
            });
            if (ReferenceEquals(next.pet,Current)) return;
            (selected,Current,lastAvatar) = next;
            loaded = true;
            Changed?.Invoke();
        }
        finally { if(cycle)System.Threading.Volatile.Write(ref cycleRequested,0); loadGate.Release(); }
    }

    static async Task<Pet> Read(string path)
    {
        static void Validate(string file, int maximum)
        {
            var info = new FileInfo(file);
            if (info.Attributes.HasFlag(FileAttributes.ReparsePoint) || info.Length > maximum) throw new InvalidDataException();
        }
        string manifest = Path.Combine(path,"pet.json");
        Validate(manifest,64 * 1024);
        using var doc = JsonDocument.Parse(File.ReadAllBytes(manifest));
        var root = doc.RootElement;
        string name = root.GetProperty("displayName").GetString() ?? "";
        string file = root.GetProperty("spritesheetPath").GetString() ?? "";
        if (name.Length is 0 or > 80 || file != Path.GetFileName(file) ||
            Path.GetExtension(file).ToLowerInvariant() is not (".webp" or ".png")) throw new InvalidDataException();
        string sheet = Path.Combine(path,file);
        Validate(sheet,32 * 1024 * 1024);
        using var stream = File.OpenRead(sheet);
        return await Decode(stream,name);
    }

    internal static async Task<Pet> Decode(Stream stream,string name)
    {
        using var input = stream.AsRandomAccessStream();
        var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(input);
        if (decoder.PixelWidth != 1536 || decoder.PixelHeight is not (1872 or 2288 or 3536)) throw new InvalidDataException();
        int count = decoder.PixelHeight == 3536 ? 4 : 6;
        var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            new BitmapTransform { Bounds = new BitmapBounds { Width = 192u * (uint)count, Height = 5*208 } },
            ExifOrientationMode.IgnoreExifOrientation,ColorManagementMode.DoNotColorManage);
        var bytes = pixels.DetachPixelData();
        int stride = count * 192 * 4;
        ImageSource[] Row(int row, int length)
        {
            var frames = new List<ImageSource>();
            for (int i = 0; i < length; i++)
            {
                var buffer = new byte[192*208*4];
                for (int y = 0; y < 208; y++)
                    Buffer.BlockCopy(bytes,(row*208+y)*stride+i*768,buffer,y*768,768);
                int alpha = 3;
                while (alpha < buffer.Length && buffer[alpha] == 0) alpha += 4;
                if (alpha >= buffer.Length) continue;
                var frame = BitmapSource.Create(192,208,96,96,PixelFormats.Pbgra32,null,buffer,768);
                frame.Freeze();
                frames.Add(frame);
            }
            return frames.ToArray();
        }
        var idle = Row(0,count);
        if (idle.Length == 0) throw new InvalidDataException();
        // Use the same visible rectangle for the entire loop so breathing does not shift the baseline.
        int left = 192, top = 208, right = -1, bottom = -1;
        for (int y = 0; y < 208; y++)
            for (int x = 0; x < count * 192; x++)
            {
                if (bytes[y * stride + x * 4 + 3] == 0) continue;
                int col = x % 192;
                left = Math.Min(left,col);
                right = Math.Max(right,col);
                top = Math.Min(top,y);
                bottom = Math.Max(bottom,y);
            }
        var bounds = new Int32Rect(left,top,right-left+1,bottom-top+1);
        var compact = Array.ConvertAll(idle, frame =>
        {
            var cropped = new CroppedBitmap((BitmapSource)frame,bounds);
            cropped.Freeze();
            return (ImageSource)cropped;
        });
        return new(name,idle,Row(3,4),Row(4,Math.Min(5,count)),count == 4,compact);
    }
}
