using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;
using PocketRuntime;

public static partial class PortableBridge
{
    // Instrument before loading. A null typed delegate takes the original path;
    // no argument boxing or reflection is performed on ordinary game calls.
    public static int PrepareIlTargets(ModuleDefinition module)
    {
        RepairModernErasedHookArguments(module);
        var targets=module.GetTypes().Where(t=>t.Name!="<Module>"&&!t.Name.StartsWith("<RAL",StringComparison.Ordinal)&&!t.Name.StartsWith("<PocketIL",StringComparison.Ordinal))
            .SelectMany(t=>t.Methods).Where(m=>m.HasBody&&!m.Name.StartsWith("<RAL",StringComparison.Ordinal)&&!m.Name.StartsWith("<PocketIL",StringComparison.Ordinal)&&!m.IsAbstract&&!m.IsPInvokeImpl).ToArray();
        int count=0;
        foreach(var target in targets) {
            if(target.CustomAttributes.Any(a=>a.AttributeType.FullName==typeof(ManagedILTargetAttribute).FullName))continue;
            // Existing On dispatchers already provide IL support and must retain
            // their chain. Don't wrap them a second time.
            if(target.Body.Instructions.Any(i=>i.Operand is MethodReference m&&m.Name.StartsWith("<RALOriginal>",StringComparison.Ordinal)))continue;
            if(target.CallingConvention==MethodCallingConvention.VarArg||target.ReturnType is ByReferenceType||target.DeclaringType.IsInterface||target.DeclaringType.IsByRefLike())continue;
            // iOS ARM64 CoreCLR rejects both the generated dispatch and this
            // optimized original body. Compile only this vanilla worldgen
            // method without optimizer transforms until the JIT bug narrows.
            if(target.DeclaringType.FullName=="Terraria.GameContent.Biomes.Desert.DesertHive"&&target.Name=="PlaceClustersArea")
            {
                target.ImplAttributes|=MethodImplAttributes.NoOptimization;
                continue;
            }
            InstrumentTarget(target,++count);
            InlineTileNullComparisonFallback(target);
        }
        return count;
    }
    // The modern tile renderer checks every visited tile against null.
    // Tile is a value type and this particular overload always returns false.
    // Keep the delegate branch so mods can still hook the comparison.
    private static void InlineTileNullComparisonFallback(MethodDefinition target)
    {
        if (target.Module.Assembly.Name.Name != "tModLoader" ||
            target.DeclaringType.FullName != "Terraria.Tile" ||
            target.Name != "op_Equality" || target.Parameters.Count != 2 ||
            target.Parameters[1].ParameterType.FullName != "System.ArgumentException")
            return;

        var code = target.Body.Instructions;
        if (code.Count < 4 || code[^1].OpCode != OpCodes.Ret ||
            code[^2].OpCode != OpCodes.Call || code[^2].Operand is not MethodDefinition original ||
            original.Body.Instructions.Count != 2 ||
            original.Body.Instructions[0].OpCode != OpCodes.Ldc_I4_0 ||
            original.Body.Instructions[1].OpCode != OpCodes.Ret)
            return;

        var fallback = code.Single(i => i.OpCode == OpCodes.Pop);
        var il = target.Body.GetILProcessor();
        while (fallback.Next != null)
            il.Remove(fallback.Next);
        il.Append(Instruction.Create(OpCodes.Ldc_I4_0));
        il.Append(Instruction.Create(OpCodes.Ret));
    }

