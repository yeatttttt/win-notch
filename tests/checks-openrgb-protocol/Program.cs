using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using WinNotch.Integration;

// Standalone pure fixture suite. Only in-memory vectors; no network, hardware,
// live WinNotch route, OpenRGB installation, or outside packages are used.
static class Program
{
    static int checks;
    static void Check(bool fact, string title)
    {
        if (!fact) throw new InvalidOperationException(title);
        checks++;
    }

    static byte[] Frame(uint type, uint index, ReadOnlySpan<byte> body)
    {
        using var s = new MemoryStream();
        using var w = new BinaryWriter(s);
        w.Write(new byte[] { 0x4f, 0x52, 0x47, 0x42 });
        w.Write(index); w.Write(type); w.Write((uint)body.Length); w.Write(body);
        return s.ToArray();
    }
    static byte[] Word(uint value)
    {
        byte[] b = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(b, value);
        return b;
    }
    static byte[] VersionPacket(uint version) => Frame(40, 0, Word(version));
    static OpenRgbVersion Negotiated(uint peer)
    {
        Check(OpenRgbProtocol.ParseVersion(VersionPacket(peer), out var version) == OpenRgbReadStatus.Observed,
            $"Negotiate peer {peer}");
        return version;
    }
    static void WriteText(BinaryWriter w, string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        w.Write(checked((ushort)(bytes.Length + 1))); w.Write(bytes); w.Write((byte)0);
    }

