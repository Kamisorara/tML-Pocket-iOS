using System.Reflection;

namespace PocketRuntime;

public static class ModernVanillaTextures<T> where T : class, IDisposable
{
    [ThreadStatic] private static bool materializing;
    private static readonly System.Buffers.ArrayPool<byte> Buffers=System.Buffers.ArrayPool<byte>.Create(65536,1);
    private static readonly Type Texture = typeof(T);
    private sealed record BlockCapabilities(bool Dxt1,bool S3tc);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object,BlockCapabilities> Capabilities=new();
    private static object EffectiveFormat(object device,PropertyInfo property,int encoded)
    {
        if(!property.PropertyType.IsEnum)return encoded;
        object value=Enum.ToObject(property.PropertyType,encoded);
        var name=Enum.GetName(property.PropertyType,value);
        if(name is not ("Dxt1" or "Dxt3" or "Dxt5"))return value;
        var caps=Capabilities.GetValue(device,static instance=>{
            var native=Texture.Assembly.GetType("Microsoft.Xna.Framework.Graphics.FNA3D",true)!;
            var handle=Device.GetField("GLDevice",Flags)!.GetValue(instance);
            bool Supported(string method)=>Convert.ToInt32(native.GetMethod(method,BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic)!.Invoke(null,[handle]))!=0;
            return new BlockCapabilities(Supported("FNA3D_SupportsDXT1"),Supported("FNA3D_SupportsS3TC"));
        });
        // Match FNA's Texture2DReader hardware fallback before exposing metadata.
        return (name=="Dxt1"?!caps.Dxt1:!caps.S3tc)?Enum.Parse(property.PropertyType,"Color"):value;
    }

    private static readonly Type Reader = Texture.Assembly.GetType("Microsoft.Xna.Framework.Content.ContentReader", true)!;
    private static readonly Type Manager = Texture.Assembly.GetType("Microsoft.Xna.Framework.Content.ContentManager", true)!;
    private static readonly Type Device = Texture.Assembly.GetType("Microsoft.Xna.Framework.Graphics.GraphicsDevice", true)!;
    private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    private static readonly ConstructorInfo Create = Texture.GetConstructor([Device, typeof(int), typeof(int), typeof(Action)])!;
    private static readonly MethodInfo Adopt = Texture.GetMethod("AdoptDeferredTexture")!;
    private static readonly MethodInfo ReadAsset = Manager.GetMethod("ReadAsset", Flags)!.MakeGenericMethod(Texture);
    private static readonly MethodInfo GetDevice = Manager.GetMethod("GetGraphicsDevice", Flags)!;
    private static readonly PropertyInfo AssetName = Reader.GetProperty("AssetName", Flags)!;
    private static readonly PropertyInfo ContentManager = Reader.GetProperty("ContentManager", Flags)!;
    private static readonly MethodInfo OpenStream = Manager.GetMethod("OpenStream", Flags)!;
    private static readonly MethodInfo DecodeXnb = Manager.GetMethod("GetContentReaderFromXnb", Flags)!;
    private static readonly Type TextureReader = Texture.Assembly.GetType("Microsoft.Xna.Framework.Content.Texture2DReader", true)!;
    private static readonly MethodInfo ReadTexture = TextureReader.GetMethod("Read", Flags, [Reader, Texture])!;

    public static T? TryRead(object input, T? existing)
    {
        if (!OperatingSystem.IsIOS()) return null;
        return TryReadCore(input, existing);
    }

