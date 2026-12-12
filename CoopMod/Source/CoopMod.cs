using System;
using MSCLoader;
using MscCoop.Game;
using MscCoop.Net;
using Steamworks;
using UnityEngine;

namespace MscCoop
{
    /// <summary>
    /// MSCLoader entry point for the co-op mod.
    /// </summary>
    public sealed class CoopMod : Mod
    {
        public override string ID { get { return "MscCoop"; } }
        public override string Name { get { return "MSC Co-op"; } }
        public override string Version { get { return "0.3.1"; } }
        public override string Author { get { return "msccoop"; } }
        public override string Description
        {
            get { return "Co-op multiplayer for My Summer Car over Steam. Invite friends through the Steam overlay."; }
        }

        private static bool menuHooked;

        public override void ModSetup()
        {
            SetupFunction(Setup.OnMenuLoad, OnMenuLoad);
            SetupFunction(Setup.OnLoad, OnGameLoad);
            SetupFunction(Setup.PostLoad, OnGamePostLoad);
            SetupFunction(Setup.Update, OnUpdate);
            SetupFunction(Setup.OnGUI, OnGui);
            SetupFunction(Setup.OnSave, OnSave);
            SetupFunction(Setup.ModSettings, OnModSettings);
        }

        private void OnMenuLoad()
        {
            CoopNet.SettingsFolder = ModLoader.GetModSettingsFolder(this);
            if (!menuHooked)
            {
                ConsoleCommand.Add(new CoopCommand());
                menuHooked = true;
            }
            CoopNet.Ensure().OnMenuEntered();
        }

        private void OnGameLoad()
        {
            CoopNet net = CoopNet.Ensure();
            net.Initialize();
            net.EnterGame();
        }

        private void OnGamePostLoad()
        {
            CoopNet net = CoopNet.Ensure();
            // The world is fully loaded here: build the registry so handshakes
            // and snapshots have something to refer to.
            GameObject[] roots = UnityEngine.Object.FindObjectsOfType<GameObject>();
            net.Registry.RescanAll(roots);
            CoopLog.Info("World registry ready: " + net.Registry.Count + " synchronised objects.");
        }

        private void OnUpdate()
        {
            CoopNet net = CoopNet.Instance;
            if (net == null)
                return;

            if (Input.GetKeyDown(KeyCode.F8))
                CoopHud.Toggle();

            // Enter sends the typed message; Escape closes the overlay.
            if (CoopHud.ChatOpen)
            {
                if (Input.GetKeyDown(KeyCode.Return))
                    CoopHud.SubmitChat(net);
                else if (Input.GetKeyDown(KeyCode.Escape))
                    CoopHud.Toggle();
            }
        }

        private void OnGui()
        {
            CoopHud.Draw(CoopNet.Instance);
        }

        /// <summary>
        /// Saving while connected is allowed, but warn when the peer is mid-
        /// session: MSC reloads the world and every object gets re-registered,
        /// which the other side sees as a burst of state.
        /// </summary>
        private void OnSave()
        {
            CoopNet net = CoopNet.Instance;
            if (net != null && net.IsConnected)
                CoopLog.Info("Game saved during a co-op session. Both players should save at the same point to stay in sync.");
        }

        private void OnModSettings()
        {
            Settings.AddHeader("MSC Co-op");
            Settings.AddText("Invite friends with Shift+Tab (Steam overlay).");
            Settings.AddButton("Host game", delegate
            {
                CoopNet net = CoopNet.Instance;
                if (net != null) net.HostGame();
            });
            Settings.AddButton("Steam invite dialog", delegate
            {
                CoopNet net = CoopNet.Instance;
                if (net != null) net.Invite();
            });
            Settings.AddButton("Leave session", delegate
            {
                CoopNet net = CoopNet.Instance;
                if (net != null) net.Leave();
            });
        }
    }

    /// <summary>Console command: "coop" plus subcommands.</summary>
    internal sealed class CoopCommand : ConsoleCommand
    {
        public override string Name { get { return "coop"; } }
        public override string Help { get { return "coop host|join|invite|leave|status|dump|save|pushsave|progress|help"; } }

        public override void Run(string[] args)
        {
            CoopNet net = CoopNet.Instance;
            if (net == null)
            {
                ModConsole.Error("Co-op is not initialized yet (start the game first).");
                return;
            }

            string sub = args.Length > 0 && args[0] != null ? args[0].ToLowerInvariant() : "status";
            switch (sub)
            {
                case "host":
                    net.HostGame();
                    break;
                case "join":
                    if (args.Length > 1)
                    {
                        ulong lobbyId;
                        if (ulong.TryParse(args[1], out lobbyId))
                            SteamLobbyJoin(net, lobbyId);
                        else
                            ModConsole.Error("Usage: coop join <lobbyId> or accept an invite from the overlay.");
                    }
                    else
                    {
                        ModConsole.Print("Accept a Steam invite, or use: coop join <lobbyId>");
                    }
                    break;
                case "invite":
                    net.Invite();
                    break;
                case "leave":
                    net.Leave();
                    break;
                case "dump":
                    if (net.Registry != null)
                        ModConsole.Print(net.Registry.Dump());
                    break;
                case "save":
                    // Client: pull the host's save slot.
                    net.Saves.RequestFromHost();
                    ModConsole.Print("Save: " + net.Saves.Status);
                    break;
                case "pushsave":
                    // Host: send our slot to everybody in the session.
                    net.Saves.PushToClients();
                    ModConsole.Print("Save: " + net.Saves.Status);
                    break;
                case "progress":
                    ModConsole.Print("Story globals tracked: " + net.Progress.TrackedCount +
                        ", applied from host: " + net.Progress.AppliedCount);
                    ModConsole.Print("Save slot: " + MscCoop.Game.SaveFiles.Describe());
                    break;
                case "status":
                    PrintStatus(net);
                    break;
                default:
                    ModConsole.Print(Help);
                    break;
            }
        }

        private static void SteamLobbyJoin(CoopNet net, ulong lobbyId)
        {
            // Session exposes the lobby through CoopNet; joining goes through
            // the same path the overlay invite uses.
            net.JoinLobbyById(lobbyId);
        }

        private static void PrintStatus(CoopNet net)
        {
            ModConsole.Print("<b>MSC Co-op status</b>");
            ModConsole.Print("Steam: " + (net.SteamAvailable ? "OK" : "unavailable"));
            ModConsole.Print("Role: " + (net.IsConnected ? (net.IsHost ? "host" : "client") : "idle"));
            ModConsole.Print("Players: " + net.PeerCount);
            ModConsole.Print("Registry: " + (net.Registry != null ? net.Registry.Count : 0) + " objects");
            ModConsole.Print("Story globals: " + net.Progress.TrackedCount);
            ModConsole.Print("Save: " + net.Saves.Status);
        }
    }
}