    sealed record Fixture(byte[] Packet, Dictionary<string,int> Offsets)
    {
        internal byte[] ChangeU32(string name, uint value)
        {
            byte[] copy = (byte[])Packet.Clone();
            BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(Offsets[name],4), value);
            return copy;
        }
        internal byte[] ChangeU16(string name, ushort value)
        {
            byte[] copy = (byte[])Packet.Clone();
            BinaryPrimitives.WriteUInt16LittleEndian(copy.AsSpan(Offsets[name],2), value);
            return copy;
        }
        internal byte[] ChangeByte(string name, byte value)
        {
            byte[] copy = (byte[])Packet.Clone();
            copy[Offsets[name]] = value;
            return copy;
        }
    }

    // From factual public protocol field shapes, not upstream code or captured
    // real packets. The values and device labels are entirely synthetic.
    static Fixture Device(uint version, uint index = 1, bool hidden = false)
    {
        using var s = new MemoryStream();
        using var w = new BinaryWriter(s);
        var offsets = new Dictionary<string,int>();
        void Mark(string name) => offsets.Add(name, checked((int)s.Position + 16));
        Mark("dataSize"); w.Write(0u);
        Mark("type"); w.Write(4); // LED strip
        Mark("nameLength"); WriteText(w, "Example Strip");
        offsets.Add("nameByte", offsets["nameLength"] + 2);
        offsets.Add("nameTerminator", offsets["nameByte"] + Encoding.UTF8.GetByteCount("Example Strip"));
        WriteText(w, "Example Vendor");
        WriteText(w, "Synthetic description");
        WriteText(w, "Synthetic version");
        WriteText(w, "PRIVATE-SERIAL-TEST");
        WriteText(w, "PRIVATE-LOCATION-TEST");
        Mark("modeCount"); w.Write((ushort)2);
        Mark("activeMode"); w.Write(0);
        WriteText(w, "Direct");
        w.Write(1234); // implementation-specific value; never projected
        Mark("modeFlags"); w.Write(0x30u); // brightness + per-LED
        w.Write(10u); w.Write(1u); // inverted speed domain permitted
        Mark("brightnessMin"); w.Write(0u);
        Mark("brightnessMax"); w.Write(100u);
        w.Write(0u); w.Write(0u);
        w.Write(6u);
        Mark("brightness"); w.Write(75u);
        w.Write(0u);
        Mark("colorMode"); w.Write(1u); // per-LED
        Mark("modeColors"); w.Write((ushort)0);
        WriteText(w, "Static");
        w.Write(5678);
        w.Write(0x40u); // mode-specific colors, no brightness
        w.Write(0u); w.Write(0u);
        w.Write(0u); w.Write(0u);
        w.Write(1u); w.Write(1u);
        w.Write(0u); w.Write(0u); w.Write(0u);
        w.Write(2u); w.Write((ushort)1); w.Write(0x00ff0000u);
        Mark("zoneCount"); w.Write((ushort)1);
        WriteText(w, "Example zone"); w.Write(2); // matrix
        w.Write(2u); w.Write(2u);
        Mark("zoneLeds"); w.Write(2u);
        Mark("matrixLength"); w.Write((ushort)16);
        Mark("matrixHeight"); w.Write(1u); w.Write(2u);
        Mark("matrixIndex"); w.Write(0u); w.Write(1u);
        if (version >= 4)
        {
            Mark("segments"); w.Write((ushort)1);
            WriteText(w, "Example segment"); w.Write(1);
            Mark("segmentStart"); w.Write(0u); w.Write(2u);
        }
        if (version >= 5) { Mark("zoneFlags"); w.Write(0u); }
        Mark("ledCount"); w.Write((ushort)2);
        WriteText(w, "PRIVATE-LED-0"); w.Write(111u);
        WriteText(w, "PRIVATE-LED-1"); w.Write(222u);
        Mark("colorsCount"); w.Write((ushort)2);
        w.Write(0x00112233u); w.Write(0x00445566u);
        if (version >= 5)
        {
            Mark("displayCount"); w.Write((ushort)2);
            WriteText(w, "PRIVATE-DISPLAY-0"); WriteText(w, "PRIVATE-DISPLAY-1");
            Mark("controllerFlags"); w.Write(hidden ? 0xDu : 1u);
        }
        byte[] payload = s.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(payload, (uint)payload.Length);
        return new(Frame(1,index,payload), offsets);
    }

    static void Rejected(byte[] packet, OpenRgbVersion version, string label,
        uint observedCount = 2, uint expectedIndex = 1) =>
        Check(OpenRgbProtocol.ParseController(packet, version, observedCount, expectedIndex, out var item)
            != OpenRgbReadStatus.Observed && item is null, label);

    static int Main()
    {
        foreach (var target in new[] { "127.0.0.1:6742", "127.0.0.1:1024", "127.0.0.1:65535" })
            Check(OpenRgbLocalTarget.TryParse(target, out var result) && result.Host == "127.0.0.1" &&
                result.IsValid && result.Port == int.Parse(target.Split(':')[1]), "explicit local target");
        foreach (var target in new string?[] { null, "", "localhost:6742", "127.0.0.2:6742",
            "127.0.0.1:38967", "127.0.0.1:0", "127.0.0.1:1023", "127.0.0.1:65536",
            "127.0.0.1:06742", "127.0.0.1:6742 ", " 127.0.0.1:6742", "127.0.0.1:+6742",
            "127.0.0.1:６７４２", "127.0.0.1:6742/","https://127.0.0.1:6742", "::1:6742",
            "[::ffff:127.0.0.1]:6742", "192.168.1.2:6742", "0.0.0.0:6742", "127.0.0.1:6742@host"})
            Check(!OpenRgbLocalTarget.TryParse(target,out var bad) && !bad.IsValid,"target rejected");

        byte[] query = OpenRgbProtocol.VersionQuery();
        Check(Convert.ToHexString(query) == "4F52474200000000280000000400000005000000", "exact version query vector");
        var v3 = Negotiated(3); var v4 = Negotiated(4); var v5 = Negotiated(5); var v6 = Negotiated(6);
        Check(v3.Selected == 3 && v4.Selected == 4 && v5.Selected == 5 && v6.Selected == 5, "min supported negotiation");
        foreach(uint version in new uint[] {0, 1, 2, 7, uint.MaxValue})
            Check(OpenRgbProtocol.ParseVersion(VersionPacket(version), out var bad) == OpenRgbReadStatus.UnsupportedVersion &&
                !bad.IsSupported, "unvalidated protocol refused");
        Check(OpenRgbProtocol.ParseVersion(Frame(1,0,Word(5)),out _) == OpenRgbReadStatus.Invalid,"wrong version packet kind");
        Check(OpenRgbProtocol.ParseVersion(Frame(40,1,Word(5)),out _) == OpenRgbReadStatus.Invalid,"wrong version controller");
        Check(OpenRgbProtocol.ParseVersion(Frame(40,0,new byte[8]),out _) == OpenRgbReadStatus.Invalid,"wrong version length");
        Check(OpenRgbProtocol.TryCountQuery(v5,out var cq) && Convert.ToHexString(cq!) ==
            "4F524742000000000000000000000000", "exact controller count query");
        Check(OpenRgbProtocol.TryDeviceQuery(v5,3,2,out var dq) && Convert.ToHexString(dq!) ==
            "4F52474202000000010000000400000005000000","exact controller data query");
        Check(!OpenRgbProtocol.TryCountQuery(default,out var noCount) && noCount is null,"default version cannot make request");
        Check(!OpenRgbProtocol.TryDeviceQuery(v5,65,0,out _) && !OpenRgbProtocol.TryDeviceQuery(v5,2,2,out _) &&
            !OpenRgbProtocol.TryDeviceQuery(default,2,1,out _),"out-of-bounds read queries refused");
        foreach(uint count in new uint[] {0,1,64})
            Check(OpenRgbProtocol.ParseControllerCount(Frame(0,0,Word(count)),v5,out uint seen)==OpenRgbReadStatus.Observed &&
                seen==count,"bounded count accepted");
        Check(OpenRgbProtocol.ParseControllerCount(Frame(0,0,Word(65)),v5,out var badCount)==OpenRgbReadStatus.Invalid && badCount==0,
            "over-budget controller count");
        Check(OpenRgbProtocol.ParseControllerCount(Frame(0,0,new byte[8]),v5,out _)==OpenRgbReadStatus.Invalid,
            "reject v6 identifier-list response under negotiated v5");
        Check(OpenRgbProtocol.ParseControllerCount(Frame(0,0,Word(1)),default,out _)==OpenRgbReadStatus.UnsupportedVersion,
            "no count parsing before negotiation");

        for(int i=0;i<query.Length;i++)
            Check(OpenRgbProtocol.ReadFrame(query.AsSpan(0,i),out _,out int used)==OpenRgbFrameStatus.NeedMore && used==0,
                $"fragment {i} does not allocate/consume");
        Check(OpenRgbProtocol.ReadFrame(query,out var h,out int whole)==OpenRgbFrameStatus.Complete &&
            h.Kind==40 && h.Controller==0 && h.PayloadBytes==4 && whole==20,"header exact");
        var badMagic=(byte[])query.Clone(); badMagic[0]=0x00;
        Check(OpenRgbProtocol.ReadFrame(badMagic.AsSpan(0,1),out _,out _)==OpenRgbFrameStatus.Invalid,"wrong magic prefix");
        var huge=(byte[])query.Clone(); BinaryPrimitives.WriteUInt32LittleEndian(huge.AsSpan(12),uint.MaxValue);
        Check(OpenRgbProtocol.ReadFrame(huge,out _,out _)==OpenRgbFrameStatus.Invalid,"overflow packet length");
        BinaryPrimitives.WriteUInt32LittleEndian(huge.AsSpan(12),(uint)OpenRgbProtocol.MaxPayloadBytes+1);
        Check(OpenRgbProtocol.ReadFrame(huge,out _,out _)==OpenRgbFrameStatus.Invalid,"payload cap");
        byte[] joined = query.Concat(query).ToArray();
        Check(OpenRgbProtocol.ReadFrame(joined,out _,out int one)==OpenRgbFrameStatus.Complete && one==20,
            "first framed packet boundary");
        Check(OpenRgbProtocol.ParseVersion(joined,out _)==OpenRgbReadStatus.Invalid,"typed parser rejects trailing packets");
        Check(OpenRgbProtocol.IsControllerListChanged(Frame(100,0,[])) &&
            !OpenRgbProtocol.IsControllerListChanged(Frame(100,0,[1])) &&
            OpenRgbProtocol.IsControllerListChanged(Frame(100,1,[])),"exact list invalidation event");

        foreach (var v in new[]{v3,v4,v5,v6})
        {
            var fixture=Device(v.Selected, hidden:true);
            Check(OpenRgbProtocol.ParseController(fixture.Packet,v,2,1,out var item)==OpenRgbReadStatus.Observed &&
                item is not null,"valid typed fixture "+v.Selected);
            var d=item!;
            Check(d.SessionController==1 && d.Type==4 && d.Name=="Example Strip" && d.Vendor=="Example Vendor",
                "bounded identity observation only");
            Check(d.ActiveMode==0 && d.Modes.Count==2 && d.Zones.Count==1 && d.LedCount==2 &&
                d.Zones[0].LedCount==2,"device structure");
            Check(d.Modes[0].HasPerLedColors && !d.Modes[0].HasModeColors && d.Modes[0].HasBrightness &&
                d.Modes[0].CanVaryBrightness && d.Modes[0].Brightness==75 &&
                d.Modes[0].BrightnessMin==0 && d.Modes[0].BrightnessMax==100, "advertised direct brightness bounds");
            Check(d.Modes[1].HasModeColors && !d.Modes[1].HasPerLedColors && !d.Modes[1].HasBrightness,
                "mode-specific color without brightness");
            Check(v.Selected<5 ? d.IsVirtual is null && d.ControllerFlags is null :
                d.IsLocal==true && d.IsVirtual==true && d.IsHidden==true && d.IsRemote==false,"version-specific controller flags");
            string projected=JsonSerializer.Serialize(d);
            Check(!projected.Contains("PRIVATE",StringComparison.Ordinal) &&
                !projected.Contains("Synthetic description",StringComparison.Ordinal) &&
                !projected.Contains("Synthetic version",StringComparison.Ordinal),"private wire fields never projected");
            bool immutable=false;
            try { ((IList<OpenRgbModeObservation>)d.Modes)[0]=d.Modes[1]; }
            catch(NotSupportedException){immutable=true;}
            Check(immutable,"no mutable mode-array escape");
        }

        Fixture f=Device(5);
        Rejected(f.Packet,default,"no device before negotiation");
        Rejected(f.Packet,v5,"wrong expected controller",2,0);
        Rejected(f.Packet,v5,"index beyond enumeration",1,1);
        Rejected(f.Packet,v5,"over-limit enumeration",65,1);
        Rejected(f.Packet,v4,"version-specific trailing v5 data refused");
        Rejected(Device(4).Packet,v5,"missing v5 data refused");
        Rejected(f.ChangeU32("dataSize",999999),v5,"incorrect internal data size");
        Rejected(f.ChangeU16("nameLength",513),v5,"oversize label");
        Rejected(f.ChangeU16("nameLength",0),v5,"zero-length null-terminated string");
        Rejected(f.ChangeByte("nameByte",0),v5,"embedded null");
        Rejected(f.ChangeByte("nameByte",0xFF),v5,"malformed UTF8");
        Rejected(f.ChangeByte("nameByte",10),v5,"control character");
        Rejected(f.ChangeByte("nameTerminator",65),v5,"missing string terminator");
        Rejected(f.ChangeU16("modeCount",65),v5,"mode count cap");
        Rejected(f.ChangeU32("activeMode",2),v5,"active mode out of range");
        Rejected(f.ChangeU32("modeFlags",0x10),v5,"color mode without matching flag");
        Rejected(f.ChangeU32("brightnessMin",101),v5,"inverted brightness domain");
        Rejected(f.ChangeU32("brightness",101),v5,"current brightness exceeds max");
        Rejected(f.ChangeU32("colorMode",4),v5,"invalid color mode enum");
        Rejected(f.ChangeU16("modeColors",4097),v5,"mode color count cap");
        Rejected(f.ChangeU16("zoneCount",65),v5,"zone count cap");
        Rejected(f.ChangeU32("zoneLeds",4097),v5,"zone LED cap");
        Rejected(f.ChangeU16("matrixLength",15),v5,"matrix length invalid");
        Rejected(f.ChangeU32("matrixHeight",uint.MaxValue),v5,"matrix dimensions overflow");
        Rejected(f.ChangeU32("matrixIndex",2),v5,"matrix index out of bounds");
        Rejected(f.ChangeU16("segments",129),v5,"segment cap");
        Rejected(f.ChangeU32("segmentStart",uint.MaxValue),v5,"segment bounds overflow");
        Rejected(f.ChangeU16("ledCount",1),v5,"zone and LED counts mismatch");
        Rejected(f.ChangeU16("colorsCount",1),v5,"color and LED count mismatch");
        Rejected(f.ChangeU16("displayCount",1),v5,"alternate names count mismatch");
        var autoSave=f.ChangeU32("modeFlags",0x230);
        Check(OpenRgbProtocol.ParseController(autoSave,v5,2,1,out var auto)==OpenRgbReadStatus.Observed &&
            auto!.Modes[0].AdvertisesAutomaticSave,"automatic save capability disclosed, no operation emitted");
        var fixedBrightness = f.ChangeU32("brightnessMin",75);
        BinaryPrimitives.WriteUInt32LittleEndian(fixedBrightness.AsSpan(f.Offsets["brightnessMax"],4),75);
        Check(OpenRgbProtocol.ParseController(fixedBrightness,v5,2,1,out var fixedMode)==OpenRgbReadStatus.Observed &&
            fixedMode!.Modes[0].HasBrightness && !fixedMode.Modes[0].CanVaryBrightness,"fixed brightness cannot show slider");
        var mapped=f.ChangeU32("type",900);
        Check(OpenRgbProtocol.ParseController(mapped,v5,2,1,out var unknown)==OpenRgbReadStatus.Observed &&
            unknown!.Type==21,"future device type maps unknown");
        Rejected(f.ChangeU32("modeFlags",0x80000030),v5,"unknown mode flags refuse observation");
        Rejected(f.ChangeU32("zoneFlags",0x80000000),v5,"unknown zone flags refuse observation");
        Rejected(f.ChangeU32("controllerFlags",0x80000001),v5,"unknown controller flags refuse observation");
        Rejected(f.ChangeU32("controllerFlags",3),v5,"conflicting local/remote flags refuse observation");

        for(int i=0;i<f.Packet.Length;i++)
            Rejected(f.Packet[..i],v5,"truncated outer frame "+i);
        // Correct outer/internal lengths for each truncated body: exercises the
        // actual bounded field parser rather than only the outer header guard.
        byte[] body=f.Packet[16..];
        for(int i=4;i<body.Length;i++)
        {
            byte[] shortBody=body[..i];
            BinaryPrimitives.WriteUInt32LittleEndian(shortBody,(uint)i);
            Rejected(Frame(1,1,shortBody),v5,"truncated inner field "+i);
        }
        var extra=body.Concat(new byte[]{1,2,3}).ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(extra,(uint)extra.Length);
        Rejected(Frame(1,1,extra),v5,"trailing internal data");

        // Synthetic randomized malformed payloads. Parser must not throw,
        // block, return raw bytes or leave partial observations.
        var random=new Random(731288);
        for(int i=0;i<2500;i++)
        {
            byte[] bytes=new byte[random.Next(4,700)];
            random.NextBytes(bytes);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes,(uint)bytes.Length);
            var status=OpenRgbProtocol.ParseController(Frame(1,1,bytes),v5,2,1,out var observed);
            Check(status==OpenRgbReadStatus.Invalid && observed is null,"random malformed body "+i);
        }
        Console.WriteLine($"PASS {checks} pure OpenRGB frame/negotiation/device checks");
        return 0;
    }
}
