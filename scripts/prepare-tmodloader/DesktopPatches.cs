using Mono.Cecil;
using Mono.Cecil.Cil;
using LegacyTextureStreaming;

internal static partial class DesktopPatches
{
    private const string DetourError = "This mod requires runtime detours, which are unavailable in the iOS port.";

    public static void Apply(string source, string reLogic, string fnaPath, string detourPath, string output)
    {
        using var resolver = new DefaultAssemblyResolver();
        var libraries = Path.Combine(Path.GetDirectoryName(source)!, "Libraries");
        foreach (var directory in Directory.EnumerateDirectories(libraries, "*", SearchOption.AllDirectories))
            resolver.AddSearchDirectory(directory);
        using var assembly = AssemblyDefinition.ReadAssembly(source, new ReaderParameters { AssemblyResolver = resolver });
        var mod = assembly.MainModule;
        MethodDefinition Get(string type,string method,int? parameterCount=null) {
            var owner=mod.GetType(type)??throw new IOException("The selected tML release changed the required runtime type: "+type);
            var matches=owner.Methods.Where(m=>m.Name==method&&(parameterCount==null||m.Parameters.Count==parameterCount)).ToArray();
            return matches.Length==1?matches[0]:throw new IOException("The selected tML release changed the required runtime method: "+type+"::"+method);
        }

        // The launcher supplies the managed runtime, working directory and native libraries.
        var launch = Get("Terraria.MonoLaunch", "Main");
        Rewrite(launch, Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Ldc_I4_1), Instruction.Create(OpCodes.Call, Get("Terraria.Program", "LaunchGame")), Instruction.Create(OpCodes.Ret));
        Rewrite(Get("Terraria.MonoLaunch", "get_NativePlatformDir"), Instruction.Create(OpCodes.Ldstr, "OSX"), Instruction.Create(OpCodes.Ret));
        // Return startup failures to the launcher instead of terminating its process.
        var exception = mod.ImportReference(typeof(InvalidOperationException).GetConstructor([typeof(string)])!);
        Rewrite(Get("Terraria.ModLoader.Engine.ErrorReporting", "FatalExit", 1), Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Newobj, exception), Instruction.Create(OpCodes.Throw));
        Rewrite(Get("Terraria.ModLoader.Engine.ErrorReporting", "FatalExit", 2), Instruction.Create(OpCodes.Ldarg_1),
          Instruction.Create(OpCodes.Call, mod.ImportReference(typeof(System.Runtime.ExceptionServices.ExceptionDispatchInfo).GetMethod("Capture")!)),
          Instruction.Create(OpCodes.Callvirt, mod.ImportReference(typeof(System.Runtime.ExceptionServices.ExceptionDispatchInfo).GetMethod("Throw", Type.EmptyTypes)!)),
          Instruction.Create(OpCodes.Ret));
        // Remove the desktop SDL2 probes and desktop file access check.
        var start = Get("Terraria.Program", "StartupSequenceTml");
        Nop(Locate(start, 0x86));
        Nop(Locate(start, 0x87));
        OmitCall(start, "ControlledFolderAccessSupport::CheckFileSystemAccess");
        OmitCall(start, "FNALogging::RedirectLogs");
        Get("Terraria.Program", "StartForceLoad").Body.Instructions[0].OpCode = OpCodes.Ldc_I4_1;
        Get("Terraria.Program", "StartForceLoad").Body.Instructions[0].Operand = null;
        // Preparation and the launcher check the original local Steam Terraria image.
        // iOS has no desktop Steam client or Workshop runtime.
        var installInitializer = Get("Terraria.ModLoader.Engine.InstallVerifier", ".cctor");
        var unsupported=installInitializer.DeclaringType.Fields.SingleOrDefault(f=>f.Name=="IsSteamUnsupported"&&f.FieldType.FullName=="System.Boolean");
        if(unsupported!=null)Rewrite(installInitializer,Instruction.Create(OpCodes.Ldc_I4_1),Instruction.Create(OpCodes.Stsfld,unsupported),Instruction.Create(OpCodes.Ret));
        else Rewrite(installInitializer,Instruction.Create(OpCodes.Ret));
        var runGame = Get("Terraria.Program", "RunGame");
        OmitCall(runGame, "InstallVerifier::Startup");
        InitializeOfflineSocial(Get("Terraria.Social.SocialAPI", "Initialize"));
        var workshopCheck = mod.GetType("Terraria.ModLoader.Core.ModOrganizer").Methods.SingleOrDefault(m=>m.Name=="DetectAbnormalSteamWorkshopDownloads");
        if(workshopCheck!=null) {
        var empty = mod.ImportReference(typeof(string).GetField(nameof(string.Empty))!);
        Rewrite(workshopCheck, Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Ldnull),
            Instruction.Create(OpCodes.Stind_Ref), Instruction.Create(OpCodes.Ldarg_1),
            Instruction.Create(OpCodes.Ldsfld, empty), Instruction.Create(OpCodes.Stind_Ref),
            Instruction.Create(OpCodes.Ldarg_2), Instruction.Create(OpCodes.Ldsfld, empty),
            Instruction.Create(OpCodes.Stind_Ref), Instruction.Create(OpCodes.Ldsfld, empty),
            Instruction.Create(OpCodes.Ret));

        }
        // Desktop file associations and runtime detours are unavailable on iOS.
        var engine = Get("Terraria.ModLoader.ModLoader", "EngineInit");
        OmitCall(engine, "UpdateFileAssociation");
        OmitCall(engine, "UpdateFolderShortcuts");
        OmitCall(engine, "MonoModHooks::Initialize");
        OmitCall(engine, "FNAFixes::Init");
        OmitCall(Get("Terraria.ModLoader.Logging", "LogStartup"), "LoggingHooks::Init");
        Rewrite(Get("Terraria.ModLoader.Logging", "FirstChanceExceptionHandler"), Instruction.Create(OpCodes.Ret));
        // Retain the per-mod context's assembly map. The desktop hook exists
        // to support legacy assemblies whose reference names have changed.
        var redirects = Get("Terraria.ModLoader.Core.AssemblyManager/AssemblyRedirects", ".cctor");
        var map = redirects.Body.Instructions.Single(i => i.OpCode == OpCodes.Stsfld &&
            i.Operand is FieldReference field && field.Name == "_redirects");
        while (map.Next is { } desktopHook)
            redirects.Body.GetILProcessor().Remove(desktopHook);
        redirects.Body.GetILProcessor().Append(Instruction.Create(OpCodes.Ret));
        var jsonSettings = mod.GetType("Terraria.ModLoader.Config.ConfigManager").Fields
            .Single(field => field.Name == "serializerSettings");
        var setRedirect = (MethodReference)map.Previous.Operand;
        var redirectIL = redirects.Body.GetILProcessor();
        foreach (var instruction in new[]
        {
            Instruction.Create(OpCodes.Dup), Instruction.Create(OpCodes.Ldstr, "Newtonsoft.Json"),
            Instruction.Create(OpCodes.Ldtoken, jsonSettings.FieldType),
            Instruction.Create(OpCodes.Call, mod.ImportReference(typeof(Type).GetMethod(nameof(Type.GetTypeFromHandle))!)),
            Instruction.Create(OpCodes.Callvirt, mod.ImportReference(typeof(Type).GetProperty(nameof(Type.Assembly))!.GetMethod!)),
            Instruction.Create(OpCodes.Callvirt, setRedirect)
        })
            redirectIL.InsertBefore(map, instruction);

        PatchArchiveReads(mod);
        PatchModernRawTextures(mod);
        Rewrite(Get("Terraria.Utils", "OpenToURL"), Instruction.Create(OpCodes.Ldarg_0),
            Instruction.Create(OpCodes.Call, mod.ImportReference(typeof(LegacyPlatform).GetMethod(nameof(LegacyPlatform.OpenWebLink))!)),
            Instruction.Create(OpCodes.Ret));
        var textureHelper = typeof(RawTextureLoader).Assembly.Location;
        File.Copy(textureHelper, Path.Combine(output, Path.GetFileName(textureHelper)));

        // Keep the upstream override checks and omit only the eager JIT request.
        var prepareMethod = Get("Terraria.ModLoader.Core.AssemblyManager", "ForceJITOnMethod");
        var eagerJit = prepareMethod.Body.Instructions.Single(i =>
            i.Operand is MethodReference method && method.Name == "PrepareMethod");
        Nop(eagerJit.Previous.Previous);
        Nop(eagerJit.Previous);
        Nop(eagerJit);

        // Throw during mod loading so tModLoader can report and disable the affected mod.
        var unsupportedHook = mod.ImportReference(typeof(PlatformNotSupportedException).GetConstructor([typeof(string)])!);
        foreach (var name in new[] { "Add", "Modify" })
        {
            Rewrite(Get("Terraria.ModLoader.MonoModHooks", name),
                Instruction.Create(OpCodes.Ldstr, DetourError),
                Instruction.Create(OpCodes.Newobj, unsupportedHook), Instruction.Create(OpCodes.Throw));
        }

        // Use the stock SDL3 FNA Game constructor and omit SDL2 display enumeration.
        var gameCtor = Get("Terraria.Main", ".ctor", 0);
        var oldCtor = gameCtor.Body.Instructions.Single(i => i.Operand is MethodReference m && m.DeclaringType.FullName == "Microsoft.Xna.Framework.Game" && m.Name == ".ctor");
        var replacementCtor = new MethodReference(".ctor", mod.TypeSystem.Void, ((MethodReference)oldCtor.Operand).DeclaringType) { HasThis = true };
        oldCtor.OpCode = OpCodes.Pop;
        oldCtor.Operand = null;
        gameCtor.Body.GetILProcessor().InsertAfter(oldCtor, Instruction.Create(OpCodes.Call, replacementCtor));
        var settings = Get("Terraria.Main", "LoadSettings");
        var loop = Locate(settings, 0x108);
        var after = Locate(settings, 0x15f);
        foreach (var instruction in Between(settings, 0x108, 0x15f))
            Nop(instruction);
        loop.OpCode = OpCodes.Br;
        loop.Operand = after;
        settings.Body.Variables.Single(v => v.VariableType.FullName == "SDL2.SDL/SDL_DisplayMode").VariableType = mod.TypeSystem.Int32;
        Rewrite(Get("Terraria.ModLoader.Engine.FNALogging", "PostAudioInit"), Instruction.Create(OpCodes.Ret));

        // Keep managed mod memory estimates. iOS does not expose the desktop
        // Process working-set and private-memory APIs used by these diagnostics.
        const string memoryTracking = "Terraria.ModLoader.Core.MemoryTracking";
        Rewrite(Get(memoryTracking, "InGameUpdate"), Instruction.Create(OpCodes.Ret));
        var finishMemoryTracking = Get(memoryTracking, "Finish");
        var desktopMemoryProbe = Locate(finishMemoryTracking, 0x1e6);
        desktopMemoryProbe.OpCode = OpCodes.Ret;

        RestoreTileBufferUpload(mod, fnaPath);
        ApplyHudSafeArea(mod);
        ApplyMenuScale(mod);
        FitWorldMapTargets(mod);
        Write(assembly, Path.Combine(output, "tModLoader.dll"));

        using var reLogicAssembly = AssemblyDefinition.ReadAssembly(reLogic, new ReaderParameters { AssemblyResolver = resolver });
        Rewrite(reLogicAssembly.MainModule.GetType("ReLogic.OS.IWindowService").Methods.Single(m => m.Name == "SetIcon"),
            Instruction.Create(OpCodes.Ret));
        Write(reLogicAssembly, Path.Combine(output, "ReLogic.dll"));

        PatchFna(fnaPath, reLogicAssembly, Path.Combine(output, "FNA.dll"));
        RejectRuntimeDetours(detourPath, Path.Combine(output, "MonoMod.RuntimeDetour.dll"));

        using var logger = AssemblyDefinition.ReadAssembly(ModernLoggerSource(source));
        var readDesktopSettings = logger.MainModule.GetType("log4net.Util.SystemInfo").Methods
            .Single(m => m.Name == "GetAppSetting");
        Rewrite(readDesktopSettings, Instruction.Create(OpCodes.Ldnull), Instruction.Create(OpCodes.Ret));
        Write(logger, Path.Combine(output, "log4net.dll"));
    }

    private static void PatchModernRawTextures(ModuleDefinition module)
    {
        var reader = module.GetType("Terraria.ModLoader.Assets.RawImgReader");
        var state = reader.NestedTypes.Single(type => type.Name.StartsWith("<FromStream>", StringComparison.Ordinal));
        var moveNext = state.Methods.Single(method => method.Name == "MoveNext");
        Instruction At(int offset) => Locate(moveNext, offset);
        var texture = ((MethodReference)At(0xbc).Operand).DeclaringType;
        var load = new GenericInstanceMethod(module.ImportReference(
            typeof(RawTextureLoader).GetMethod(nameof(RawTextureLoader.LoadOnGraphicsThread))!));
        load.GenericArguments.Add(texture);
        var stream = (FieldReference)At(0x34).Operand;
        // Keep ReLogic's main-thread await and exception reporting. Read from the
        // live entry on that thread so only one batch is held across each upload.
        foreach (var instruction in Between(moveNext, 0x32, 0x4f).Concat(Between(moveNext, 0xb0, 0xcd)))
            Nop(instruction);
        At(0xb0).OpCode = OpCodes.Ldarg_0;
        At(0xb1).OpCode = OpCodes.Ldfld;
        At(0xb1).Operand = stream;
        At(0xb6).OpCode = OpCodes.Call;
        At(0xb6).Operand = load;
    }

    private static void ApplyMenuScale(ModuleDefinition module)
    {
        var main = module.GetType("Terraria.Main");
        var method = main?.Methods.SingleOrDefault(m => m.Name == "PreDrawMenu");
        var wanted = main?.Fields.SingleOrDefault(field => field.Name == "_uiScaleWanted");
        if (method is null || wanted is null) return;

        var instructions = method.Body.Instructions;
        var loadScale = instructions.FirstOrDefault(instruction =>
            instruction.OpCode.Code == Code.Ldloc_0 &&
            instruction.Previous?.OpCode.Code == Code.Stloc_0 &&
            instruction.Previous.Previous?.OpCode.Code == Code.Div);
        var end = instructions.FirstOrDefault(instruction =>
            instruction.OpCode.Code == Code.Ldarg_1 &&
            instruction.Next?.Operand is MethodReference called && called.Name == "get_ScreenSize");
        if (loadScale is null || end is null) return;

        // Desktop deliberately clamps menu scale to 1.0. Phone needs the
        // launcher-selected scale to keep tML's fixed-height menu stack visible.
        loadScale.OpCode = OpCodes.Ldsfld;
        loadScale.Operand = wanted;
        loadScale.Next.OpCode = OpCodes.Stloc_0;
        loadScale.Next.Next.OpCode = OpCodes.Br;
        loadScale.Next.Next.Operand = end;
    }

    private static void FitWorldMapTargets(ModuleDefinition module)
    {
        var main = module.GetType("Terraria.Main");
        FieldDefinition Field(string name) => main.Fields.Single(field => field.Name == name);
        var worldWidth = Field("maxTilesX");
        var worldHeight = Field("maxTilesY");
        var mapTargets = Field("mapTarget");
        var initializedTargets = Field("initMap");
        var draw = main.Methods.Single(method => method.Name == "DrawToMap");
        var drawIL = draw.Body.GetILProcessor();
        var allocate = main.Methods.Single(method => method.Name == "checkMap");
        var allocateIL = allocate.Body.GetILProcessor();
        var minimum = module.ImportReference(typeof(Math).GetMethod(nameof(Math.Min), [typeof(int), typeof(int)])!);

        void ShrinkEdge(FieldDefinition worldSize, string chunkSizeName, int index)
        {
            var chunkSize = Field(chunkSizeName);
            var drawSize = draw.Body.Instructions.First(instruction =>
                instruction.OpCode == OpCodes.Ldsfld && instruction.Operand == chunkSize);
            if (drawSize.Previous.Operand != worldSize || drawSize.Next.OpCode != OpCodes.Div)
                throw new InvalidOperationException("The map chunk loop changed.");
            // The upstream loop uses an inclusive last index.
            drawIL.InsertBefore(drawSize, Instruction.Create(OpCodes.Ldc_I4_1));
            drawIL.InsertBefore(drawSize, Instruction.Create(OpCodes.Sub));

            var size = allocate.Body.Variables[index - 1];
            // The game uses fixed sizes for the edges of the largest world.
            // Compute the true edge size for the world that is currently open.
            var oldEdge = Locate(allocate, index == 1 ? 0x004d : 0x005d);
            var end = Locate(allocate, index == 1 ? 0x005d : 0x006d);
            for (var instruction = oldEdge; instruction != end; instruction = instruction.Next)
                Nop(instruction);
            foreach (var instruction in new[]
            {
                Instruction.Create(OpCodes.Ldsfld, worldSize),
                Instruction.Create(OpCodes.Ldarg, allocate.Parameters[index - 1]),
                Instruction.Create(OpCodes.Ldsfld, chunkSize),
                Instruction.Create(OpCodes.Mul),
                Instruction.Create(OpCodes.Sub),
                Instruction.Create(OpCodes.Ldsfld, chunkSize),
                Instruction.Create(OpCodes.Call, minimum),
                Instruction.Create(OpCodes.Stloc, size)
            })
                allocateIL.InsertBefore(end, instruction);
        }

        ShrinkEdge(worldWidth, "textureMaxWidth", 1);
        ShrinkEdge(worldHeight, "textureMaxHeight", 2);

        // Old edge textures may have different dimensions after changing worlds.
        var reset = new MethodDefinition("ReleaseWorldMapTargets", MethodAttributes.Private, module.TypeSystem.Void);
        reset.Body.InitLocals = true;
        main.Methods.Add(reset);
        var enumeratorType = typeof(System.Collections.IEnumerator);
        var enumerator = new VariableDefinition(module.ImportReference(enumeratorType));
        reset.Body.Variables.Add(enumerator);
        var next = Instruction.Create(OpCodes.Ldloc, enumerator);
        var getCurrent = Instruction.Create(OpCodes.Ldloc, enumerator);
        var discardNull = Instruction.Create(OpCodes.Pop);
        var clear = module.ImportReference(typeof(Array).GetMethod(nameof(Array.Clear), [typeof(Array)])!);
        var resetIL = reset.Body.GetILProcessor();
        foreach (var instruction in new[]
        {
            Instruction.Create(OpCodes.Ldarg_0),
            Instruction.Create(OpCodes.Ldfld, mapTargets),
            Instruction.Create(OpCodes.Callvirt, module.ImportReference(typeof(Array).GetMethod(nameof(Array.GetEnumerator))!)),
            Instruction.Create(OpCodes.Stloc, enumerator),
            Instruction.Create(OpCodes.Br, next),
            getCurrent,
            Instruction.Create(OpCodes.Callvirt, module.ImportReference(enumeratorType.GetProperty("Current")!.GetMethod!)),
            Instruction.Create(OpCodes.Isinst, module.ImportReference(typeof(IDisposable))),
            Instruction.Create(OpCodes.Dup),
            Instruction.Create(OpCodes.Brfalse, discardNull),
            Instruction.Create(OpCodes.Callvirt, module.ImportReference(typeof(IDisposable).GetMethod(nameof(IDisposable.Dispose))!)),
            Instruction.Create(OpCodes.Br, next),
            discardNull,
            next,
            Instruction.Create(OpCodes.Callvirt, module.ImportReference(enumeratorType.GetMethod("MoveNext")!)),
            Instruction.Create(OpCodes.Brtrue, getCurrent),
            Instruction.Create(OpCodes.Ldarg_0),
            Instruction.Create(OpCodes.Ldfld, mapTargets),
            Instruction.Create(OpCodes.Call, clear),
            Instruction.Create(OpCodes.Ldsfld, initializedTargets),
            Instruction.Create(OpCodes.Call, clear),
            Instruction.Create(OpCodes.Ret)
        })
            resetIL.Append(instruction);

        var firstSize = Locate(draw, 0x0008);
        // Preserve the original branch target when inserting the clear path.
        firstSize.OpCode = OpCodes.Ldsfld;
        firstSize.Operand = Field("clearMap");
        var resume = Instruction.Create(OpCodes.Ldsfld, worldWidth);
        var after = firstSize.Next;
        drawIL.InsertBefore(after, Instruction.Create(OpCodes.Brfalse, resume));
        drawIL.InsertBefore(after, Instruction.Create(OpCodes.Ldarg_0));
        drawIL.InsertBefore(after, Instruction.Create(OpCodes.Call, reset));
        drawIL.InsertBefore(after, resume);
    }

    private static void ApplyHudSafeArea(ModuleDefinition module)
    {
        var main = module.GetType("Terraria.Main");
        var input = module.GetType("Terraria.GameInput.PlayerInput");
        var gameMenu = main.Fields.Single(field => field.Name == "gameMenu");
        FieldDefinition AddInset(string side)
        {
            var field = new FieldDefinition("RalSafe" + side, FieldAttributes.Public | FieldAttributes.Static,
                module.TypeSystem.Int32);
            main.Fields.Add(field);
            return field;
        }

        var left = AddInset("Left");
        var top = AddInset("Top");
        var right = AddInset("Right");
        var bottom = AddInset("Bottom");
        var uiMatrix = main.Methods.Single(method => method.Name == "get_UIScaleMatrix");
        var matrixField = (FieldReference)uiMatrix.Body.Instructions[0].Operand;
        var adjusted = new VariableDefinition(uiMatrix.ReturnType);
        uiMatrix.Body.Variables.Add(adjusted);
        uiMatrix.Body.InitLocals = true;
        var unshifted = Instruction.Create(OpCodes.Ldsfld, matrixField);
        FieldReference Translation(string name) => new(name, module.TypeSystem.Single, uiMatrix.ReturnType);

        // UI layers keep their existing scale and get a safe-area origin. World
        // layers still render using GameViewMatrix over the entire framebuffer.
        var matrixIL = uiMatrix.Body.GetILProcessor();
        uiMatrix.Body.Instructions.Clear();
        foreach (var instruction in new[]
        {
            Instruction.Create(OpCodes.Ldsfld, gameMenu),
            Instruction.Create(OpCodes.Brtrue, unshifted),
            Instruction.Create(OpCodes.Ldsfld, matrixField),
            Instruction.Create(OpCodes.Stloc, adjusted),
            Instruction.Create(OpCodes.Ldloca, adjusted),
            Instruction.Create(OpCodes.Ldsfld, left),
            Instruction.Create(OpCodes.Conv_R4),
            Instruction.Create(OpCodes.Stfld, Translation("M41")),
            Instruction.Create(OpCodes.Ldloca, adjusted),
            Instruction.Create(OpCodes.Ldsfld, top),
            Instruction.Create(OpCodes.Conv_R4),
            Instruction.Create(OpCodes.Stfld, Translation("M42")),
            Instruction.Create(OpCodes.Ldloc, adjusted),
            Instruction.Create(OpCodes.Ret),
            unshifted,
            Instruction.Create(OpCodes.Ret)
        })
            matrixIL.Append(instruction);

        var zoom = input.Methods.Single(method => method.Name == "SetZoom_UI");
        var end = zoom.Body.Instructions.Last();
        var il = zoom.Body.GetILProcessor();
        il.InsertBefore(end, Instruction.Create(OpCodes.Ldsfld, gameMenu));
        il.InsertBefore(end, Instruction.Create(OpCodes.Brtrue, end));
        var scale = main.Methods.Single(method => method.Name == "get_UIScale");
        void SubtractInsets(string name, FieldDefinition first, FieldDefinition? second = null)
        {
            var field = main.Fields.Single(field => field.Name == name);
            il.InsertBefore(end, Instruction.Create(OpCodes.Ldsfld, field));
            il.InsertBefore(end, Instruction.Create(OpCodes.Ldsfld, first));
            if (second is not null)
            {
                il.InsertBefore(end, Instruction.Create(OpCodes.Ldsfld, second));
                il.InsertBefore(end, Instruction.Create(OpCodes.Add));
            }
            il.InsertBefore(end, Instruction.Create(OpCodes.Conv_R4));
            il.InsertBefore(end, Instruction.Create(OpCodes.Call, scale));
            il.InsertBefore(end, Instruction.Create(OpCodes.Div));
            il.InsertBefore(end, Instruction.Create(OpCodes.Conv_I4));
            il.InsertBefore(end, Instruction.Create(OpCodes.Sub));
            il.InsertBefore(end, Instruction.Create(OpCodes.Stsfld, field));
        }

        SubtractInsets("screenWidth", left, right);
        SubtractInsets("screenHeight", top, bottom);
        SubtractInsets("mouseX", left);
        SubtractInsets("mouseY", top);
        SubtractInsets("lastMouseX", left);
        SubtractInsets("lastMouseY", top);
    }

    private static void RestoreTileBufferUpload(ModuleDefinition module, string fnaPath)
    {
        // The tModLoader FNA fork exposes the upload options on VertexBuffer.
        // Stock FNA exposes that overload on DynamicVertexBuffer only.
        using var fna = AssemblyDefinition.ReadAssembly(fnaPath);
        var dynamicBuffer = fna.MainModule.GetType("Microsoft.Xna.Framework.Graphics.DynamicVertexBuffer");
        var dynamicUpload = dynamicBuffer.Methods.Single(m => m.Name == "SetData" && m.Parameters.Count == 4);
        var standardUpload = dynamicBuffer.BaseType.Resolve().Methods.Single(m =>
            m.Name == "SetData" && m.Parameters.Count == 3);
        var tileBatch = module.GetType("Terraria.Graphics.TileBatch");
        var calls = tileBatch.Methods.Where(m => m.HasBody).SelectMany(m => m.Body.Instructions)
            .Where(i => i.Operand is GenericInstanceMethod m && m.Name == "SetData" &&
                m.DeclaringType.Name == "VertexBuffer" && m.Parameters.Count == 4).ToArray();
        if(calls.Length==0)return;
        var signature = (GenericInstanceMethod)calls.First().Operand;
        var vertex = module.ImportReference(signature.GenericArguments.Single());
        var upload = new MethodDefinition("UploadTileVertices", MethodAttributes.Static | MethodAttributes.Private,
            module.TypeSystem.Void);
        upload.Parameters.Add(new ParameterDefinition(module.ImportReference(signature.DeclaringType)));
        upload.Parameters.Add(new ParameterDefinition(new ArrayType(vertex)));
        foreach (var parameter in signature.Parameters.Skip(1))
            upload.Parameters.Add(new ParameterDefinition(module.ImportReference(parameter.ParameterType)));
        tileBatch.Methods.Add(upload);

        var dynamicType = module.ImportReference(dynamicBuffer);
        var uploadDynamic = new GenericInstanceMethod(module.ImportReference(dynamicUpload));
        var uploadStandard = new GenericInstanceMethod(module.ImportReference(standardUpload));
        uploadDynamic.GenericArguments.Add(vertex);
        uploadStandard.GenericArguments.Add(vertex);
        var fallback = Instruction.Create(OpCodes.Pop);
        Rewrite(upload,
            Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Isinst, dynamicType),
            Instruction.Create(OpCodes.Dup), Instruction.Create(OpCodes.Brfalse_S, fallback),
            Instruction.Create(OpCodes.Ldarg_1), Instruction.Create(OpCodes.Ldarg_2),
            Instruction.Create(OpCodes.Ldarg_3), Instruction.Create(OpCodes.Ldarg_S, upload.Parameters[4]),
            Instruction.Create(OpCodes.Callvirt, uploadDynamic), Instruction.Create(OpCodes.Ret),
            fallback, Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Ldarg_1),
            Instruction.Create(OpCodes.Ldarg_2), Instruction.Create(OpCodes.Ldarg_3),
            Instruction.Create(OpCodes.Callvirt, uploadStandard), Instruction.Create(OpCodes.Ret));
        foreach (var call in calls)
        {
            call.OpCode = OpCodes.Call;
            call.Operand = upload;
        }
    }

    private static void RejectRuntimeDetours(string source, string target, bool legacy = false)
    {
        using var detours = AssemblyDefinition.ReadAssembly(source);
        var module = detours.MainModule;
        var error = module.ImportReference(typeof(PlatformNotSupportedException).GetConstructor([typeof(string)])!);
        var suppressFinalizer = module.ImportReference(typeof(GC).GetMethod(nameof(GC.SuppressFinalize))!);
        var types = legacy ? new[] { "Hook", "ILHook", "Detour", "NativeDetour" }
            : new[] { "Hook", "ILHook", "NativeHook" };
        foreach (var name in types)
        {
            var type = module.GetType("MonoMod.RuntimeDetour." + name);
            // Overloads funnel into the constructor that calls System.Object.
            var initialize = type.Methods.Where(method => method.IsConstructor && method.HasBody)
                .SelectMany(method => method.Body.Instructions.Where(i => i.Operand is MethodReference call &&
                    call.DeclaringType.FullName == "System.Object" && call.Name == ".ctor")
                    .Select(i => (Method: method, BaseConstructor: (MethodReference)i.Operand)))
                .Single();
            // A constructor that throws still leaves a finalizable object. Prevent its
            // finalizer from trying to undo a detour that was never installed.
            Rewrite(initialize.Method, Instruction.Create(OpCodes.Ldarg_0),
                Instruction.Create(OpCodes.Call, initialize.BaseConstructor),
                Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Call, suppressFinalizer),
                Instruction.Create(OpCodes.Ldstr, DetourError), Instruction.Create(OpCodes.Newobj, error),
                Instruction.Create(OpCodes.Throw));
        }
        if (legacy) SkipLegacyIlHooks(module);
        Write(detours, target);
    }

    private static void PatchFna(string source, AssemblyDefinition reLogicAssembly, string target, bool legacy = false)
    {
        using var fna = AssemblyDefinition.ReadAssembly(source);
        var module = fna.MainModule;
        var readers = module.GetType("Microsoft.Xna.Framework.Content.ContentTypeReaderManager");
        var load = readers.Methods.Single(m => m.Name == "LoadAssetReaders");
        if (!legacy && load.Body.Instructions.Any(i => i.Operand is MethodReference method &&
                method.DeclaringType.FullName == readers.FullName && method.Name == "ResolveIOSReader"))
        {
            File.Copy(source, target, overwrite: true);
            return;
        }
        var resolve = load.Body.Instructions.Single(i => i.Operand is MethodReference m && m.FullName == "System.Type System.Type::GetType(System.String)");
        // Resolve ReLogic's reader in the same assembly context as FNA.
        var helper = new MethodDefinition("ResolveIOSReader", MethodAttributes.Static | MethodAttributes.Private, module.ImportReference(typeof(Type)));
        helper.Parameters.Add(new ParameterDefinition(module.TypeSystem.String));
        readers.Methods.Add(helper);
        var normal = Instruction.Create(OpCodes.Ldarg_0);
        Rewrite(helper, Instruction.Create(OpCodes.Ldarg_0),
            Instruction.Create(OpCodes.Ldstr, "ReLogic.Graphics.DynamicSpriteFontReader, ReLogic"),
            Instruction.Create(OpCodes.Call, module.ImportReference(typeof(string).GetMethod("op_Equality")!)),
            Instruction.Create(OpCodes.Brfalse_S, normal),
            Instruction.Create(OpCodes.Ldtoken, module.ImportReference(reLogicAssembly.MainModule.GetType("ReLogic.Graphics.DynamicSpriteFontReader"))),
            Instruction.Create(OpCodes.Call, module.ImportReference(typeof(Type).GetMethod("GetTypeFromHandle")!)),
            Instruction.Create(OpCodes.Ret),
            normal, Instruction.Create(OpCodes.Call, (MethodReference)resolve.Operand), Instruction.Create(OpCodes.Ret));
        resolve.Operand = helper;
        if (legacy)
        {
            PatchLegacyFnaDeferredTextures(module);
            PatchVanillaTextures(module);
        }
        Write(fna, target);
    }

    private static void Write(AssemblyDefinition assembly, string path) =>
        assembly.Write(path, new WriterParameters { DeterministicMvid = true });

    private static void Rewrite(MethodDefinition method, params Instruction[] instructions)
    {
        method.Body.Instructions.Clear();
        method.Body.Variables.Clear();
        method.Body.ExceptionHandlers.Clear();
        foreach (var instruction in instructions)
            method.Body.Instructions.Add(instruction);
    }

    private static void OmitCall(MethodDefinition method, string name)
    {
        var instruction = method.Body.Instructions.Single(i =>
            i.Operand is MethodReference reference && reference.FullName.Contains(name, StringComparison.Ordinal));
        Nop(instruction);
    }

    private static void Nop(Instruction instruction)
    {
        instruction.OpCode = OpCodes.Nop;
        instruction.Operand = null;
    }
}
