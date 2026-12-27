using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
namespace RotatingArtLauncher;

// Upgrades only the known prepared modern image, before any game assembly is
// loaded. Each output is independently verified and atomically replaced; retries
// accept already-upgraded files after an interrupted multi-file update.
internal static class PocketModernBridgeRuntime
{
    static string Hash(string file){using var stream=File.OpenRead(file);return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();}
    static void Safe(string file){if(new FileInfo(file).LinkTarget!=null)throw new IOException("Modern bridge runtime files cannot be symbolic links.");}
    internal static void Prepare(string assembly,string bundle,string loader)
    {
        if(loader!="2026.3.3.0")return;
        PrepareManifest(assembly,bundle,loader,"runtime.json");
        PrepareManifest(assembly,bundle,loader,"hud-runtime.json");
    }
    static void PrepareManifest(string assembly,string bundle,string loader,string manifestName)
    {
        var root=Path.GetDirectoryName(assembly)!;var assets=Path.Combine(bundle,"Assets/Bridge/2026.3.3.0");
        using var manifest=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(assets,manifestName)));
        var marker=Path.Combine(root,".pocket-bridge-runtime.json");
        if(File.Exists(marker)) {
            using var installed=JsonDocument.Parse(File.ReadAllBytes(marker));var value=installed.RootElement;
            if(value.GetProperty("loader").GetString()==loader && manifest.RootElement.GetProperty("hooks").EnumerateArray().All(required=>value.GetProperty("hooks").EnumerateArray().Any(h=>h.GetString()==required.GetString())) &&
                manifest.RootElement.GetProperty("files").EnumerateArray().All(file=> {var name=file.GetProperty("file").GetString()!;var target=Path.Combine(root,name);Safe(target);return File.Exists(target)&&Hash(target)==file.GetProperty("target").GetString();}))return;
        }
        var staged=new List<(string Stage,string Target)>();
        try {
            foreach(var entry in manifest.RootElement.GetProperty("files").EnumerateArray()) {
                string name=entry.GetProperty("file").GetString()!;
                if(name is not ("tModLoader.dll" or "TerrariaHooks.dll" or "LegacyTextureStreaming.dll"))throw new IOException("Invalid bridge runtime filename.");
                var target=Path.Combine(root,name);Safe(target);
                var source=target;
                if(!File.Exists(source)&&name=="TerrariaHooks.dll")source=Path.Combine(root,"Libraries/TerrariaHooks/0.0.0.0/TerrariaHooks.dll");
                Safe(source);string hash=Hash(source),wanted=entry.GetProperty("target").GetString()!;
                if(hash==wanted)continue;
                string patchName, patchHash;
                int length;
                if(hash==entry.GetProperty("source").GetString()) {
                    patchName=entry.GetProperty("patch").GetString()!;
                    patchHash=entry.GetProperty("patchSha256").GetString()!;
                    length=entry.GetProperty("length").GetInt32();
                } else {
                    JsonElement migration=default;
                    if(entry.TryGetProperty("migrations",out var migrations))
                        foreach(var candidate in migrations.EnumerateArray())
                            if(candidate.GetProperty("from").GetString()==hash) { migration=candidate; break; }
                    if(migration.ValueKind!=JsonValueKind.Object)throw new IOException($"The {loader} runtime file {name} is not a recognized prepared build. Prepare this game again with the current preparation tool. No unverified runtime patch was applied.");
                    patchName=migration.GetProperty("patch").GetString()!;
                    patchHash=migration.GetProperty("patchSha256").GetString()!;
                    length=migration.GetProperty("length").GetInt32();
                }
                if(Path.GetFileName(patchName)!=patchName)throw new IOException("Invalid bridge runtime patch name.");
                string patch=Path.Combine(assets,patchName);
                if(Hash(patch)!=patchHash)throw new IOException("Modern bridge patch integrity check failed.");
                byte[] bytes=Apply(File.ReadAllBytes(source),patch,length);
                if(Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()!=wanted)throw new IOException("Modern bridge runtime output integrity check failed.");
                string incoming=target+".pocket-bridge-"+Guid.NewGuid().ToString("N");
                staged.Add((incoming,target));File.WriteAllBytes(incoming,bytes);
                // Retain the exact prior file for recovery, without overwriting
                // an existing backup or touching the pinned legacy runtime.
                string backup=Path.Combine(root,".pocket-bridge-backup",name+"."+hash);Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                if(!File.Exists(backup))File.Copy(source,backup);
            }
            foreach(var item in staged)File.Move(item.Stage,item.Target,true);
            var hashes=manifest.RootElement.GetProperty("files").EnumerateArray().ToDictionary(e=>e.GetProperty("file").GetString()!,e=>e.GetProperty("target").GetString()!);
            var incomingMarker=marker+".incoming";
            File.WriteAllText(incomingMarker,JsonSerializer.Serialize(new{loader,hooks=manifest.RootElement.GetProperty("hooks").EnumerateArray().Select(e=>e.GetString()).ToArray(),files=hashes}));
            File.Move(incomingMarker,marker,true);
        } finally {foreach(var item in staged)File.Delete(item.Stage);}
    }
    internal static byte[] Apply(byte[] old,string patch,int expectedLength)
    {
        if(expectedLength<0||expectedLength>64*1024*1024)throw new IOException("Invalid bridge runtime size.");
        using var compressed=File.OpenRead(patch);using var zip=new GZipStream(compressed,CompressionMode.Decompress);using var reader=new BinaryReader(zip,Encoding.UTF8);
        if(!reader.ReadBytes(5).AsSpan().SequenceEqual("PKDP1"u8)||reader.ReadInt64()!=expectedLength)throw new IOException("Invalid bridge runtime patch header.");
        var result=new byte[expectedLength];long position=0,oldPosition=0;int operations=0;
        while(position<result.Length) {
            if(++operations>100000)throw new IOException("Bridge runtime patch operation limit exceeded.");
            long diff=reader.ReadInt64(),extra=reader.ReadInt64(),seek=reader.ReadInt64();
            if(diff<0||extra<0||diff>result.Length-position||extra>result.Length-position-diff||diff+extra==0)throw new IOException("Invalid bridge runtime patch range.");
            for(long i=0;i<diff;i++){byte value=reader.ReadByte();long index=checked(oldPosition+i);if(index>=0&&index<old.Length)value=unchecked((byte)(value+old[index]));result[position+i]=value;}
            position+=diff;oldPosition=checked(oldPosition+diff);
            for(long i=0;i<extra;i++)result[position+i]=reader.ReadByte();
            position+=extra;oldPosition=checked(oldPosition+seek);
        }
        if(reader.BaseStream.ReadByte()!=-1)throw new IOException("Trailing bridge runtime patch data.");return result;
    }
}
