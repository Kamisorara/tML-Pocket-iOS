using LegacyTextureStreaming;
namespace ILFixture;
public static class Target {
#pragma warning disable CS0169
 static Func<Func<int>,int>? Callback;
#pragma warning restore CS0169
 static readonly ManagedHookSlot Slot=ManagedHookSlot.For("ILFixture.Value");
 public static void Setup(){ManagedHookSlot.RegisterPrepared("ILFixture.Value",typeof(Target));Initialize();}
 static void Initialize()=>Slot.BindPublished((Func<int>)Original,(orig,hook)=>(Func<int>)(()=>((Func<Func<int>,int>)hook)((Func<int>)orig)),null);
 static int Original()=>Body();
 [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]static int Body()=>Alternate?9:7;
 public static bool Alternate;
 public static int Value()=>Slot.Current is Func<int> current?current():Body();
}

public static class WideCall {
 public static int Sum(int a,int b,int c,int d,int e,int f,int g,int h)=>a+b+c+d+e+f+g+h;
}
public class Parent {public static int Constructions;public Parent(){Constructions++;}}
public class Plain:Parent {public readonly int Number;public Plain(int number){Number=number+7;}public int Ordinary(int number)=>number+7;public int Optional(int number=7)=>number;public int Failure<T>()=>7;public T Identity<T>(T value)=>value;public int Token<T>(int value)=>typeof(T)==typeof(string)?value+7:value+8;public int Generic<T>(T value,int number)=>number+7;}
public class Box<T> {public int Number;public Box(){}public Box(int number){Number=number+7;}public int Compute<U>(T a,U b,int number)=>number+7;}
public struct Counter {public int Number;public Counter(int number){Number=number+7;}public int Increment(int number)=>Number+number+7;}

public class StaticFields {public static readonly int Number;static StaticFields(){Number=7;}}

public static class RecursiveTerrainProbe {
 public static int Visits;
 public static int Walk(int depth) {
  var state=new TerrainFrame { A=depth, B=depth+1, C=depth+2, D=depth+3, E=depth+4, F=depth+5, G=depth+6, H=depth+7 };
  Visits++;
  int child=depth==0?0:Walk(depth-1);
  return child+(int)(state.A+state.B+state.C+state.D+state.E+state.F+state.G+state.H);
 }
 public struct TerrainFrame { public long A,B,C,D,E,F,G,H; }
}
