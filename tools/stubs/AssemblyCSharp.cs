// Build-time stub for the game's own assembly.
//
// MscCoop does not call into Assembly-CSharp today (all gameplay access goes
// through PlayMaker and MSCLoader), but the reference is emitted into the mod
// metadata on purpose: it guarantees the DLL is only loadable inside a My
// Summer Car install, and it is where any future direct game call belongs.
namespace AssemblyCSharpStub
{
    internal static class Placeholder
    {
        internal const string Version = "1.0";
    }
}
