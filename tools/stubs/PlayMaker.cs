// Build-time stub: PlayMaker API used by the co-op mod.
using System;
using UnityEngine;

namespace HutongGames.PlayMaker
{
    public class FsmVariables
    {
        // Real PlayMaker exposes its tables as public arrays of these types;
        // progress sync walks them by reflection, which is why the fields (not
        // just the Find* helpers) have to exist on the stub.
        public FsmBool[] BoolVariables = new FsmBool[0];
        public FsmInt[] IntVariables = new FsmInt[0];
        public FsmFloat[] FloatVariables = new FsmFloat[0];
        public FsmString[] StringVariables = new FsmString[0];
        public FsmVector3[] Vector3Variables = new FsmVector3[0];
        public FsmColor[] ColorVariables = new FsmColor[0];
        public FsmGameObject[] GameObjectVariables = new FsmGameObject[0];
        public FsmObject[] ObjectVariables = new FsmObject[0];

        /// <summary>PlayMaker's global table (the accessor MSCLoader uses).</summary>
        public static FsmVariables GlobalVariables { get { return null; } }

        public FsmBool FindFsmBool(string name) { return null; }
        public FsmString FindFsmString(string name) { return null; }
        public FsmFloat FindFsmFloat(string name) { return null; }
        public FsmInt FindFsmInt(string name) { return null; }
        public FsmGameObject FindFsmGameObject(string name) { return null; }
    }

    public class FsmObject { public string Name { get; set; } }
    public class FsmColor { public string Name { get; set; } }
    public class FsmVector3 { public string Name { get; set; } }

    public class FsmBool : NamedVariable
    {
        public bool Value { get; set; }
    }

    public class FsmString : NamedVariable
    {
        public string Value { get; set; }
    }

    public class FsmFloat : NamedVariable
    {
        public float Value { get; set; }
    }

    public class FsmInt : NamedVariable
    {
        public int Value { get; set; }
    }

    public class FsmGameObject : NamedVariable
    {
        public GameObject Value { get; set; }
    }

    /// <summary>
    /// Reached only through reflection (see PlayMakerAccess); no member is
    /// referenced directly, so the stub carries none.
    /// </summary>
    public class Fsm
    {
    }

    public class FsmState
    {
        public string Name { get { return string.Empty; } }
        public FsmTransition LastTransition { get { return null; } }
    }

    public class FsmStateAction
    {
        public Fsm Fsm { get { return null; } }
        public void Finish() { }
    }

    public class FsmTransition
    {
        public string EventName { get { return string.Empty; } }
    }

    public class FsmEvent
    {
        public static FsmEvent GetFsmEvent(string eventName) { return null; }
    }

    /// <summary>
    /// Only the members MSCLoader's own sources use. Anything else (notably
    /// SendEvent/SetState/ActiveStateName on the component) is not guaranteed
    /// to exist on the PlayMaker build MSC ships, and referencing it makes the
    /// whole mod fail to load with "classes in the module cannot be loaded".
    /// </summary>
    public class PlayMakerFSM : MonoBehaviour
    {
        public string FsmName { get { return string.Empty; } }
        public FsmState[] FsmStates { get { return new FsmState[0]; } }
        public FsmVariables FsmVariables { get { return null; } }
    }

    /// <summary>Shared base of every typed FSM variable.</summary>
    public class NamedVariable
    {
        public string Name { get; set; }
    }
}