    // HookGen erases inaccessible structs to ValueType. Dispatchers must box
    // on the delegate path and unbox on the original trampoline path. Mono
    // tolerated missing conversions; CoreCLR validates even an unused branch.
    public static int RepairModernErasedHookArguments(ModuleDefinition module)
    {
        if(module.Assembly.Name.Name!="tModLoader")return 0;
        int count=0;
        foreach(var method in module.GetTypes().SelectMany(t=>t.Methods).Where(m=>m.HasBody)) {
            bool bridge=method.DeclaringType.Name.StartsWith("<RALHook>",StringComparison.Ordinal);
            bool dispatcher=method.Body.Instructions.Any(i=>i.Operand is MethodReference r&&r.Name.StartsWith("<RALOriginal>",StringComparison.Ordinal));
            if(!bridge&&!dispatcher)continue;
            method.Body.SimplifyMacros();
            foreach(var call in method.Body.Instructions.ToArray()) {
                if(call.OpCode.Code is not (Code.Call or Code.Callvirt)||call.Operand is not MethodReference callee)continue;
                if(!callee.Name.StartsWith("<RALOriginal>",StringComparison.Ordinal)&&callee.Name!="Invoke")continue;
                var loads=new List<(Instruction Load,TypeReference From,TypeReference To)>();
                var previous=call.Previous;
                for(int index=callee.Parameters.Count-1;index>=0;index--) {
                    if(previous==null){loads.Clear();break;}
                    int arg=previous.OpCode.Code switch {Code.Ldarg_0=>0,Code.Ldarg_1=>1,Code.Ldarg_2=>2,Code.Ldarg_3=>3,Code.Ldarg or Code.Ldarg_S=>((ParameterDefinition)previous.Operand).Index+(method.HasThis?1:0),_=>-1};
                    if(arg<0){loads.Clear();break;}
                    var from=method.HasThis&&arg==0?method.DeclaringType:method.Parameters[arg-(method.HasThis?1:0)].ParameterType;
                    loads.Add((previous,from,callee.Parameters[index].ParameterType));previous=previous.Previous;
                }
                var il=method.Body.GetILProcessor();
                foreach(var (load,from,to) in loads) {
                    if(from.FullName==to.FullName||from is ByReferenceType||to is ByReferenceType)continue;
                    bool erasedFrom=from.FullName is "System.Object" or "System.ValueType";
                    bool erasedTo=to.FullName is "System.Object" or "System.ValueType";
                    if(from.IsValueType&&erasedTo)il.InsertAfter(load,Instruction.Create(OpCodes.Box,module.ImportReference(from)));
                    else if(erasedFrom&&to.IsValueType)il.InsertAfter(load,Instruction.Create(OpCodes.Unbox_Any,module.ImportReference(to)));
                    else if(erasedFrom&&!erasedTo)il.InsertAfter(load,Instruction.Create(OpCodes.Castclass,module.ImportReference(to)));
                    else continue;
                    count++;
                }
            }
            method.Body.OptimizeMacros();
        }
        return count;
    }
    static bool IsByRefLike(this TypeDefinition type)=>type.CustomAttributes.Any(a=>a.AttributeType.FullName=="System.Runtime.CompilerServices.IsByRefLikeAttribute");
    static void InstrumentTarget(MethodDefinition target,int index)
    {
        var module=target.Module;var top=target.DeclaringType;while(top.DeclaringType!=null)top=top.DeclaringType;string generatedNamespace=top.Namespace;string suffix=target.MetadataToken.ToInt32().ToString("x8")+"_"+index;
        var holder=new TypeDefinition(generatedNamespace,"<PocketIL>"+suffix,TypeAttributes.NotPublic|TypeAttributes.Abstract|TypeAttributes.Sealed|TypeAttributes.BeforeFieldInit,module.TypeSystem.Object);
        var callback=new TypeDefinition(generatedNamespace,"<PocketILDelegate>"+suffix,TypeAttributes.NotPublic|TypeAttributes.Sealed,module.ImportReference(typeof(MulticastDelegate)));
        module.Types.Add(holder);module.Types.Add(callback);
        var parameters=target.DeclaringType.GenericParameters.Concat(target.GenericParameters).ToArray();
        foreach(var gp in parameters){holder.GenericParameters.Add(new GenericParameter("T"+holder.GenericParameters.Count,holder));callback.GenericParameters.Add(new GenericParameter("T"+callback.GenericParameters.Count,callback));}
        TypeReference Map(TypeReference type,IList<GenericParameter> gps) {
            if(type is GenericParameter gp)return gps[(gp.Type==GenericParameterType.Method?target.DeclaringType.GenericParameters.Count:0)+gp.Position];
            if(type is GenericInstanceType generic){var result=new GenericInstanceType(generic.ElementType);foreach(var arg in generic.GenericArguments)result.GenericArguments.Add(Map(arg,gps));return result;}
            if(type is ByReferenceType byref)return new ByReferenceType(Map(byref.ElementType,gps));
            if(type is PointerType pointer)return new PointerType(Map(pointer.ElementType,gps));
            if(type is ArrayType array){var result=new ArrayType(Map(array.ElementType,gps),array.Rank);for(int i=0;i<array.Dimensions.Count;i++)result.Dimensions[i]=array.Dimensions[i];return result;}
            if(type is RequiredModifierType required)return new RequiredModifierType(Map(required.ModifierType,gps),Map(required.ElementType,gps));
            if(type is OptionalModifierType optional)return new OptionalModifierType(Map(optional.ModifierType,gps),Map(optional.ElementType,gps));
            return type;
        }
        for(int i=0;i<parameters.Length;i++)foreach(var destination in new[]{holder.GenericParameters,callback.GenericParameters}) {
            destination[i].Attributes=parameters[i].Attributes&~GenericParameterAttributes.VarianceMask;
            foreach(var constraint in parameters[i].Constraints)destination[i].Constraints.Add(new GenericParameterConstraint(Map(constraint.ConstraintType,destination)));
        }
        TypeReference Close(TypeReference definition,IEnumerable<TypeReference> arguments){var args=arguments.ToArray();if(args.Length==0)return definition;var result=new GenericInstanceType(definition);foreach(var arg in args)result.GenericArguments.Add(arg);return result;}
        TypeReference owner=Close(target.DeclaringType,target.DeclaringType.GenericParameters);
        var receiver=target.DeclaringType.IsValueType?new ByReferenceType(owner):owner;
        var signature=(target.HasThis?new[]{receiver}:Array.Empty<TypeReference>()).Concat(target.Parameters.Select(p=>p.ParameterType)).ToArray();
        var ctor=new MethodDefinition(".ctor",MethodAttributes.Public|MethodAttributes.HideBySig|MethodAttributes.SpecialName|MethodAttributes.RTSpecialName,module.TypeSystem.Void){ImplAttributes=MethodImplAttributes.Runtime};
        ctor.Parameters.Add(new ParameterDefinition(module.TypeSystem.Object));ctor.Parameters.Add(new ParameterDefinition(module.TypeSystem.IntPtr));callback.Methods.Add(ctor);
        var invoke=new MethodDefinition("Invoke",MethodAttributes.Public|MethodAttributes.HideBySig|MethodAttributes.Virtual|MethodAttributes.NewSlot,Map(target.ReturnType,callback.GenericParameters)){ImplAttributes=MethodImplAttributes.Runtime};
        foreach(var arg in signature)invoke.Parameters.Add(new ParameterDefinition(Map(arg,callback.GenericParameters)));callback.Methods.Add(invoke);
        var callbackInHolder=Close(callback,holder.GenericParameters);var field=new FieldDefinition("Body",FieldAttributes.Public|FieldAttributes.Static,callbackInHolder);holder.Fields.Add(field);
        var original=new MethodDefinition("<PocketILOriginal>"+suffix,MethodAttributes.Private|MethodAttributes.HideBySig|(target.IsStatic?MethodAttributes.Static:0),target.ReturnType){ImplAttributes=target.ImplAttributes};
        foreach(var gp in target.GenericParameters){var copy=new GenericParameter(gp.Name,original){Attributes=gp.Attributes};foreach(var constraint in gp.Constraints)copy.Constraints.Add(new GenericParameterConstraint(constraint.ConstraintType));original.GenericParameters.Add(copy);}
        foreach(var p in target.Parameters){var copy=new ParameterDefinition(p.Name,p.Attributes,p.ParameterType);if(p.HasConstant)copy.Constant=p.Constant;if(p.HasMarshalInfo)copy.MarshalInfo=p.MarshalInfo;original.Parameters.Add(copy);}target.DeclaringType.Methods.Add(original);
        var body=target.Body;original.Body=new MethodBody(original){InitLocals=body.InitLocals,MaxStackSize=body.MaxStackSize};
        foreach(var local in body.Variables)original.Body.Variables.Add(local);foreach(var handler in body.ExceptionHandlers)original.Body.ExceptionHandlers.Add(handler);
        foreach(var instruction in body.Instructions){if(instruction.Operand is ParameterDefinition p)instruction.Operand=p.Index<0?original.Body.ThisParameter:original.Parameters[p.Index];original.Body.Instructions.Add(instruction);}
        target.Body=new MethodBody(target){InitLocals=false,MaxStackSize=signature.Length+2};
        var holderAtTarget=Close(holder,parameters);var fieldAtTarget=new FieldReference(field.Name,field.FieldType,holderAtTarget);
        var callDelegate=new MethodReference("Invoke",invoke.ReturnType,Close(callback,parameters)){HasThis=true};foreach(var arg in invoke.Parameters)callDelegate.Parameters.Add(new ParameterDefinition(arg.ParameterType));
        MethodReference originalCall=original;
        if(target.DeclaringType.HasGenericParameters){var reference=new MethodReference(original.Name,target.ReturnType,owner){HasThis=target.HasThis};foreach(var gp in original.GenericParameters)reference.GenericParameters.Add(new GenericParameter(gp.Name,reference));foreach(var p in target.Parameters)reference.Parameters.Add(new ParameterDefinition(p.ParameterType));originalCall=reference;}
        if(target.HasGenericParameters){var generic=new GenericInstanceMethod(originalCall);foreach(var gp in target.GenericParameters)generic.GenericArguments.Add(gp);originalCall=generic;}
        var il=target.Body.GetILProcessor();var fallback=Instruction.Create(OpCodes.Pop);
        il.Append(Instruction.Create(OpCodes.Volatile));il.Append(Instruction.Create(OpCodes.Ldsfld,fieldAtTarget));il.Append(Instruction.Create(OpCodes.Dup));il.Append(Instruction.Create(OpCodes.Brfalse,fallback));
        void Args(){if(target.HasThis)il.Append(Instruction.Create(OpCodes.Ldarg_0));foreach(var p in target.Parameters)il.Append(Instruction.Create(OpCodes.Ldarg,p));}
        Args();il.Append(Instruction.Create(OpCodes.Callvirt,callDelegate));il.Append(Instruction.Create(OpCodes.Ret));il.Append(fallback);Args();if(original.Body.Instructions.Any(i=>i.Operand is MethodReference called&&called.GetElementMethod().FullName==target.FullName)&&!target.IsConstructor&&!target.HasThis&&target.Parameters.All(p=>p.ParameterType is not ByReferenceType and not PointerType))il.Append(Instruction.Create(OpCodes.Tail));il.Append(Instruction.Create(OpCodes.Call,originalCall));il.Append(Instruction.Create(OpCodes.Ret));
        if(parameters.Length>0) {
            // Register outside a type initializer. A failed manipulator must not
            // permanently poison this closed generic instantiation's .cctor.
            var ready=new FieldDefinition("Ready",FieldAttributes.Public|FieldAttributes.Static,module.TypeSystem.Boolean);holder.Fields.Add(ready);
            var readyAtTarget=new FieldReference(ready.Name,module.TypeSystem.Boolean,holderAtTarget);
            var reference=new MethodReference(target.Name,target.ReturnType,owner){HasThis=target.HasThis};foreach(var gp in target.GenericParameters)reference.GenericParameters.Add(new GenericParameter(gp.Name,reference));foreach(var p in target.Parameters)reference.Parameters.Add(new ParameterDefinition(p.ParameterType));
            MethodReference token=reference;if(target.HasGenericParameters){var instance=new GenericInstanceMethod(reference);foreach(var gp in target.GenericParameters)instance.GenericArguments.Add(gp);token=instance;}
            var first=target.Body.Instructions[0];
            foreach(var instruction in new[]{Instruction.Create(OpCodes.Volatile),Instruction.Create(OpCodes.Ldsfld,readyAtTarget),Instruction.Create(OpCodes.Brtrue,first),Instruction.Create(OpCodes.Ldtoken,token),Instruction.Create(OpCodes.Ldtoken,owner),Instruction.Create(OpCodes.Call,module.ImportReference(typeof(System.Reflection.MethodBase).GetMethod("GetMethodFromHandle",[typeof(RuntimeMethodHandle),typeof(RuntimeTypeHandle)])!)),Instruction.Create(OpCodes.Call,module.ImportReference(typeof(ManagedILHooks).GetMethod("RegisterGenericTarget")!)),Instruction.Create(OpCodes.Ldc_I4_1),Instruction.Create(OpCodes.Volatile),Instruction.Create(OpCodes.Stsfld,readyAtTarget)})il.InsertBefore(first,instruction);
        }
        var attribute=new CustomAttribute(module.ImportReference(typeof(ManagedILTargetAttribute).GetConstructor([typeof(Type),typeof(string)])!));attribute.ConstructorArguments.Add(new CustomAttributeArgument(module.ImportReference(typeof(Type)),holder));attribute.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.String,original.Name));target.CustomAttributes.Add(attribute);
    }
    public static byte[] PrepareIlAssembly(byte[] source,string? dependencies=null)
    {
        using var resolver=new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(Path.GetDirectoryName(typeof(object).Assembly.Location)!);
        if(dependencies!=null){resolver.AddSearchDirectory(dependencies);var libraries=Path.Combine(dependencies,"Libraries");if(Directory.Exists(libraries))foreach(var directory in Directory.EnumerateDirectories(libraries,"*",SearchOption.AllDirectories))resolver.AddSearchDirectory(directory);}
        using var stream=new MemoryStream(source);using var assembly=AssemblyDefinition.ReadAssembly(stream,new ReaderParameters{AssemblyResolver=resolver});
        var name=assembly.Name.Name;
        if(name is "mscorlib" or "netstandard" or "System" or "ManagedILHooks" or "LegacyTextureStreaming" or "TerrariaHooks"||name.StartsWith("System.",StringComparison.Ordinal)||name.StartsWith("MonoMod",StringComparison.Ordinal)||name.StartsWith("Mono.Cecil",StringComparison.Ordinal))return source;
        int timed=AddModernFrameTiming(assembly.MainModule);
        if(PrepareIlTargets(assembly.MainModule)==0&&timed==0)return source;
        using var output=new MemoryStream();assembly.Write(output,new WriterParameters{DeterministicMvid=true});return output.ToArray();
    }
}
