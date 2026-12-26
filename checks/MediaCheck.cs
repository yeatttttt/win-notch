using System.IO;
using System.Windows.Threading;
using Windows.Media;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage.Streams;
using WinNotch.Media;

internal static class MediaCheck
{
    static async Task Until(Func<bool> ready, string name)
    {
        for(int i=0; i<100; i++)
        {
            if (ready()) { Console.WriteLine("OK " + name); return; }
            await Task.Delay(80);
        }
        throw new Exception("Timeout " + name);
    }

    public static async Task Run()
    {
        using var service = new MediaService(Dispatcher.CurrentDispatcher);
        Track current = new();
        string title = Guid.NewGuid().ToString();
        service.Changed += value => current = value;
        service.Start();
        using var audio = new WinNotch.Audio.AudioService(Dispatcher.CurrentDispatcher);
        bool hasVolume = false;
        audio.Changed += v => hasVolume = v.Available && v.Level is >=0 and <=1;
        audio.Start();
        audio.Listen(true);
        using var player = new MediaPlayer();
        using var mem = new MemoryStream();
        using var writer = new BinaryWriter(mem);
        const int size = 44100 * 2 * 60;
        writer.Write("RIFF"u8); writer.Write(36 + size); writer.Write("WAVEfmt "u8);
        writer.Write(16); writer.Write((short)1); writer.Write((short)1); writer.Write(44100);
        writer.Write(88200); writer.Write((short)2); writer.Write((short)16);
        writer.Write("data"u8); writer.Write(size); writer.Write(new byte[size]); mem.Position = 0;
        using var stream = mem.AsRandomAccessStream();
        using var source = MediaSource.CreateFromStream(stream,"audio/wav");
        var item = new MediaPlaybackItem(source);
        var props = item.GetDisplayProperties();
        props.Type = MediaPlaybackType.Music;
        props.MusicProperties.Title = title;
        props.MusicProperties.Artist = "WinNotch checks";
        using var art = new MemoryStream();
        using (var icon = new System.Drawing.Icon(Path.Combine("src", "WinNotch.ico"),64,64))
        using (var bmp = icon.ToBitmap()) bmp.Save(art,System.Drawing.Imaging.ImageFormat.Png);
        Directory.CreateDirectory("artifacts");
        var png = Path.GetFullPath("artifacts/cover-test.png");
        await File.WriteAllBytesAsync(png,art.ToArray());
        var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(png);
        props.Thumbnail = RandomAccessStreamReference.CreateFromFile(file);
        item.ApplyDisplayProperties(props);
        using var second = new MemoryStream(mem.ToArray());
        using var stream2 = second.AsRandomAccessStream();
        using var source2 = MediaSource.CreateFromStream(stream2, "audio/wav");
        var other = new MediaPlaybackItem(source2);
        var otherProps = other.GetDisplayProperties();
        otherProps.Type = MediaPlaybackType.Music;
        otherProps.MusicProperties.Title = title + " next";
        other.ApplyDisplayProperties(otherProps);
        var list = new MediaPlaybackList();
        list.Items.Add(item);
        list.Items.Add(other);
        player.Source = list;
        player.MediaFailed += (_,e) => Console.WriteLine(e.Error);
        player.Play();
        try
        {
            await Until(() => current.Title == title && current.Playing && current.Artist == "WinNotch checks", "GSMTC metadata + playing");
            await Until(() => current.Art is { IsFrozen:true }, "GSMTC cover");
            await Until(() => hasVolume, "endpoint volume read");
            await Until(() => audio.Receiving, "WASAPI data");
            audio.Listen(false);
            await Task.Delay(400);
            await Until(() => !audio.Receiving, "WASAPI stopped");
            audio.Listen(true);
            await Until(() => audio.Receiving, "WASAPI restarted");
            if (await service.Send(Command.Next,-1)) throw new Exception("Stale session accepted");
            await Until(() => current.Next && current.Title == title, "next available");
            var id = current.SessionId;
            if (!await service.Send(Command.Next,id)) throw new Exception("next rejected");
            await Until(() => current.Title == title + " next" && list.CurrentItemIndex == 1, "next");
            await Until(() => current.Previous, "previous available");
            if (current.Title != title + " next") throw new Exception("unexpected session");
            if (!await service.Send(Command.Previous,current.SessionId)) throw new Exception("previous rejected");
            await Until(() => current.Title == title && list.CurrentItemIndex == 0, "previous");
            await Until(() => current.Seek, "seek available");
            if (current.Title != title) throw new Exception("unexpected session");
            id = current.SessionId;
            if (!await service.Send(Command.Seek,id,.5)) throw new Exception("seek rejected");
            await Until(() => player.PlaybackSession.Position.TotalSeconds >= 29, "seek");
            if (!await service.Send(Command.Toggle,id)) throw new Exception("pause rejected");
            await Until(() => player.PlaybackSession.PlaybackState == MediaPlaybackState.Paused && current.Title == title &&
                !current.Playing && current.Toggle, "pause + resume available");
            if (id != current.SessionId) Console.WriteLine("GSMTC changed session on pause");
            id = current.SessionId;
            if (!await service.Send(Command.Toggle,id)) throw new Exception("play rejected");
            await Until(() => player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing, "resume");
        }
        finally { player.Pause(); player.Source = null; }
    }
}
