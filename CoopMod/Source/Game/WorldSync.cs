using System;
using HutongGames.PlayMaker;
using MscCoop.Net;
using UnityEngine;

namespace MscCoop.Game
{
    /// <summary>
    /// Host-authoritative world state: time of day, day counter and money.
    ///
    /// The host samples the game every second and broadcasts compact blocks.
    /// Clients are *steered* rather than teleported: when the local clock
    /// drifts from the host's, the client nudges its own clock by adjusting
    /// the length of the current in-game block (the same mechanism the game
    /// uses internally). Jumping is only a last resort and is rate limited.
    /// </summary>
    internal sealed class WorldSync
    {
        private const float TimeInterval = 1f;
        private const float MoneyInterval = 2f;

        private readonly CoopNet net;
        private readonly NetWriter writer = new NetWriter();

        private Session session;
        private float nextTime;
        private float nextMoney;

        // Sun FSM handles (host samples, client writes).
        // The sun FSM ("MAP/SUN/Pivot/SUN") exposes the clock as Time=day,
        // and the "Clock" FSM carries Hour/Minutes for the wall clocks.
        private FsmInt day;
        private FsmInt hour;
        private FsmFloat minutes;

        private FsmFloat playerMoney;

        private bool bound;
        private float lastHostSyncAt;
        private double lastAppliedHostValue = -1;
        private double localClockStart;
        private float lastJumpAt = -100f;

        public WorldSync(CoopNet net)
        {
            this.net = net;
        }

        public void AttachSession(Session newSession)
        {
            session = newSession;
        }

        public void Reset()
        {
            lastHostSyncAt = 0f;
            lastAppliedHostValue = -1;
        }

        private void Bind()
        {
            if (bound)
                return;
            bound = true;

            GameObject sun = GameObject.Find("MAP/SUN/Pivot/SUN");
            if (sun != null)
            {
                PlayMakerFSM clock = FindFsm(sun, "Clock");
                if (clock != null)
                {
                    hour = clock.FsmVariables.FindFsmInt("Hour");
                    minutes = clock.FsmVariables.FindFsmFloat("Minutes");
                }
                PlayMakerFSM color = FindFsm(sun, "Color");
                if (color != null)
                {
                    day = color.FsmVariables.FindFsmInt("Time");
                }
            }

            var globals = PlayMakerGlobals.Instance;
            if (globals != null)
                playerMoney = globals.Variables.FindFsmFloat("PlayerMoney");

            if (hour == null || minutes == null || day == null)
                CoopLog.Warn("Time-of-day FSMs not found; clock sync disabled.");
        }

        private static PlayMakerFSM FindFsm(GameObject go, string name)
        {
            PlayMakerFSM[] fsms = go.GetComponents<PlayMakerFSM>();
            for (int i = 0; i < fsms.Length; i++)
            {
                if (fsms[i] != null && fsms[i].FsmName == name)
                    return fsms[i];
            }
            return null;
        }

        // ---------------------------------------------------------------- tick

        public void Tick(float now)
        {
            if (session == null || !session.IsConnected)
                return;

            Bind();

            if (session.IsHost)
            {
                if (now >= nextTime)
                {
                    nextTime = now + TimeInterval;
                    SendTime();
                }
                if (now >= nextMoney)
                {
                    nextMoney = now + MoneyInterval;
                    SendMoney();
                }
            }
        }

        private void SendTime()
        {
            if (hour == null || minutes == null || day == null)
                return;

            writer.Reset();
            writer.WriteByte((byte)PacketType.WorldClock);
            writer.WriteByte((byte)Mathf.Clamp(day.Value, 0, 255));
            writer.WriteByte((byte)Mathf.Clamp(hour.Value, 0, 23));
            writer.WriteUShort((ushort)Mathf.Clamp(Mathf.RoundToInt(minutes.Value * 6f), 0, 1439));
            session.Broadcast(writer.ToArray(), writer.Length, false);
        }

        private void SendMoney()
        {
            if (playerMoney == null)
                return;
            writer.Reset();
            writer.WriteByte((byte)PacketType.MoneyState);
            writer.WriteFloat(playerMoney.Value);
            session.Broadcast(writer.ToArray(), writer.Length, true);
        }

        // ------------------------------------------------------------- packets

        public bool HandlePacket(ulong origin, PacketType type, NetReader reader)
        {
            if (type == PacketType.WorldClock)
            {
                if (session == null || session.IsHost)
                    return true;
                byte hostDay = reader.ReadByte();
                byte hostHour = reader.ReadByte();
                ushort hostMinutes = reader.ReadUShort();
                ApplyClock(hostDay, hostHour, hostMinutes);
                return true;
            }
            if (type == PacketType.MoneyState)
            {
                float money = reader.ReadFloat();
                if (playerMoney == null)
                    Bind();
                if (playerMoney != null)
                    playerMoney.Value = money;
                return true;
            }
            return false;
        }

        private void ApplyClock(byte hostDay, byte hostHour, ushort hostMinutes)
        {
            if (hour == null || minutes == null || day == null)
                return;

            lastHostSyncAt = Time.realtimeSinceStartup;
            double hostTotal = hostDay * 24.0 * 60.0 + hostHour * 60.0 + hostMinutes / 6.0;
            double localTotal = day.Value * 24.0 * 60.0 + hour.Value * 60.0 + minutes.Value;

            if (lastAppliedHostValue < 0)
            {
                lastAppliedHostValue = localTotal;
                localClockStart = Time.realtimeSinceStartup;
            }

            double drift = hostTotal - localTotal;
            if (Math.Abs(drift) < 1.0)
                return;

            if (Math.Abs(drift) > 3.0 && Time.realtimeSinceStartup - lastJumpAt > 2f)
            {
                // Big drift: jump straight to the host's time by nudging the
                // minute value; gameplay consequences are the same as sleeping.
                lastJumpAt = Time.realtimeSinceStartup;
                SetLocalTime(hostTotal);
                CoopLog.Debug("Clock jumped by " + drift.ToString("0.0") + " min to match host");
                return;
            }

            // Small drift: speed up or slow down the current block.
            lastAppliedHostValue = hostTotal;
            double desired = hostTotal;
            double local = localTotal;
            double rate = drift > 0 ? 1.05 : 0.95;
            SetLocalTime(local + (DesiredStep(desired, local) * rate));
        }

        private double DesiredStep(double desired, double local)
        {
            // Aim at the host's value with a tiny bias so we converge.
            double delta = desired - local;
            double maxStep = 0.02; // in-game minutes per second
            if (delta > maxStep) return maxStep;
            if (delta < -maxStep) return -maxStep;
            return delta;
        }

        private void SetLocalTime(double totalMinutes)
        {
            if (totalMinutes < 0) totalMinutes = 0;
            double dayValue = Math.Floor(totalMinutes / (24.0 * 60.0));
            double within = totalMinutes - dayValue * 24.0 * 60.0;
            int hourValue = (int)Math.Floor(within / 60.0);
            double minutesValue = within - hourValue * 60.0;

            day.Value = (int)dayValue;
            hour.Value = hourValue;
            minutes.Value = (float)minutesValue;
            localClockStart = Time.realtimeSinceStartup;
        }
    }
}