    private static T? TryReadCore(object input, T? existing)
    {
        if (materializing || existing is not null) return null;
        var asset = (string)AssetName.GetValue(input)!;
        var content = ContentManager.GetValue(input)!;
        string? sourceFile = null;
        if (asset == "XnaAsset")
        {
            // ReLogic reuses this manager and closes/replaces its stream after each load.
            // Capture only the filename; never retain or reopen through that mutable stream.
            if (content.GetType().GetField("_stream", Flags)?.GetValue(content) is not FileStream file) return null;
            sourceFile = file.Name;
        }
        var normalized = (sourceFile ?? asset).Replace('\\', '/');
        var fontPage = IsFontPage(asset, normalized);
        if (sourceFile is null && !fontPage && !normalized.StartsWith("Images/", StringComparison.OrdinalIgnoreCase)) return null;
        var reader = (BinaryReader)input;
        var version = (int)Reader.GetField("version", Flags)!.GetValue(input)!;
        if (version < 5) return null;
        if (!reader.BaseStream.CanSeek) return null;
        var payloadOffset = reader.BaseStream.Position;
        var format = reader.ReadInt32();
        var width = reader.ReadInt32(); var height = reader.ReadInt32(); var levels = reader.ReadInt32();
        if (width <= 0 || height <= 0 || levels <= 0 || levels > 32)
            throw new InvalidDataException($"Invalid XNB texture: {asset}");
        if (fontPage) return UploadFontPage(input, reader, asset, sourceFile, payloadOffset);
        var scratch = Buffers.Rent(64 * 1024);
        try
        {
            for (var level = 0; level < levels; level++)
            {
                var length = reader.ReadInt32();
                if (length < 0) throw new InvalidDataException("Negative XNB mip length");
                while (length > 0)
                {
                    var count = Math.Min(length, scratch.Length);
                    reader.BaseStream.ReadExactly(scratch, 0, count);
                    length -= count;
                }
            }
        }
        finally { Buffers.Return(scratch); }
        var device = GetDevice.Invoke(content, null)!;
        T? target = null;
        Action upload = () =>
        {
            if ((bool)Texture.GetProperty("IsDisposed")!.GetValue(target)!) return;
            materializing = true;
            try
            {
                // Bypass Load's cache, which holds the placeholder. The source is
                // temporary and must not join ContentManager's disposal list.
                using var source = sourceFile is not null
                    ? ReadFontPage(content, asset, payloadOffset, sourceFile)
                    : (T)ReadAsset.Invoke(content, [asset, (Action<IDisposable>)(_ => { })])!;
                Adopt.Invoke(target, [source]);
                foreach (var property in new[] { "Format", "LevelCount" })
                {
                    var info = Texture.GetProperty(property, Flags)!;
                    info.SetValue(target, info.GetValue(source));
                }
            }
            finally { materializing = false; }
        };
        target = (T)Create.Invoke([device, width, height, upload]);
        var formatProperty=Texture.GetProperty("Format",Flags)!;
        formatProperty.SetValue(target,EffectiveFormat(device,formatProperty,format));
        Texture.GetProperty("LevelCount",Flags)!.SetValue(target,levels);
        return target;
    }
    // Vanilla font XNBs are LZX-compressed and expand to 20-120 MiB each. Fonts are
    // always drawn, so deferring them only defers a second full decompression to the
    // first draw, under world-generation LOH pressure. Upload now, while the
    // decompressed stream of this load is still alive.
    private static T UploadFontPage(object input, BinaryReader reader, string asset, string? sourceFile, long offset)
    {
        reader.BaseStream.Seek(offset, SeekOrigin.Begin);
        materializing = true;
        try
        {
            var texture = (T)ReadTexture.Invoke(Activator.CreateInstance(TextureReader, nonPublic: true), [input, null])!;
            TracePage("font page uploaded from live stream", asset, sourceFile, offset, reader.BaseStream.Length, null);
            return texture;
        }
        catch (System.Reflection.TargetInvocationException error)
        {
            TracePage("font page upload failed", asset, sourceFile, offset, reader.BaseStream.Length, error.InnerException ?? error);
            throw;
        }
        finally { materializing = false; }
    }
    private static bool IsFontPage(string asset, string normalized)
    {
        if (asset.StartsWith("Fonts/", StringComparison.OrdinalIgnoreCase)) return true;
        var slash = normalized.LastIndexOf('/');
        if (slash < 0) return false;
        var directory = normalized[..slash];
        return directory[(directory.LastIndexOf('/') + 1)..].Equals("Fonts", StringComparison.OrdinalIgnoreCase);
    }
    private static T ReadFontPage(object content, string asset, long offset, string? sourceFile)
    {
        using var stream = sourceFile is not null ? File.OpenRead(sourceFile) : (Stream)OpenStream.Invoke(content, [asset])!;
        var header = new byte[4];
        stream.ReadExactly(header);
        using var xnb = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        object?[] args = [asset, stream, xnb, (char)header[3], null];
        BinaryReader decoded;
        try { decoded = (BinaryReader)DecodeXnb.Invoke(content, args)!; }
        catch (System.Reflection.TargetInvocationException error)
        {
            TracePage("page decompress failed", asset, sourceFile, offset, stream.Length, error.InnerException ?? error);
            throw;
        }
        using (decoded)
        {
            // Reopen just this embedded page, rather than loading every font page.
            decoded.BaseStream.Position = offset;
            return (T)ReadTexture.Invoke(Activator.CreateInstance(TextureReader, nonPublic: true), [decoded, null])!;
        }
    }
    private static void TracePage(string phase, string asset, string? sourceFile, long offset, long length, Exception? error)
    {
        try
        {
            var info = GC.GetGCMemoryInfo();
            Console.Error.WriteLine($"[ral-vanilla-textures] {phase} asset={asset} source={sourceFile ?? asset} offset={offset} stream_mib={length >> 20} managed_live_mib={GC.GetTotalMemory(false) >> 20} gc_committed_mib={info.TotalCommittedBytes >> 20} gc_budget_mib={info.TotalAvailableMemoryBytes >> 20}{(error is null ? "" : $" error={error.GetType().Name}: {error.Message}")}");
        }
        catch { /* Diagnostics must not interrupt the game. */ }
    }

}
