using System;
using System.Reflection;

namespace MscCoop.Game
{
    /// <summary>
    /// Reflection bridge for PlayMaker state switching.
    ///
    /// Why this exists: everything MSCLoader's own sources compile against is
    /// safe to reference directly - the loader itself proves those members
    /// exist on the shipped PlayMaker build. State *switching* is the one
    /// operation outside that set: MSCLoader's PlayMakerExtensions never calls
    /// it, and the shipping co-op mods reach it through reflection too
    /// (uniclog/MSCCoop FsmUtil.cs looks up
    /// <c>typeof(Fsm).GetMethod("SwitchState", Instance | NonPublic)</c> and
    /// notes that the PlayMaker 1.6 public API has no equivalent).
    ///
    /// A *direct* call to a member that is missing is not a caught runtime
    /// error: the CLR refuses to load the whole assembly and MSCLoader reports
    /// "The classes in the module cannot be loaded" with no hint of the cause.
    /// Reflection turns that fatal load failure into a logged no-op.
    /// </summary>
    internal static class PlayMakerAccess
    {
        private static readonly object CacheLock = new object();
        private static bool lookupsDone;
        private static MethodInfo switchStateMethod;
        private static Type fsmStateType;

        /// <summary>
        /// Forces the FSM into a named state. Returns false (and does nothing)
        /// when the state does not exist or the build has no callable switch.
        /// </summary>
        public static bool SetState(global::HutongGames.PlayMaker.PlayMakerFSM playMakerFsm, string stateName)
        {
            if (playMakerFsm == null || string.IsNullOrEmpty(stateName))
                return false;

            try
            {
                global::HutongGames.PlayMaker.Fsm fsm = playMakerFsm.Fsm;
                if (fsm == null)
                    return false;

                // Fsm.GetState(string) is proven: MSCLoader's own
                // PlayMakerExtensions.GetState walks the same table.
                global::HutongGames.PlayMaker.FsmState state = fsm.GetState(stateName);
                if (state == null)
                    return false;

                ResolveAll();
                if (switchStateMethod == null)
                    return false;

                switchStateMethod.Invoke(fsm, new object[] { state });
                return true;
            }
            catch (Exception ex)
            {
                CoopLog.Debug("PlayMaker SwitchState(" + stateName + ") failed: " + Describe(ex));
                return false;
            }
        }

        private static void ResolveAll()
        {
            lock (CacheLock)
            {
                if (lookupsDone)
                    return;
                lookupsDone = true;

                try
                {
                    Assembly playmaker = typeof(global::HutongGames.PlayMaker.PlayMakerFSM).Assembly;
                    Type fsmType = playmaker.GetType("HutongGames.PlayMaker.Fsm", false);
                    if (fsmType == null)
                    {
                        CoopLog.Warn("PlayMaker: Fsm type not found; FSM state sync disabled.");
                        return;
                    }

                    fsmStateType = playmaker.GetType("HutongGames.PlayMaker.FsmState", false);
                    if (fsmStateType == null)
                    {
                        CoopLog.Warn("PlayMaker: FsmState type not found; FSM state sync disabled.");
                        return;
                    }

                    // Private by design - PlayMaker 1.6 exposes no public
                    // set-state entry point (see class comment).
                    switchStateMethod = fsmType.GetMethod("SwitchState",
                        BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
                        null, new[] { fsmStateType }, null);

                    if (switchStateMethod == null)
                        CoopLog.Warn("PlayMaker: no SwitchState(FsmState); FSM state sync disabled.");
                }
                catch (Exception ex)
                {
                    CoopLog.Warn("PlayMaker reflection setup failed: " + Describe(ex));
                }
            }
        }

        private static string Describe(Exception ex)
        {
            Exception inner = ex.InnerException != null ? ex.InnerException : ex;
            return inner.GetType().Name + ": " + inner.Message;
        }
    }
}
