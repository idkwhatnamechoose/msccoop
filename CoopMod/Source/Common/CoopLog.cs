using System;
using MSCLoader;
using UnityEngine;

namespace MscCoop
{
    /// <summary>
    /// Thin logging facade. Everything goes to the MSCLoader console (F12)
    /// so users can diagnose connection problems without a debugger.
    /// </summary>
    internal static class CoopLog
    {
        public static bool Verbose = false;

        private static void Line(string tag, string text)
        {
            ModConsole.Print("[<b>MSC Co-op</b>] [" + tag + "] " + text);
        }

        public static void Info(string text)
        {
            Line("info", text);
        }

        public static void Warn(string text)
        {
            Line("warn", text);
        }

        public static void Error(string text)
        {
            ModConsole.Error("[<b>MSC Co-op</b>] [error] " + text);
        }

        public static void Debug(string text)
        {
            if (Verbose)
                Line("debug", text);
        }

        /// <summary>
        /// Logs an exception with context; never rethrows. Networking code must
        /// never take the game down because one packet was malformed.
        /// </summary>
        public static void Exception(string context, Exception ex)
        {
            if (ex == null)
            {
                Error(context + ": unknown error");
                return;
            }
            Error(context + ": " + ex.GetType().Name + ": " + ex.Message);
            if (Verbose && ex.StackTrace != null)
                ModConsole.Print(ex.StackTrace);
        }
    }

    /// <summary>
    /// Formatting helpers that work on the old Mono runtime shipped with MSC
    /// (no string interpolation on some code paths, no FormattableString).
    /// </summary>
    internal static class Fmt
    {
        public static string Vec(Vector3 v)
        {
            return string.Format("({0:0.00}, {1:0.00}, {2:0.00})", v.x, v.y, v.z);
        }

        public static string SteamId(ulong id)
        {
            return id.ToString();
        }
    }
}
