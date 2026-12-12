using System;
using System.Collections.Generic;
using HutongGames.PlayMaker;
using MSCLoader;
using MscCoop.Net;
using UnityEngine;

namespace MscCoop.Game
{
    /// <summary>
    /// Replays PlayMaker state changes across machines.
    ///
    /// Doors, hoods, trunks, windows, switches and similar parts in MSC are all
    /// driven by small PlayMaker FSMs whose state *is* the physical position
    /// (the game animates the part and changes its collider on entry). So
    /// instead of touching transforms, we replay the state transition that the
    /// local player triggered. That is robust against animation and keeps
    /// sound/VFX local.
    ///
    /// Rather than hardcoding hundreds of objects, we discover them: any FSM
    /// with a state set matching a known toggle pattern (Open/Close, On/Off,
    /// ...) is synchronised by state name. That covers vanilla and modded
    /// content alike.
    /// </summary>
    internal sealed class FsmSync
    {
        private const float RescanInterval = 10f;
        private const int MaxTracked = 4096;

        /// <summary>Known state pairs/triples, longest first so longer sets win.</summary>
        private static readonly string[][] ToggleSets =
        {
            new[] { "Off", "Shorts", "Longs" },
            new[] { "Longs", "Shorts" },
            new[] { "Off", "Slow", "Fast" },
            new[] { "Open door", "Close door" },
            new[] { "Open hood", "Close hood" },
            new[] { "Open hood 2", "Close hood 2" },
            new[] { "Open trunk", "Close trunk" },
            new[] { "Open", "Close" },
            new[] { "On", "Off" },
        };

        private readonly CoopNet net;
        private readonly NetWriter writer = new NetWriter();
        private readonly Dictionary<int, TrackedFsm> tracked = new Dictionary<int, TrackedFsm>();
        private readonly List<int> scratch = new List<int>();

        private float nextScan;

        public FsmSync(CoopNet net)
        {
            this.net = net;
        }

        public void Reset()
        {
            tracked.Clear();
            scratch.Clear();
            nextScan = 0f;
        }

        public void Tick(float now)
        {
            if (net.Session == null || !net.Session.IsConnected)
                return;
            if (now < nextScan)
                return;
            nextScan = now + RescanInterval;
            Scan();
        }

        // --------------------------------------------------------------- scanning

        private void Scan()
        {
            PlayMakerFSM[] fsms = UnityEngine.Object.FindObjectsOfType<PlayMakerFSM>();
            int added = 0;
            for (int i = 0; i < fsms.Length; i++)
            {
                PlayMakerFSM fsm = fsms[i];
                if (fsm == null || tracked.Count >= MaxTracked)
                    continue;

                int id = fsm.GetInstanceID();
                if (tracked.ContainsKey(id))
                    continue;

                string[] set = MatchSet(fsm);
                if (set == null)
                    continue;

                TrackedFsm entry = new TrackedFsm(fsm, ObjectRegistry.BuildPath(fsm.transform) + "/" + fsm.FsmName, set);
                tracked[id] = entry;
                HookStates(entry);
                added++;
            }
            if (added > 0)
                CoopLog.Debug("FSM sync: tracking " + added + " new FSM(s), total " + tracked.Count);
        }

        /// <summary>
        /// A set matches when the FSM actually has every state in it.
        ///
        /// Fsm.GetState(name) is the probe a shipping co-op mod uses against
        /// the same PlayMaker build; the FsmStates array is not touched there
        /// and is not guaranteed to be populated, so it is not used here.
        /// </summary>
        private static string[] MatchSet(PlayMakerFSM fsm)
        {
            Fsm fsmData;
            try
            {
                fsmData = fsm.Fsm;
            }
            catch (Exception)
            {
                return null;
            }
            if (fsmData == null)
                return null;

            for (int i = 0; i < ToggleSets.Length; i++)
            {
                string[] set = ToggleSets[i];
                bool all = true;
                for (int s = 0; s < set.Length; s++)
                {
                    if (!HasState(fsmData, set[s]))
                    {
                        all = false;
                        break;
                    }
                }
                if (all)
                    return set;
            }
            return null;
        }

        /// <summary>True when the FSM defines a state with this name.</summary>
        private static bool HasState(Fsm fsm, string stateName)
        {
            try
            {
                return fsm.GetState(stateName) != null;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>Injects a hook into every state of every tracked FSM.</summary>
        private void HookStates(TrackedFsm entry)
        {
            for (int i = 0; i < entry.States.Length; i++)
            {
                string state = entry.States[i];
                PlayMakerFSM fsm = entry.Fsm;
                if (fsm == null)
                    continue;
                try
                {
                    fsm.FsmInject(state, delegate { OnStateEntered(entry, state); }, false, 0, false);
                }
                catch (Exception ex)
                {
                    CoopLog.Debug("FsmInject failed for " + entry.Key + ": " + ex.Message);
                }
            }
        }

        private void OnStateEntered(TrackedFsm entry, string stateName)
        {
            if (net.Session == null || !net.Session.IsConnected)
                return;
            if (!entry.CanBroadcast)
                return;

            // Echo suppression: reacting to a remote state would bounce forever.
            entry.SuppressUntil = Time.realtimeSinceStartup + 0.25f;

            writer.Reset();
            writer.WriteByte((byte)PacketType.DoorState);
            writer.WriteString(entry.Key);
            writer.WriteString(stateName);
            net.Session.SendGameplay(writer.ToArray(), writer.Length, true);
            CoopLog.Debug("FSM " + entry.Key + " -> " + stateName);
        }

        // --------------------------------------------------------------- packets

        public bool HandlePacket(ulong origin, PacketType type, NetReader reader)
        {
            if (type != PacketType.DoorState)
                return false;

            string key = reader.ReadString();
            string stateName = reader.ReadString();

            TrackedFsm entry = FindByKey(key);
            if (entry == null || entry.Fsm == null)
                return true;

            PlayMakerFSM fsm = entry.Fsm;
            entry.SuppressUntil = Time.realtimeSinceStartup + 0.25f;

            // ActiveStateName is read directly: MSCLoader's PlayMakerExtensions
            // and both shipping co-op mods use it, so it is proven to exist on
            // the shipped PlayMaker build. Only the *switch* is reflection.
            if (string.Equals(fsm.ActiveStateName, stateName, StringComparison.Ordinal))
                return true;

            if (!PlayMakerAccess.SetState(fsm, stateName))
                CoopLog.Debug("FSM " + key + ": could not switch to " + stateName);
            return true;
        }

        private TrackedFsm FindByKey(string key)
        {
            foreach (TrackedFsm entry in tracked.Values)
            {
                if (entry.Key == key)
                    return entry;
            }
            return null;
        }

        private sealed class TrackedFsm
        {
            public readonly PlayMakerFSM Fsm;
            public readonly string Key;
            public readonly string[] States;
            public float SuppressUntil;

            public TrackedFsm(PlayMakerFSM fsm, string key, string[] states)
            {
                Fsm = fsm;
                Key = key;
                States = states;
            }

            public bool CanBroadcast
            {
                get { return Time.realtimeSinceStartup > SuppressUntil; }
            }
        }
    }
}
