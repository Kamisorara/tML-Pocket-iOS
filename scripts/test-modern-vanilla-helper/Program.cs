using System.Reflection;
using PocketRuntime;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
static ContentReader Input(string asset="Images/Tile_1", int prefix=0,int format=7)
{
 var stream=new MemoryStream();using(var writer=new BinaryWriter(stream,System.Text.Encoding.UTF8,true)){
 writer.Write(new byte[prefix]);writer.Write(format);writer.Write(16);writer.Write(8);writer.Write(2);
 writer.Write(512);writer.Write(new byte[512]);writer.Write(128);writer.Write(new byte[128]);writer.Write(123456);
 }stream.Position=prefix;return new ContentReader(stream,asset);
}
var core=typeof(ModernVanillaTextures<Texture2D>).GetMethod("TryReadCore",BindingFlags.NonPublic|BindingFlags.Static)!;
Texture2D? Read(ContentReader r)=> (Texture2D?)core.Invoke(null,[r,null]);
using(var r=Input()){
 var texture=Read(r)!;Check(texture.Width==16&&texture.Height==8,"dimensions lost");
 Check(r.ContentManager.Reads==0,"pixels loaded eagerly");Check((int)texture.Format==7&&texture.LevelCount==2,"deferred metadata unavailable before upload");Check(r.ReadInt32()==123456,"mip skip corrupted following content");
 texture.Upload!();Check(r.ContentManager.Reads==1,"texture did not load on first use");
 Check(texture.Adopted&&texture.LevelCount==2&&(int)texture.Format==7,"handle or metadata not adopted");
 Check(r.ContentManager.Source!.IsDisposed,"temporary source leaked");Check(!texture.IsDisposed,"placeholder disposed");
 Check(r.ContentManager.Recorded==0,"temporary source retained in content manager");
}
using(var r=Input("Models/Embedded")){Check(Read(r)==null&&r.BaseStream.Position==0,"embedded font texture deferred incorrectly");}
using(var r=Input()){r.version=4;Check(Read(r)==null&&r.BaseStream.Position==0,"legacy XNB consumed before fallback");}
using(var r=Input("Fonts/Mouse_Text",20)){
 var texture=Read(r)!;Check(r.ContentManager.Reads==0,"font page loaded through ReadAsset");
 Check(texture.Upload==null&&r.ContentManager.PageReads==1,"font page not uploaded from the live decompressed stream");
 Check(texture.Width==16&&texture.Height==8&&(int)texture.Format==7&&texture.LevelCount==2,"font page texture metadata wrong");
}
using(var r=Input(format:4)){var texture=Read(r)!;Check(texture.Format==SurfaceFormat.Color&&r.ContentManager.Reads==0,"DXT1 hardware fallback metadata wrong");}
using(var r=Input(format:6)){var texture=Read(r)!;Check(texture.Format==SurfaceFormat.Color&&r.ContentManager.Reads==0,"DXT5 hardware fallback metadata wrong");}
var path=Path.GetTempFileName();
try {
 using(var original=Input(prefix:20)) {
  File.WriteAllBytes(path,"XNBw"u8.ToArray().Concat(((MemoryStream)original.BaseStream).ToArray()).ToArray());
  var manager=new StreamManager(File.OpenRead(path));
  using var r=new ContentReader(new MemoryStream(manager.Payload=original.ContentManager.Payload),"XnaAsset",manager);
  r.BaseStream.Position=20;
  var texture=Read(r)!;
  manager.CloseSource(); // ReLogic's stream is no longer usable when rendering begins.
  texture.Upload!();
  Check(manager.PageReads==1&&manager.Reads==0&&texture.AdoptedWidth==16,"ReLogic source reopen failed");
 }
} finally { File.Delete(path); }
var fontRoot=Path.Combine(Path.GetTempPath(),"pocket-font-test-"+Guid.NewGuid().ToString("N"));
try {
 Directory.CreateDirectory(Path.Combine(fontRoot,"Fonts"));
 using(var original=Input(prefix:20)) {
  var fontPath=Path.Combine(fontRoot,"Fonts","Death_Text.xnb");
  File.WriteAllBytes(fontPath,"XNBw"u8.ToArray().Concat(((MemoryStream)original.BaseStream).ToArray()).ToArray());
  var manager=new StreamManager(File.OpenRead(fontPath));
  using var r=new ContentReader(new MemoryStream(manager.Payload=original.ContentManager.Payload),"XnaAsset",manager);
  r.BaseStream.Position=20;
  var texture=Read(r)!;
  Check(texture.Upload==null&&manager.PageReads==1&&texture.Width==16,"ReLogic font page was deferred instead of uploaded");
  manager.CloseSource();
 }
} finally { Directory.Delete(fontRoot,true); }
Console.WriteLine("PASS: lazy upload, mip skipping, ownership, metadata, and embedded-texture fallback");
namespace Microsoft.Xna.Framework.Graphics{
 public class GraphicsDevice{internal IntPtr GLDevice=IntPtr.Zero;}
 public enum SurfaceFormat{Color=0,Dxt1=4,Dxt3=5,Dxt5=6,Test=7}
 internal static class FNA3D{internal static byte FNA3D_SupportsDXT1(IntPtr device)=>0;internal static byte FNA3D_SupportsS3TC(IntPtr device)=>0;}
 public class Texture2D:IDisposable{
  public int Width{get;}public int Height{get;}public SurfaceFormat Format{get;protected set;}public int LevelCount{get;protected set;}=1;
  public Action? Upload;public int AdoptedWidth,AdoptedHeight;public bool Adopted;public bool IsDisposed{get;private set;}
  public Texture2D(GraphicsDevice d,int w,int h,Action? upload){Width=w;Height=h;Upload=upload;}
  public void AdoptDeferredTexture(Texture2D source){Adopted=true;AdoptedWidth=source.Width;AdoptedHeight=source.Height;Upload=null;}
  public void Dispose()=>IsDisposed=true;
  public void SourceMetadata(){Format=(SurfaceFormat)7;LevelCount=2;}
 }
}
namespace Microsoft.Xna.Framework.Content{
 public class ContentReader:BinaryReader{
  internal ContentManager? Owner;internal int version=5;public string AssetName{get;}public ContentManager ContentManager{get;}
  public ContentReader(Stream s,string asset,ContentManager? manager=null):base(s){AssetName=asset;ContentManager=manager??new();ContentManager.Payload=((MemoryStream)s).ToArray();}
 }
 public class Texture2DReader{
  protected internal Texture2D Read(ContentReader reader,Texture2D? existing){
   reader.ReadInt32();var w=reader.ReadInt32();var h=reader.ReadInt32();(reader.Owner??reader.ContentManager).PageReads++;
   var t=new Texture2D(new(),w,h,null);t.SourceMetadata();return t;
  }
 }
 public class StreamManager:ContentManager {
  private Stream _stream; public StreamManager(Stream stream){_stream=stream;} public void CloseSource()=>_stream.Dispose();
 }
 public class ContentManager{
  public int Reads,Recorded,PageReads;public Texture2D? Source;public byte[] Payload=[];
  protected Stream OpenStream(string asset){var s=new MemoryStream();s.Write("XNBw"u8);s.Write(Payload);s.Position=0;return s;}
  private ContentReader GetContentReaderFromXnb(string asset,ref Stream stream,BinaryReader input,char platform,Action<IDisposable>? record){return new ContentReader(new MemoryStream(Payload),asset){Owner=this};}
  internal GraphicsDevice GetGraphicsDevice()=>new();
  protected T ReadAsset<T>(string name,Action<IDisposable> record){Reads++;Source=new Texture2D(new(),16,8,null);Source.SourceMetadata();record(Source);return (T)(object)Source;}
 }
}
