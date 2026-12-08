using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json;
using StbImageSharp;

namespace GitHubPluginManager.Core;

// Only the two known plugin-owned icon directories are eligible. No arbitrary binary migration.
public static class PortableAssets
{
    public const string ManagerId="a4e7fc5e-4058-4db4-b0c8-61a7b3493f25";
    public const string ManagerTarget="ManagerPreferences.json";
    public static bool IsManager(string? id)=>string.Equals(id,ManagerId,StringComparison.OrdinalIgnoreCase);
    public static bool IsManagerPreferences(string? id,string target)=>IsManager(id)&&target.Equals(ManagerTarget,StringComparison.Ordinal);
    public static bool IsIcon(string? id,string target)
    {
        var parts=target.Split('/');
        if(parts.Length!=2||!Packages.SafeComponent(parts[1]))return false;
        string ext=Path.GetExtension(parts[1]).ToLowerInvariant();
        return string.Equals(id,SettingsAdapters.WebSearch,StringComparison.OrdinalIgnoreCase)&&parts[0].Equals("CustomIcons",StringComparison.OrdinalIgnoreCase)&&
            ext is ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" ||
            string.Equals(id,SettingsAdapters.Runner,StringComparison.OrdinalIgnoreCase)&&parts[0].Equals("Icons",StringComparison.OrdinalIgnoreCase)&&ext==".png";
    }
    public static bool IsIconDirectory(string? id,string directory)=>
        IsIcon(id,directory+"/example.png");
    public static bool IsIconDestination(string? id,string directory,string target)=>
        IsIcon(id,target)&&(string.Equals(id,SettingsAdapters.WebSearch,StringComparison.OrdinalIgnoreCase)?
            directory.Equals("Flow.Launcher.Plugin.WebSearch",StringComparison.OrdinalIgnoreCase)||directory.Equals("Web Searches",StringComparison.OrdinalIgnoreCase):
            directory.Equals("Flow.Launcher.Plugin.Runner.Reborn",StringComparison.OrdinalIgnoreCase)||directory.Equals("Plugin Runner Reborn",StringComparison.OrdinalIgnoreCase));

