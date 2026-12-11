// Build-time stub: PlayMaker API used by the co-op mod.
using System;
using UnityEngine;

namespace HutongGames.PlayMaker
{
    public class FsmVariables
    {
        public FsmBool FindFsmBool(string name) { return null; }
        public FsmString FindFsmString(string name) { return null; }
        public FsmFloat FindFsmFloat(string name) { return null; }
        public FsmInt FindFsmInt(string name) { return null; }
        public FsmGameObject FindFsmGameObject(string name) { return null; }
    }

    public class FsmBool
    {
        public bool Value { get; set; }
    }

    public class FsmString
    {
        public string Value { get; set; }
    }

    public class FsmFloat
    {
        public float Value { get; set; }
    }

    public class FsmInt
    {
        public int Value { get; set; }
    }

    public class FsmGameObject
    {
        public GameObject Value { get; set; }
    }

    public class Fsm
    {
        public FsmVariables Variables { get { return null; } }
        public string ActiveStateName { get { return string.Empty; } }
        public FsmState GetState(string stateName) { return null; }
        public void SetState(string stateName) { }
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

    public class PlayMakerFSM : MonoBehaviour
    {
        public string FsmName { get { return string.Empty; } }
        public FsmState[] FsmStates { get { return new FsmState[0]; } }
        public Fsm Fsm { get { return null; } }
        public FsmVariables FsmVariables { get { return null; } }
        public string ActiveStateName { get { return string.Empty; } }
        public bool Active { get { return false; } }
        public bool Started { get { return false; } }
        public FsmState GetState(string stateName) { return null; }
        public void SendEvent(string eventName) { }
        public void SetState(string stateName) { }
        public void AddGlobalTransition(string eventName, string toState) { }
        public void AddGlobalTransition(FsmEvent fsmEvent, string toState) { }
    }

    public class PlayMakerGlobals
    {
        public static PlayMakerGlobals Instance { get { return null; } }
        public FsmVariables Variables { get { return null; } }
    }
}
