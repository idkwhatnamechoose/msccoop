// Build-time stub: PlayMaker API used by the co-op mod.
//
// Every member below is proof-backed by code that is known to run against the
// real PlayMaker.dll that My Summer Car ships (Unity 5.0.0f4, PlayMaker 1.6):
//
//   * MSCLoader's MSCLoader/PlayMakerExtensions.cs  (compiled against the
//     game's own PlayMaker.dll, so anything it touches must exist)
//   * MSCLoader's MSCLoader/FsmHook.cs
//   * uniclog/MSCCoop, a shipping LAN co-op mod for MSC
//   * MSCSteamMP, a shipping Steam co-op mod for MSC
//
// Members that are NOT in that set must never be referenced directly: a single
// unresolvable member reference makes Mono refuse the whole module and
// MSCLoader shows "The classes in the module cannot be loaded." Anything
// unproven goes through PlayMakerAccess (reflection) instead.
using System;
using UnityEngine;

namespace HutongGames.PlayMaker
{
    public class FsmVariables
    {
        // MSCLoader's PlayMakerExtensions and uniclog/MSCCoop both walk these
        // arrays directly (".IntVariables", ".Name", ".Value").
        public FsmBool[] BoolVariables = new FsmBool[0];
        public FsmInt[] IntVariables = new FsmInt[0];
        public FsmFloat[] FloatVariables = new FsmFloat[0];
        public FsmString[] StringVariables = new FsmString[0];
        public FsmVector2[] Vector2Variables = new FsmVector2[0];
        public FsmVector3[] Vector3Variables = new FsmVector3[0];
        public FsmColor[] ColorVariables = new FsmColor[0];
        public FsmRect[] RectVariables = new FsmRect[0];
        public FsmMaterial[] MaterialVariables = new FsmMaterial[0];
        public FsmTexture[] TextureVariables = new FsmTexture[0];
        public FsmQuaternion[] QuaternionVariables = new FsmQuaternion[0];
        public FsmGameObject[] GameObjectVariables = new FsmGameObject[0];
        public FsmObject[] ObjectVariables = new FsmObject[0];

        /// <summary>
        /// PlayMaker's global table. uniclog/MSCCoop reads
        /// FsmVariables.GlobalVariables.IntVariables directly.
        /// </summary>
        public static FsmVariables GlobalVariables { get { return null; } }

        // All five are called by MSCLoader's GetVariable&lt;T&gt; helper.
        public FsmBool FindFsmBool(string name) { return null; }
        public FsmString FindFsmString(string name) { return null; }
        public FsmFloat FindFsmFloat(string name) { return null; }
        public FsmInt FindFsmInt(string name) { return null; }
        public FsmGameObject FindFsmGameObject(string name) { return null; }
        public FsmVector2 FindFsmVector2(string name) { return null; }
        public FsmVector3 FindFsmVector3(string name) { return null; }
        public FsmColor FindFsmColor(string name) { return null; }
        public FsmRect FindFsmRect(string name) { return null; }
        public FsmMaterial FindFsmMaterial(string name) { return null; }
        public FsmTexture FindFsmTexture(string name) { return null; }
        public FsmQuaternion FindFsmQuaternion(string name) { return null; }
        public FsmObject FindFsmObject(string name) { return null; }
    }

    public class FsmObject : NamedVariable { public string Value { get; set; } }
    public class FsmColor : NamedVariable { public Color Value { get; set; } }
    public class FsmRect : NamedVariable { public Rect Value { get; set; } }
    public class FsmMaterial : NamedVariable { public Material Value { get; set; } }
    public class FsmTexture : NamedVariable { public Texture Value { get; set; } }
    public class FsmQuaternion : NamedVariable { public Quaternion Value { get; set; } }
    public class FsmVector2 : NamedVariable { public Vector2 Value { get; set; } }
    public class FsmVector3 : NamedVariable { public Vector3 Value { get; set; } }

    public class FsmBool : NamedVariable { public bool Value { get; set; } }
    public class FsmString : NamedVariable { public string Value { get; set; } }
    public class FsmFloat : NamedVariable { public float Value { get; set; } }
    public class FsmInt : NamedVariable { public int Value { get; set; } }
    public class FsmGameObject : NamedVariable { public GameObject Value { get; set; } }

    /// <summary>
    /// Both calls are proven against the shipped PlayMaker build:
    /// MSCLoader's PlayMakerExtensions uses fsm.Fsm.GetEvent(name) and
    /// uniclog/MSCCoop's FsmUtil.cs uses fsm.Fsm.GetState(stateName) directly
    /// before invoking the private SwitchState(FsmState).
    /// </summary>
    public class Fsm
    {
        public FsmState GetState(string stateName) { return null; }
        public FsmEvent GetEvent(string eventName) { return null; }
    }

    public class FsmState
    {
        public string Name { get { return string.Empty; } }
        public FsmTransition[] Transitions { get { return new FsmTransition[0]; } }
    }

    public class FsmStateAction
    {
        public Fsm Fsm { get { return null; } }
        public void Finish() { }
    }

    public class FsmTransition
    {
        public FsmEvent FsmEvent { get; set; }
        public string ToState { get; set; }
    }

    public class FsmEvent
    {
        public string Name { get { return string.Empty; } }
        public static FsmEvent GetFsmEvent(string eventName) { return null; }
    }

    /// <summary>
    /// Only members proven by MSCLoader's own PlayMakerExtensions.cs and by the
    /// two shipping co-op mods. MSCLoader's GetState(this PlayMakerFSM, string)
    /// iterates <c>pm.FsmStates</c>; uniclog/MSCCoop reads
    /// <c>fsm.ActiveStateName</c>, <c>fsm.FsmName</c> and <c>fsm.FsmVariables</c>.
    /// </summary>
    public class PlayMakerFSM : MonoBehaviour
    {
        public string FsmName { get { return string.Empty; } }
        public Fsm Fsm { get { return null; } }
        public FsmState[] FsmStates { get { return new FsmState[0]; } }
        public FsmVariables FsmVariables { get { return null; } }
        public string ActiveStateName { get { return string.Empty; } }
    }

    /// <summary>Shared base of every typed FSM variable.</summary>
    public class NamedVariable
    {
        public string Name { get; set; }
    }
}