    public static void ValidateIcon(string target,byte[] bytes)
    {
        if(bytes.Length==0||bytes.Length>Profiles.MaxFile)throw new InvalidDataException("Icon exceeds portable size limits.");
        int frames = 1;
        switch(Path.GetExtension(target).ToLowerInvariant())
        {
            case ".png":ValidatePng(bytes);break;
            case ".jpg":case ".jpeg":ValidateJpeg(bytes);break;
            case ".gif":frames=ValidateGif(bytes);break;
            case ".bmp":ValidateBmp(bytes);break;
            default:throw new InvalidDataException("Unsupported portable icon format.");
        }
        try
        {
            if (Path.GetExtension(target).Equals(".gif",StringComparison.OrdinalIgnoreCase))
            {
                using var stream = new MemoryStream(bytes,false);
                int decoded = 0;
                foreach (var frame in ImageResult.AnimatedGifFramesFromStream(stream,ColorComponents.RedGreenBlueAlpha))
                {
                    RequireIcon(ValidDimensions(frame.Width,frame.Height) && frame.Data.Length == (long)frame.Width*frame.Height*4 && ++decoded <= frames);
                }
                RequireIcon(decoded == frames);
            }
            else
            {
                var image = ImageResult.FromMemory(bytes,ColorComponents.RedGreenBlueAlpha);
                RequireIcon(ValidDimensions(image.Width,image.Height) && image.Data.Length == (long)image.Width*image.Height*4);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IndexOutOfRangeException or OverflowException)
        { throw new InvalidDataException("Raster icon cannot be decoded.",ex); }
    }
    private static void RequireIcon(bool ok)
    {if(!ok)throw new InvalidDataException("Invalid or unsupported raster icon.");}
    private static bool ValidDimensions(int width,int height)=>width is >0 and <=2048&&height is >0 and <=2048;

    // JPEG: bounded dimensions, marker lengths and entropy segments; reject arithmetic/hierarchical modes.
    private static void ValidateJpeg(byte[] b)
    {
        RequireIcon(b.Length>=12&&b[0]==0xff&&b[1]==0xd8);
        int p=2,frames=0,scans=0;bool entropy=false,scanData=false;
        while(p<b.Length)
        {
            if(entropy&&b[p]!=0xff){scanData=true;p++;continue;}
            RequireIcon(b[p++]==0xff);
            while(p<b.Length&&b[p]==0xff)p++;
            RequireIcon(p<b.Length);
            int marker=b[p++];
            if(entropy&&marker==0){scanData=true;continue;}
            if(entropy&&marker is >=0xd0 and <=0xd7)continue;
            if(entropy)RequireIcon(scanData);
            entropy=false;
            if(marker==0xd9){RequireIcon(frames==1&&scans>0&&p==b.Length);return;}
            RequireIcon(marker!=0&&marker!=0xd8&&marker!=1&&marker is not (>=0xd0 and <=0xd7)&&p+2<=b.Length);
            int n=BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(p,2));
            RequireIcon(n>=2&&n<=b.Length-p);
            if(marker is >=0xc0 and <=0xcf&&marker is not (0xc4 or 0xc8 or 0xcc))
            {
                RequireIcon(marker is 0xc0 or 0xc1 or 0xc2&&++frames==1&&n>=8&&b[p+2]==8);
                int h=BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(p+3,2)),w=BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(p+5,2));
                int components=b[p+7];
                RequireIcon(ValidDimensions(w,h)&&components is 1 or 3 or 4&&n==8+components*3);
            }
            if(marker==0xda){RequireIcon(frames==1&&++scans<=128&&n>=6);entropy=true;scanData=false;}
            p+=n;
        }
        throw new InvalidDataException("JPEG has no complete end marker.");
    }

    // GIF: bound canvas and cumulative frame pixels, validate sub-block boundaries.
    private static int ValidateGif(byte[] b)
    {
        RequireIcon(b.Length>=14&&(b.AsSpan(0,6).SequenceEqual("GIF87a"u8)||b.AsSpan(0,6).SequenceEqual("GIF89a"u8)));
        int U16(int at)=>BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(at,2));
        int w=U16(6),h=U16(8),p=13,frames=0;long pixels=0;
        RequireIcon(ValidDimensions(w,h));
        if((b[10]&128)!=0)p+=3*(2<<(b[10]&7));
        void Blocks()
        {
            while(true){RequireIcon(p<b.Length);int n=b[p++];if(n==0)return;RequireIcon(n<=b.Length-p);p+=n;}
        }
        while(p<b.Length)
        {
            int marker=b[p++];
            if(marker==0x3b){RequireIcon(frames>0&&p==b.Length);return frames;}
            if(marker==0x21)
            {
                RequireIcon(p<b.Length);
                int label=b[p++];
                RequireIcon(label is 0xf9 or 0xfe or 0xff); // no plain-text rendering extension
                Blocks();continue;
            }
            RequireIcon(marker==0x2c&&p+9<=b.Length);
            int x=U16(p),y=U16(p+2),fw=U16(p+4),fh=U16(p+6),flags=b[p+8];p+=9;
            RequireIcon(ValidDimensions(fw,fh)&&x+fw<=w&&y+fh<=h&&++frames<=128);
            pixels+=(long)w*h;RequireIcon(pixels<=16L*1024*1024);
            if((flags&128)!=0)p+=3*(2<<(flags&7));
            RequireIcon(p+1<b.Length&&b[p] is >=2 and <=8&&b[p+1]>0);p++;Blocks();
        }
        throw new InvalidDataException("GIF has no complete trailer.");
    }

    // BMP: support ordinary uncompressed Windows bitmaps only, with bounded rows.
    private static void ValidateBmp(byte[] b)
    {
        RequireIcon(b.Length>=54&&b[0]=='B'&&b[1]=='M');
        uint U32(int at)=>BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(at,4));
        int I32(int at)=>BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(at,4));
        int w=I32(18),h=I32(22);uint offset=U32(10),dib=U32(14);
        int planes=BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(26,2)),bits=BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(28,2));
        RequireIcon(U32(2)==b.Length&&dib==40&&h!=int.MinValue&&ValidDimensions(w,Math.Abs(h))&&
            planes==1&&bits is 1 or 4 or 8 or 24 or 32&&U32(30)==0);
        uint colors=U32(46);
        if(bits<=8){uint max=(uint)(1<<bits);if(colors==0)colors=max;RequireIcon(colors<=max);}
        else RequireIcon(colors==0);
        long stride=((long)w*bits+31)/32*4;
        RequireIcon(offset>=54+colors*4L&&offset+stride*Math.Abs(h)==b.Length);
    }

    // Resolve only plugin-managed references, never read external absolute paths.
    // Warnings remain advisory: the user may deliberately export a subset.
    public static string[] MissingIconReferences(ProfilePlugin plugin,IReadOnlyDictionary<string,byte[]> files)
    {
        if(!string.Equals(plugin.Id,SettingsAdapters.Runner,StringComparison.OrdinalIgnoreCase)&&
            !string.Equals(plugin.Id,SettingsAdapters.WebSearch,StringComparison.OrdinalIgnoreCase))return [];
        var settings=plugin.Settings??[];
        var config=settings.FirstOrDefault(x=>x.Target.Equals("Settings.json",StringComparison.OrdinalIgnoreCase));
        if(config==null||!files.TryGetValue(config.Path,out var bytes))return [];
        using var doc=Profiles.ParseSettingsJson(bytes);
        var root=doc.RootElement;
        if(root.ValueKind!=JsonValueKind.Object)return [];
        bool web=string.Equals(plugin.Id,SettingsAdapters.WebSearch,StringComparison.OrdinalIgnoreCase);
        if(!root.TryGetProperty(web?"SearchSources":"Commands",out var entries)||entries.ValueKind!=JsonValueKind.Array)return [];
        var warnings=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var entry in entries.EnumerateArray())
        {
            if(entry.ValueKind!=JsonValueKind.Object)continue;
            bool custom=web?entry.TryGetProperty("CustomIcon",out var flag)&&flag.ValueKind==JsonValueKind.True:
                entry.TryGetProperty("IconMode",out var mode)&&(mode.ValueKind==JsonValueKind.Number&&mode.TryGetInt32(out int n)&&n==1||
                    mode.ValueKind==JsonValueKind.String&&string.Equals(mode.GetString(),"Custom",StringComparison.OrdinalIgnoreCase));
            if(!custom)continue;
            if(!entry.TryGetProperty(web?"Icon":"CustomIconPath",out var value)||value.ValueKind!=JsonValueKind.String)
            {warnings.Add("A custom icon has no valid file reference.");continue;}
            string path=value.GetString()??"";
            string target=web?"CustomIcons/"+path:path.Replace('\\','/');
            if(!IsIcon(plugin.Id,target))
            {warnings.Add("A custom icon points outside the approved icon directory or uses an unsupported format. Re-select it on the destination if needed.");continue;}
            if(!settings.Any(s=>s.Target.Equals(target,StringComparison.OrdinalIgnoreCase)&&files.ContainsKey(s.Path)))
                warnings.Add("Custom icon not included: "+target);
        }
        return warnings.OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).ToArray();
    }

    // The exported formats use original raster bytes, preserving names and references.
    // Validate chunk bounds, CRCs, dimensions and a bounded decompressed scanline stream.
    public static void ValidatePng(byte[] bytes)
    {
        void Require(bool ok){if(!ok)throw new InvalidDataException("Invalid or unsupported portable PNG icon.");}
        Require(bytes.Length>=45&&bytes.Length<=Profiles.MaxFile&&bytes.AsSpan(0,8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10}));
        int pos=8,width=0,height=0,depth=0,channels=0,interlace=0,color=0;bool header=false,end=false,dataSeen=false,palette=false,dataClosed=false;
        long metadataBytes=0;
        using var compressed=new MemoryStream();
        while(pos<=bytes.Length-12)
        {
            uint length=BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(pos,4));
            Require(length<=(uint)(bytes.Length-pos-12));
            int n=(int)length;
            var type=bytes.AsSpan(pos+4,4);
            var data=bytes.AsSpan(pos+8,n);
            uint crc=0xffffffff;
            foreach(byte b in bytes.AsSpan(pos+4,n+4))
            {
                crc^=b;
                for(int bit=0;bit<8;bit++)crc=(crc&1)!=0?0xedb88320^(crc>>1):crc>>1;
            }
            Require((crc^0xffffffff)==BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(pos+8+n,4)));
            string kind=System.Text.Encoding.ASCII.GetString(type);
            Require(header||kind=="IHDR");
            if(dataSeen&&kind!="IDAT")dataClosed=true;
            switch(kind)
            {
                case "IHDR":
                    Require(!header&&n==13);
                    uint w=BinaryPrimitives.ReadUInt32BigEndian(data[..4]),h=BinaryPrimitives.ReadUInt32BigEndian(data.Slice(4,4));
                    Require(w>0&&h>0&&w<=2048&&h<=2048);
                    width=(int)w;height=(int)h;depth=data[8];color=data[9];interlace=data[12];
                    channels=color switch{0=>1,2=>3,3=>1,4=>2,6=>4,_=>0};
                    Require(channels>0&&data[10]==0&&data[11]==0&&interlace is 0 or 1&&
                        (color==0?depth is 1 or 2 or 4 or 8 or 16:color==3?depth is 1 or 2 or 4 or 8:depth is 8 or 16));
                    header=true;break;
                case "PLTE":Require(!dataSeen&&!palette&&n>0&&n<=768&&n%3==0);palette=true;break;
                case "IDAT":Require(!dataClosed&&(color!=3||palette));compressed.Write(data);dataSeen=true;break;
                case "IEND":Require(n==0&&dataSeen&&pos+12==bytes.Length);end=true;break;
                case "acTL":case "fcTL":case "fdAT":throw new InvalidDataException("Animated PNG icons are not portable.");
                case "iCCP":case "zTXt":case "iTXt":
                    int separator=data.IndexOf((byte)0);
                    Require(separator is >=1 and <=79&&separator+2<n);
                    int start=separator+2;bool compressedMetadata=true;
                    if(kind=="iTXt")
                    {
                        Require(separator+3<n&&data[separator+1]<=1&&data[separator+2]==0);
                        compressedMetadata=data[separator+1]==1;start=separator+3;
                        for(int i=0;i<2;i++)
                        {
                            int terminator=data[start..].IndexOf((byte)0);Require(terminator>=0);
                            start+=terminator+1;
                        }
                    }
                    else Require(data[separator+1]==0);
                    if(compressedMetadata)
                    {
                        using var member=new MemoryStream(data[start..].ToArray());
                        using var metadata=new ZLibStream(member,CompressionMode.Decompress);
                        byte[] buffer=new byte[8192];int count;
                        while((count=metadata.Read(buffer))>0){metadataBytes+=count;Require(metadataBytes<=2L*1024*1024);}
                    }
                    else {metadataBytes+=n-start;Require(metadataBytes<=2L*1024*1024);}
                    break;
                default:Require((type[0]&32)!=0);break; // unknown critical chunk is not safe
            }
            pos+=n+12;if(end)break;
        }
        Require(end&&header);
        compressed.Position=0;
        using var inflate=new ZLibStream(compressed,CompressionMode.Decompress);
        long expected=0;
        void Rows(int w,int h)
        {
            if(w<=0||h<=0)return;
            int rowBytes=(w*channels*depth+7)/8;
            expected+=(long)(rowBytes+1)*h;Require(expected<=40L*1024*1024);
            byte[] row=new byte[rowBytes+1];
            for(int y=0;y<h;y++){inflate.ReadExactly(row);Require(row[0]<=4);}
        }
        if(interlace==0)Rows(width,height);
        else
        {
            foreach(var (x,y,dx,dy) in new[]{(0,0,8,8),(4,0,8,8),(0,4,4,8),(2,0,4,4),(0,2,2,4),(1,0,2,2),(0,1,1,2)})
                Rows(Math.Max(0,(width-x+dx-1)/dx),Math.Max(0,(height-y+dy-1)/dy));
        }
        Require(inflate.ReadByte()==-1);
    }

    public sealed record ManagerPreferences(bool Watch,bool ShowLabels);
    public static byte[] SerializePreferences(ManagerPreferences value)=>JsonSerializer.SerializeToUtf8Bytes(value,new JsonSerializerOptions{WriteIndented=true});
    public static ManagerPreferences ParsePreferences(byte[] bytes)
    {
        using var doc=Profiles.ParseSettingsJson(bytes);
        var root=doc.RootElement;
        if(root.ValueKind!=JsonValueKind.Object||root.EnumerateObject().Count()!=2||
            !root.TryGetProperty("Watch",out var watch)||watch.ValueKind is not (JsonValueKind.True or JsonValueKind.False)||
            !root.TryGetProperty("ShowLabels",out var labels)||labels.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new InvalidDataException("Manager preferences accept only Watch and ShowLabels booleans.");
        return new(watch.GetBoolean(),labels.GetBoolean());
    }
}
