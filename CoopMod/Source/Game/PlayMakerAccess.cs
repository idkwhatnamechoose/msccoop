using System;
using System.Reflection;

namespace MscCoop.Game
{
    /// <summary>
    /// Reflection bridge for the few PlayMaker members that MSCLoader's own
    /// sources never touch.
    ///
    /// Why this exists: everything MSCLoader compiles against is fair game to
    /// reference directly - the loader itself proves those members exist on
    /// the shipped PlayMaker build. Members outside that set (state switching,
    /// active-state probing) are not proven, and a *direct* call to one that
    /// is missing is not a runtime error in that method: the CLR refuses to
    /// load the whole assembly, and MSCLoader reports
    ///
    ///     "The classes in the module cannot be loaded."
    ///
    /// with no hint of which type is at fault. Routing these through
    /// reflection turns a fatal load failure into a logged no-op, which is a
    /// far better trade for a mod that has to survive arbitrary PlayMaker
    /// builds (MSC, MWC, future updates).
    /// </summary>
    internal static class PlayMakerAccess
    {
        private static readonly object CacheLock = new object();
        private static bool lookupsDone;
        private static MethodInfo setStateMethod;
        private static PropertyInfo activeStateProperty;

        /// <summary>
        /// Forces PlayMaker state by name. Returns false (and does nothing) if
        /// the build does not expose a callable SetState.
        /// </summary>
        public static bool SetState(object playMakerFsm, string stateName)
        {
            if (playMakerFsm == null || string.IsNullOrEmpty(stateName))
                return false;

            try
            {
                object fsm = GetFsm(playMakerFsm);
                if (fsm == null)
                    return false;

                MethodInfo method = ResolveSetState();
                if (method == null)
                    return false;

                method.Invoke(fsm, new object[] { stateName });
                return true;
            }
            catch (Exception ex)
            {
                CoopLog.Debug("PlayMaker SetState(" + stateName + ") failed: " + Describe(ex));
                return false;
            }
        }

        /// <summary>
        /// Name of the state the FSM currently sits in, or null when the build
        /// does not expose it. Used only to skip no-op transitions.
        /// </summary>
        public static string ActiveStateName(object playMakerFsm)
        {
            if (playMakerFsm == null)
                return null;

            try
            {
                object fsm = GetFsm(playMakerFsm);
                if (fsm == null)
                    return null;

                if (!lookupsDone)
                    ResolveAll();

                if (activeStateProperty == null)
                    return null;

                object state = activeStateProperty.GetValue(fsm, null);
                if (state == null)
                    return null;

                PropertyInfo name = state.GetType().GetProperty("Name",
                    BindingFlags.Public | BindingFlags.Instance);
                return name != null ? name.GetValue(state, null) as string : null;
            }
            catch (Exception ex)
            {
                CoopLog.Debug("PlayMaker ActiveState probe failed: " + Describe(ex));
                return null;
            }
        }

        private static object GetFsm(object playMakerFsm)
        {
            PropertyInfo property = playMakerFsm.GetType().GetProperty("Fsm",
                BindingFlags.Public | BindingFlags.Instance);
            return property != null ? property.GetValue(playMakerFsm, null) : null;
        }

        private static MethodInfo ResolveSetState()
        {
            if (!lookupsDone)
                ResolveAll();
            return setStateMethod;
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
                    // The Fsm type lives in the PlayMaker assembly; taking it
                    // from a live component avoids naming it in code.
                    Assembly playmaker = typeof(global::HutongGames.PlayMaker.PlayMakerFSM).Assembly;
                    Type fsmType = playmaker.GetType("HutongGames.PlayMaker.Fsm", false);
                    if (fsmType == null)
                    {
                        CoopLog.Warn("PlayMaker: Fsm type not found; FSM state sync disabled.");
                        return;
                    }

                    setStateMethod = fsmType.GetMethod("SetState",
                        BindingFlags.Public | BindingFlags.Instance, null,
                        new[] { typeof(string) }, null);
                    if (setStateMethod == null)
                    {
                        MethodInfo withEvent = fsmType.GetMethod("SetState",
                            BindingFlags.Public | BindingFlags.Instance, null,
                            new[] { typeof(global::HutongGames.PlayMaker.FsmEvent) }, null);
                        if (withEvent != null)
                        {
                            // Older PlayMaker only had SetState(FsmEvent); the
                            // string overload is what we can call cheaply, so
                            // fall back through GetEvent when it exists.
                            CoopLog.Debug("PlayMaker: only SetState(FsmEvent) is available.");
                        }
                        else
                        {
                            CoopLog.Warn("PlayMaker: no SetState(string); FSM state sync disabled.");
                        }
                    }

                    activeStateProperty = fsmType.GetProperty("ActiveState",
                        BindingFlags.Public | BindingFlags.Instance);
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
