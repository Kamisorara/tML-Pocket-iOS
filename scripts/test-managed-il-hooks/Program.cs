using System.Reflection;
using System.Runtime.Loader;
using LegacyTextureStreaming;
using Mono.Cecil;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using MonoMod.Utils;
using PocketRuntime;
if(args.Length==2&&args[0]=="--verify-erased-engine"){
 using var a=AssemblyDefinition.ReadAssembly(args[1]);int count=PortableBridge.RepairModernErasedHookArguments(a.MainModule);
 var methods=a.MainModule.GetType("Terraria.ID.SoundID").Methods.Where(m=>m.Name=="CreateTrackable"&&m.Parameters.Any(p=>p.ParameterType.Name=="SoundStyleDefaults")).ToArray();
 if(methods.Length!=2||methods.Any(m=>!m.Body.Instructions.Any(i=>i.OpCode==OpCodes.Box&&i.Operand is TypeReference t&&t.Name=="SoundStyleDefaults")))throw new Exception("SoundID erased struct conversion missing");
 if(PortableBridge.RepairModernErasedHookArguments(a.MainModule)!=0)throw new Exception("Engine repair is not idempotent");
 Console.WriteLine($"PASS actual engine: {count} erased argument conversions, both SoundID overloads boxed, idempotent repair");return;
}
if(args.Length==1&&args[0]=="--erased-hooks"){ErasedHookRegression.Run();return;}
if(args.Length==4&&args[0]=="--library"){var libraryBytes=File.ReadAllBytes(args[1]);var timer=System.Diagnostics.Stopwatch.StartNew();var prepared=PortableBridge.PrepareIlAssembly(libraryBytes,args[2]);File.WriteAllBytes(args[3],prepared);Console.WriteLine($"PASS prepared library {libraryBytes.Length} -> {prepared.Length} bytes in {timer.Elapsed}");return;}
if(args.Length==2&&args[0]=="--references"){using var a=AssemblyDefinition.ReadAssembly(args[1]);foreach(var r in a.MainModule.AssemblyReferences)Console.WriteLine(r.FullName);foreach(var t in a.MainModule.GetTypes())foreach(var m in t.Methods.Where(m=>m.HasBody))foreach(var ins in m.Body.Instructions)if(ins.Operand is MethodReference called&&(called.DeclaringType.Scope.Name.Contains("CodeAnalysis")||called.DeclaringType.FullName.Contains("Assembly")||called.Name.Contains("GetTypes")))Console.WriteLine(m.FullName+" -> "+called.FullName);return;}
if(args.Length==2&&args[0]=="--verify-worldgen"){using var a=AssemblyDefinition.ReadAssembly(args[1]);var t=a.MainModule.GetType("Terraria.WorldGen");var wrappers=t.Methods.Where(m=>m.Name=="SpreadGrass"&&m.HasBody).ToArray();if(!wrappers.Any(m=>m.Body.Instructions.Any(i=>i.OpCode==OpCodes.Tail&&i.Next?.Operand is MethodReference called&&called.Name=="<RALOriginal>SpreadGrass")))throw new Exception("SpreadGrass forwarding frame not eliminated");if(!t.Methods.Where(m=>m.Name=="<RALOriginal>SpreadGrass").Any(m=>m.Body.Instructions.Any(i=>i.Operand is MethodReference called&&called.Name=="SpreadGrass")))throw new Exception("Recursive hook entry bypassed");if(!t.Methods.Where(m=>m.HasBody).Any(m=>m.Body.Instructions.Any(i=>i.Operand is MethodReference called&&called.Name=="StartWorldGeneration")))throw new Exception("Worldgen worker missing");var accessors=t.Methods.Where(m=>m.Name=="<RALOriginal>SpreadGrass").SelectMany(m=>m.Body.Instructions).Select(i=>i.Operand).OfType<MethodReference>().Where(m=>m.DeclaringType.FullName is "Terraria.Tile" or "Terraria.Tilemap").Select(m=>a.MainModule.GetType(m.DeclaringType.FullName).Methods.Single(x=>x.FullName==m.FullName)).Distinct().ToArray();if(accessors.Length==0||accessors.Any(m=>(m.ImplAttributes&Mono.Cecil.MethodImplAttributes.NoInlining)==0))throw new Exception("Recursive terrain accessors lack inline barriers");Console.WriteLine("PASS actual game SpreadGrass tail forwarding, recursive hook entry, accessor barriers and worldgen worker");return;}
if(args.Length==2&&args[0]=="--worldgen"){using var a=AssemblyDefinition.ReadAssembly(args[1]);foreach(var m in a.MainModule.GetTypes().SelectMany(t=>t.Methods).Where(m=>m.HasBody&&m.DeclaringType.Name=="WorldGen"&&(m.Name.Contains("CreateNewWorld")||m.Name.Contains("worldGenCallBack")||m.Name.Contains("SpreadGrass")))){Console.WriteLine(m.FullName);foreach(var ins in m.Body.Instructions)Console.WriteLine(ins);}return;}
if(args.Length==2&&args[0]=="--loadsites"){using var a=AssemblyDefinition.ReadAssembly(args[1]);foreach(var m in a.MainModule.GetTypes().SelectMany(t=>t.Methods).Where(m=>m.HasBody))foreach(var ins in m.Body.Instructions)if(ins.Operand is MethodReference called&&(called.Name=="LoadFromStream"||called.DeclaringType.FullName=="System.Reflection.Assembly"&&called.Name=="Load")){Console.WriteLine(m.FullName+" -> "+called.FullName);foreach(var q in m.Body.Instructions)Console.WriteLine(q);}return;}
if(args.Length==3&&args[0]=="--inspect"){using var a=AssemblyDefinition.ReadAssembly(args[1]);foreach(var t in a.MainModule.Types.Where(t=>t.FullName.Contains(args[2]))){Console.WriteLine(t.FullName);foreach(var f in t.Fields)Console.WriteLine(f.FullName);foreach(var m in t.Methods)Console.WriteLine(m.FullName);}return;}
if(args.Length==4&&args[0]=="--prepare"){PortableBridge.PrepareIlHooks(args[1],args[2],args[3]);Console.WriteLine("PASS generated game and detour IL overlays");return;}
if(args.Length==2&&args[0]=="--api"){using var a=AssemblyDefinition.ReadAssembly(args[1]);foreach(var name in new[]{"MonoMod.RuntimeDetour.ILHook","MonoMod.RuntimeDetour.HookGen.HookEndpointManager"}){var t=a.MainModule.GetType(name);Console.WriteLine(name);foreach(var m in t.Methods)Console.WriteLine(m.FullName+" | "+string.Join(",",m.Parameters.Select(p=>p.Name)));}return;}
var callerThread=Environment.CurrentManagedThreadId;
var workerState=new object();
ManagedILHooks.StartWorldGeneration(Task.Factory,state=>{if(!ReferenceEquals(state,workerState)||Environment.CurrentManagedThreadId==callerThread||Thread.CurrentThread.Name!="Pocket world generation")throw new Exception("Worldgen worker contract failed");},workerState).GetAwaiter().GetResult();
try { ManagedILHooks.StartWorldGeneration(Task.Factory,_=>throw new InvalidOperationException("worker probe"),null).GetAwaiter().GetResult();throw new Exception("Worker exception lost"); } catch(InvalidOperationException e)when(e.Message=="worker probe"){}
Console.WriteLine("PASS dedicated worldgen callback, state, completion and failure propagation");
foreach(var c in typeof(DynamicMethodDefinition).GetConstructors())Console.WriteLine(c);
foreach(var m in typeof(DynamicMethodDefinition).GetMethods().Where(m=>m.Name=="Generate"))Console.WriteLine(m);
var input=typeof(ILFixture.Target).Assembly.Location;using var image=AssemblyDefinition.ReadAssembly(input);var type=image.MainModule.GetType(typeof(ILFixture.Target).FullName);type.Methods.Single(m=>m.Name=="Body").Name="<RALOriginal>Value";
using var bytes=new MemoryStream();image.Write(bytes);var context=new ProbeContext();var assembly=context.LoadFromStream(new MemoryStream(bytes.ToArray()));var fixture=assembly.GetType(typeof(ILFixture.Target).FullName!)!;fixture.GetMethod("Setup")!.Invoke(null,null);var target=fixture.GetMethod("Value")!;
int Value()=>(int)target.Invoke(null,null)!;
ILContext.Manipulator first=il=>{var cursor=new ILCursor(il);cursor.GotoNext(i=>i.MatchLdcI4(7));cursor.Next!.OpCode=OpCodes.Ldc_I4;cursor.Next.Operand=29;};
ILContext.Manipulator second=il=>{var cursor=new ILCursor(il);cursor.GotoNext(i=>i.MatchLdcI4(29));cursor.Next!.OpCode=OpCodes.Ldc_I4;cursor.Next.Operand=41;};
if(Value()!=7)throw new Exception("bad baseline");ManagedILHooks.Modify(target,first);if(Value()!=29)throw new Exception("IL edit not active");ManagedILHooks.Modify(target,second);if(Value()!=41)throw new Exception("IL chain not active");ManagedILHooks.Unmodify(target,second);if(Value()!=29)throw new Exception("remove did not rebuild");ManagedILHooks.Unmodify(target,first);if(Value()!=7)throw new Exception("original not restored");
// Verify emitted delegates and On-hook coexistence, not just constants.
ILContext.Manipulator emitted=il=>{var c=new ILCursor(il);c.GotoNext(i=>i.MatchLdcI4(7));c.Remove();c.EmitDelegate<Func<int>>(()=>31);};
var on=(Func<Func<int>,int>)(orig=>orig()+100);ManagedHookSlot.Add("ILFixture.Value",on);ManagedILHooks.Modify(target,emitted);if(Value()!=131)throw new Exception("EmitDelegate/On coexistence failed");
try{ManagedILHooks.Modify(target,(ILContext.Manipulator)(_=>throw new InvalidOperationException("expected")));throw new Exception("Failed manipulator accepted");}catch(InvalidOperationException e)when(e.Message=="expected"){}
if(Value()!=131)throw new Exception("Failed manipulation changed active body");ManagedILHooks.Unmodify(target,emitted);if(Value()!=107)throw new Exception("On hook lost during IL removal");ManagedHookSlot.Remove("ILFixture.Value",on);
// Ordered direct hooks honor priority and roll back cycles without changing the live body.
var ownerA=new object();var ownerB=new object();
ManagedILHooks.Create(ownerA,target,first,new TestConfig { ID="first",Priority=10 },null,true);
ManagedILHooks.Create(ownerB,target,second,new TestConfig { ID="second",After=["first"] },null,true);
if(Value()!=41)throw new Exception("Ordered leases failed");
try{ManagedILHooks.SetBefore(ownerB,["first"]);throw new Exception("Cycle accepted");}catch(InvalidOperationException e)when(e.Message.Contains("Cyclic")){}
if(Value()!=41)throw new Exception("Ordering failure changed live body");
ManagedILHooks.Dispose(ownerB);ManagedILHooks.Dispose(ownerA);if(Value()!=7)throw new Exception("Ordered leases not removed");
string overlay=Path.Combine(Path.GetTempPath(),"il-overlay-"+Guid.NewGuid().ToString("N"));var source=Path.Combine(Path.GetTempPath(),"il-fixture-"+Guid.NewGuid().ToString("N")+".dll");File.WriteAllBytes(source,bytes.ToArray());
try{
 string detour=args.Length==1?Path.GetFullPath(args[0]):Path.GetFullPath(".artifacts/bridge-modern/reference/Libraries/monomod.runtimedetour/25.3.2/lib/net8.0/MonoMod.RuntimeDetour.dll");PortableBridge.PrepareIlHooks(source,detour,overlay);
 var dependencies=Directory.EnumerateFiles(Path.GetFullPath(".artifacts/bridge-modern/reference/Libraries"),"*.dll",SearchOption.AllDirectories).GroupBy(Path.GetFileNameWithoutExtension).ToDictionary(g=>g.Key!,g=>g.OrderBy(p=>p.Length).First());var detourContext=new DetourContext(dependencies);var patched=detourContext.LoadFromAssemblyPath(Path.Combine(overlay,"MonoMod.RuntimeDetour.dll"));var hookType=patched.GetType("MonoMod.RuntimeDetour.ILHook")!;
 var ctor=hookType.GetConstructors().Single(c=>c.GetParameters().Length==2&&c.GetParameters()[0].ParameterType==typeof(MethodBase));var hook=ctor.Invoke([target,first]);
 if(Value()!=29||hookType.GetProperty("IsApplied")!.GetValue(hook) is not true)throw new Exception("ILHook ctor did not apply");hookType.GetMethod("Undo")!.Invoke(hook,null);if(Value()!=7)throw new Exception("ILHook undo failed");hookType.GetMethod("Apply")!.Invoke(hook,null);if(Value()!=29)throw new Exception("ILHook reapply failed");hookType.GetMethod("Dispose",Type.EmptyTypes)!.Invoke(hook,null);if(Value()!=7)throw new Exception("ILHook dispose failed");
 var endpoints=patched.GetType("MonoMod.RuntimeDetour.HookGen.HookEndpointManager")!;var modify=endpoints.GetMethods().Single(m=>m.Name=="Modify"&&!m.IsGenericMethod);var remove=endpoints.GetMethods().Single(m=>m.Name=="Unmodify"&&!m.IsGenericMethod);modify.Invoke(null,[target,first]);if(Value()!=29)throw new Exception("HookEndpointManager.Modify failed");remove.Invoke(null,[target,first]);if(Value()!=7)throw new Exception("HookEndpointManager.Unmodify failed");
 Console.WriteLine("PASS actual patched RuntimeDetour ILHook constructor/apply/undo/dispose and HookGen Modify/Unmodify");
}finally{File.Delete(source);if(Directory.Exists(overlay))Directory.Delete(overlay,true);}
// Pre-load instrumentation of methods without HookGen, constructors and generic targets.
using(var expandedImage=AssemblyDefinition.ReadAssembly(input)){
 expandedImage.Name.Name="ILFixture.Expanded";PortableBridge.PrepareIlTargets(expandedImage.MainModule);if(expandedImage.MainModule.GetTypes().SelectMany(t=>t.Methods).SelectMany(m=>m.Parameters).Any(p=>(p.Attributes&Mono.Cecil.ParameterAttributes.HasDefault)!=0&&!p.HasConstant))throw new Exception("Optional parameter default metadata lost");using var expandedBytes=new MemoryStream();expandedImage.Write(expandedBytes);var expanded=new ProbeContext().LoadFromStream(new MemoryStream(expandedBytes.ToArray()));
 var plain=expanded.GetType("ILFixture.Plain")!;var constructor=plain.GetConstructor([typeof(int)])!;
 int Number(object instance)=>(int)instance.GetType().GetField("Number")!.GetValue(instance)!;
 var before=constructor.Invoke([2]);if(Number(before)!=9)throw new Exception("Constructor baseline failed");
 ManagedILHooks.Modify(constructor,first);var changed=constructor.Invoke([2]);if(Number(changed)!=31)throw new Exception("Constructor IL not active");ManagedILHooks.Unmodify(constructor,first);if(Number(constructor.Invoke([2]))!=9)throw new Exception("Constructor not restored");
 var parent=expanded.GetType("ILFixture.Parent")!;if((int)parent.GetField("Constructions")!.GetValue(null)! !=3)throw new Exception("Base constructor executed more than once");
 var staticType=expanded.GetType("ILFixture.StaticFields")!;var staticCtor=staticType.TypeInitializer!;ManagedILHooks.Modify(staticCtor,first);if((int)staticType.GetField("Number")!.GetValue(null)! !=29)throw new Exception("Static constructor/readonly field failed");ManagedILHooks.Unmodify(staticCtor,first);
 var ordinary=plain.GetMethod("Ordinary")!;ManagedILHooks.Modify(ordinary,first);if((int)ordinary.Invoke(before,[2])! !=31)throw new Exception("Unprepared target failed");ManagedILHooks.Unmodify(ordinary,first);
 var generic=plain.GetMethod("Generic")!.MakeGenericMethod(typeof(string));ManagedILHooks.Modify(generic,first);if((int)generic.Invoke(before,["a",2])! !=31)throw new Exception("Generic method failed");ManagedILHooks.Unmodify(generic,first);
 var box=expanded.GetType("ILFixture.Box`1")!.MakeGenericType(typeof(string));var compute=box.GetMethod("Compute")!.MakeGenericMethod(typeof(int));ManagedILHooks.Modify(compute,first);if((int)compute.Invoke(Activator.CreateInstance(box),["a",1,2])! !=31)throw new Exception("Generic type/method failed");ManagedILHooks.Unmodify(compute,first);
 var token=plain.GetMethod("Token")!.MakeGenericMethod(typeof(string));ManagedILHooks.Modify(token,first);if((int)token.Invoke(before,[2])! !=31)throw new Exception("Generic type-token resolution failed");ManagedILHooks.Unmodify(token,first);
 var openCtor=expanded.GetType("ILFixture.Box`1")!.GetConstructor([typeof(int)])!;ManagedILHooks.Modify(openCtor,first);if(Number(box.GetConstructor([typeof(int)])!.Invoke([2]))!=31)throw new Exception("Open generic constructor failed");ManagedILHooks.Unmodify(openCtor,first);
 var failing=plain.GetMethod("Failure")!;ILContext.Manipulator failedGeneric=_=>throw new InvalidOperationException("expected generic failure");ManagedILHooks.Modify(failing,failedGeneric);var closedFailure=failing.MakeGenericMethod(typeof(string));try{closedFailure.Invoke(before,null);throw new Exception("Failed future generic patch accepted");}catch(TargetInvocationException e)when(e.InnerException?.Message=="expected generic failure"){}ManagedILHooks.Unmodify(failing,failedGeneric);if((int)closedFailure.Invoke(before,null)! !=7)throw new Exception("Failed generic edit poisoned the type initializer");
 var open=plain.GetMethod("Generic")!;ManagedILHooks.Modify(open,first);if((int)generic.Invoke(before,["a",2])! !=31)throw new Exception("Existing generic instantiation not updated");var integer=open.MakeGenericMethod(typeof(int));if((int)integer.Invoke(before,[1,2])! !=31)throw new Exception("Future generic instantiation not hooked");ManagedILHooks.Unmodify(open,first);if((int)integer.Invoke(before,[1,2])! !=9)throw new Exception("Open generic removal not restored");
 var openBox=expanded.GetType("ILFixture.Box`1")!.GetMethod("Compute")!;ManagedILHooks.Modify(openBox,first);var longBox=expanded.GetType("ILFixture.Box`1")!.MakeGenericType(typeof(long));var future=longBox.GetMethod("Compute")!.MakeGenericMethod(typeof(double));if((int)future.Invoke(Activator.CreateInstance(longBox),[1L,1d,2])! !=31)throw new Exception("Future generic declaring type not hooked");ManagedILHooks.Unmodify(openBox,first);
 var wide=expanded.GetType("ILFixture.WideCall")!.GetMethod("Sum")!;
 var wideDefinition=expandedImage.MainModule.GetType("ILFixture.WideCall")!.Methods.Single(m=>m.Name=="Sum");
 if(wideDefinition.Body.MaxStackSize!=10)throw new Exception($"Wide wrapper stack depth was {wideDefinition.Body.MaxStackSize}, expected 10");
 if((int)wide.Invoke(null,[1,2,3,4,5,6,7,8])! !=36)throw new Exception("Wide wrapper did not compile or run");
 var counter=expanded.GetType("ILFixture.Counter")!;var counterCtor=counter.GetConstructor([typeof(int)])!;ManagedILHooks.Modify(counterCtor,first);if(Number(counterCtor.Invoke([2]))!=31)throw new Exception("Struct constructor failed");ManagedILHooks.Unmodify(counterCtor,first);var instance=counterCtor.Invoke([2]);var increment=counter.GetMethod("Increment")!;ManagedILHooks.Modify(increment,first);if((int)increment.Invoke(instance,[2])! !=40)throw new Exception("Struct receiver failed");ManagedILHooks.Unmodify(increment,first);
 Console.WriteLine("PASS unprepared methods, wide wrappers, class constructors, closed generic methods and generic declaring types");
}
// The mobile resolver can encounter a desktop binder whose method signature
// references an assembly that is absent. Unrelated targets must still resolve.
using (var brokenImage = AssemblyDefinition.CreateAssembly(
    new AssemblyNameDefinition("UnavailableDesktopBinder", new Version(1, 0)), "UnavailableDesktopBinder", ModuleKind.Dll))
{
 var module = brokenImage.MainModule;
 var missing = new AssemblyNameReference("UnavailableDesktopDrawing", new Version(1, 0));
 module.AssemblyReferences.Add(missing);
 var drawingType = new TypeReference("Desktop", "Drawing", module, missing);
 var draw = new MethodReference("Encode", module.TypeSystem.Int32, drawingType);
 var binder = new TypeDefinition("Desktop", "CaptureBinder", Mono.Cecil.TypeAttributes.Public, module.TypeSystem.Object);
 var thunk = new MethodDefinition("Original", Mono.Cecil.MethodAttributes.Public | Mono.Cecil.MethodAttributes.Static, module.TypeSystem.Int32);
 module.Types.Add(binder);
 binder.Methods.Add(thunk);
 thunk.Body.GetILProcessor().Emit(OpCodes.Call, draw);
 thunk.Body.GetILProcessor().Emit(OpCodes.Ret);
 using var brokenBytes = new MemoryStream();
 brokenImage.Write(brokenBytes);
 var broken = new ProbeContext().LoadFromStream(new MemoryStream(brokenBytes.ToArray()));
 ManagedHookSlot.RegisterPrepared("On.Desktop.Drawing::Capture", broken.GetType("Desktop.CaptureBinder")!);
 try
 {
  ManagedILHooks.Modify(fixture.GetMethod("Setup")!, first);
  throw new Exception("Unprepared setup unexpectedly accepted");
 }
 catch (PlatformNotSupportedException error) when (error.Message.Contains("no prepared managed dispatcher")) { }
 Console.WriteLine("PASS unrelated binders with unavailable desktop dependencies");
}
// Preserve the 1.3 warning-only fallback, including external targets.
using(var legacyImage=AssemblyDefinition.ReadAssembly(input)){legacyImage.Name.Name="Terraria";legacyImage.Name.Version=new Version(1,3,5,3);using var legacyBytes=new MemoryStream();legacyImage.Write(legacyBytes);AssemblyLoadContext.Default.LoadFromStream(new MemoryStream(legacyBytes.ToArray()));}
ManagedILHooks.Modify(typeof(Math).GetMethod("Abs",[typeof(int)])!,first);
Console.WriteLine("PASS legacy external unsupported target keeps warning-only fallback");
ManagedILHooks.EndSession();
Console.WriteLine("PASS real IL modifications, composition, removal and original restoration");
sealed class ProbeContext:AssemblyLoadContext {protected override Assembly? Load(AssemblyName name)=>Default.Assemblies.FirstOrDefault(a=>a.GetName().Name==name.Name);}

sealed class DetourContext(Dictionary<string,string> dependencies):AssemblyLoadContext {
 protected override Assembly? Load(AssemblyName name)=>Default.Assemblies.FirstOrDefault(a=>a.GetName().Name==name.Name)??(dependencies.TryGetValue(name.Name!,out var file)?LoadFromAssemblyPath(file):null);
}

sealed class TestConfig { public string ID=""; public int Priority; public string[] Before=[]; public string[] After=[]; }
