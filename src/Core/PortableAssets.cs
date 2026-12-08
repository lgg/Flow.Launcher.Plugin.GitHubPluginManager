using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json;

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
        if(parts.Length!=2||!parts[1].EndsWith(".png",StringComparison.OrdinalIgnoreCase))return false;
        return string.Equals(id,SettingsAdapters.WebSearch,StringComparison.OrdinalIgnoreCase)&&parts[0].Equals("CustomIcons",StringComparison.OrdinalIgnoreCase)||
            string.Equals(id,SettingsAdapters.Runner,StringComparison.OrdinalIgnoreCase)&&parts[0].Equals("Icons",StringComparison.OrdinalIgnoreCase);
    }
    public static bool IsIconDirectory(string? id,string directory)=>
        IsIcon(id,directory+"/example.png");
    public static bool IsIconDestination(string? id,string directory,string target)=>
        IsIcon(id,target)&&(string.Equals(id,SettingsAdapters.WebSearch,StringComparison.OrdinalIgnoreCase)?
            directory.Equals("Flow.Launcher.Plugin.WebSearch",StringComparison.OrdinalIgnoreCase)||directory.Equals("Web Searches",StringComparison.OrdinalIgnoreCase):
            directory.Equals("Flow.Launcher.Plugin.Runner.Reborn",StringComparison.OrdinalIgnoreCase)||directory.Equals("Plugin Runner Reborn",StringComparison.OrdinalIgnoreCase));

    // The exported formats use original PNG bytes, preserving names and references.
    // Validate chunk bounds, CRCs, dimensions and a bounded decompressed scanline stream.
    public static void ValidatePng(byte[] bytes)
    {
        void Require(bool ok){if(!ok)throw new InvalidDataException("Invalid or unsupported portable PNG icon.");}
        Require(bytes.Length>=45&&bytes.Length<=Profiles.MaxFile&&bytes.AsSpan(0,8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10}));
        int pos=8,width=0,height=0,depth=0,channels=0,interlace=0;bool header=false,end=false,dataSeen=false,palette=false,dataClosed=false;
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
                    width=(int)w;height=(int)h;depth=data[8];int color=data[9];interlace=data[12];
                    channels=color switch{0=>1,2=>3,3=>1,4=>2,6=>4,_=>0};
                    Require(channels>0&&data[10]==0&&data[11]==0&&interlace==0&&
                        (color==0?depth is 1 or 2 or 4 or 8 or 16:color==3?depth is 1 or 2 or 4 or 8:depth is 8 or 16));
                    header=true;break;
                case "PLTE":Require(!dataSeen&&!palette&&n>0&&n<=768&&n%3==0);palette=true;break;
                case "IDAT":Require(!dataClosed);compressed.Write(data);dataSeen=true;break;
                case "IEND":Require(n==0&&dataSeen&&pos+12==bytes.Length);end=true;break;
                case "acTL":case "fcTL":case "fdAT":throw new InvalidDataException("Animated PNG icons are not portable.");
                default:Require((type[0]&32)!=0);break; // unknown critical chunk is not safe
            }
            pos+=n+12;if(end)break;
        }
        Require(end&&header);
        int rowBytes=(width*channels*depth+7)/8;
        long expected=(long)(rowBytes+1)*height;
        Require(expected<=32L*1024*1024);
        compressed.Position=0;
        using var inflate=new ZLibStream(compressed,CompressionMode.Decompress);
        byte[] row=new byte[rowBytes+1];
        for(int y=0;y<height;y++)
        {
            inflate.ReadExactly(row);
            Require(row[0]<=4);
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
