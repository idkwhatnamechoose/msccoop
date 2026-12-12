using System;
using MSCLoader;
using UnityEngine;

namespace MscCoop
{
    /// <summary>
    /// In-game overlay: connection status, player list, chat log and a few
    /// buttons. Drawn from OnGUI so it works in the menu, while driving and
    /// while the MSCLoader console is open.
    ///
    /// The MSCLoader settings window renders over the game; we only draw here
    /// when the console is closed to avoid the main-menu PlayMaker raycasts
    /// hitting our controls (MSC fires UI events through mouse rays).
    /// </summary>
    internal static class CoopHud
    {
        private static bool visible;
        private static bool chatFocusRequested;
        private static string chatInput = string.Empty;
        private static string chatControlName = "MscCoopChatInput";
        private static readonly System.Collections.Generic.List<string> log = new System.Collections.Generic.List<string>();
        private static GUISkin skin;
        private static GUIStyle nameStyle;
        private static GUIStyle panelStyle;
        private static GUIStyle labelStyle;
        private static GUIStyle buttonStyle;
        private static GUIStyle titleStyle;

        public static GUIStyle NameStyle { get { return nameStyle; } }
        public static bool ChatOpen { get; private set; }

        public static void Toggle()
        {
            visible = !visible;
            ChatOpen = visible;
            chatFocusRequested = visible;
            if (!visible)
                chatInput = string.Empty;
            SetInputSuppressed(visible);
        }

        /// <summary>
        /// While the overlay is open the game must not receive input: typing a
        /// message would otherwise walk the player around or trigger the
        /// interaction ray. MSC itself gates the player on the PlayMaker
        /// global "PlayerInMenu" (MSCLoader's UnifiedRaycast reads it too), so
        /// flipping that is the supported way to pause input.
        /// </summary>
        public static void SetInputSuppressed(bool suppressed)
        {
            try
            {
                HutongGames.PlayMaker.PlayMakerGlobals globals = HutongGames.PlayMaker.PlayMakerGlobals.Instance;
                if (globals != null)
                {
                    HutongGames.PlayMaker.FsmBool inMenu = globals.Variables.FindFsmBool("PlayerInMenu");
                    if (inMenu != null)
                        inMenu.Value = suppressed;
                }

                Cursor.visible = suppressed || !Application.isPlaying;
                Cursor.lockState = suppressed ? CursorLockMode.None : CursorLockMode.Locked;
            }
            catch (Exception ex)
            {
                CoopLog.Exception("Suppressing input", ex);
            }
        }

        public static void SubmitChat(CoopNet net)
        {
            if (string.IsNullOrEmpty(chatInput))
                return;
            net.SendChat(chatInput);
            chatInput = string.Empty;
        }

        public static void AddLine(string line)
        {
            log.Add(line);
            if (log.Count > 12)
                log.RemoveAt(0);
        }

        public static void Draw(CoopNet net)
        {
            EnsureStyles();
            if (net == null)
                return;

            // Status lines are mirrored into our log by CoopNet.PushChat, so
            // they show up on the next frame without extra work here.

            if (!visible)
            {
                DrawStatusBadge(net);
                return;
            }

            float width = 430f;
            float height = 320f;
            Rect rect = new Rect(20f, 20f, width, height);

            // Draw above the game. Clicks are only swallowed while the pointer
            // is over the panel, so MSCLoader's own windows keep working.
            GUI.depth = -100;
            if (Event.current != null && rect.Contains(Event.current.mousePosition))
                Event.current.Use();

            GUI.Box(rect, "", panelStyle);

            GUILayout.BeginArea(new Rect(rect.x + 12f, rect.y + 10f, rect.width - 24f, rect.height - 20f));
            GUILayout.Label("MSC Co-op   [F8]", titleStyle);
            GUILayout.Label(StatusText(net), labelStyle,
                new GUILayoutOption[] { GUILayout.Height(18f) });

            for (int i = 0; i < log.Count; i++)
                GUILayout.Label(log[i], labelStyle);

            GUILayout.BeginHorizontal();
            GUI.SetNextControlName(chatControlName);
            chatInput = GUILayout.TextField(chatInput ?? string.Empty, GUILayout.Width(265f));
            if (chatFocusRequested)
            {
                GUI.FocusControl(chatControlName);
                chatFocusRequested = false;
            }
            if (GUILayout.Button("Send", buttonStyle, GUILayout.Width(70f)))
            {
                SubmitChat(net);
                chatFocusRequested = true;
            }
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            if (GUILayout.Button(net.IsConnected ? "Leave" : "Host", buttonStyle))
            {
                if (net.IsConnected) net.Leave();
                else net.HostGame();
            }
            if (GUILayout.Button("Invite (overlay)", buttonStyle))
                net.Invite();
            if (GUILayout.Button(net.LobbyId != 0UL ? "Copy lobby id" : "Join from clipboard", buttonStyle))
            {
                if (net.LobbyId != 0UL)
                {
                    GUIUtility.systemCopyBuffer = net.LobbyId.ToString();
                    AddLine("Lobby id copied: " + net.LobbyId);
                }
                else
                {
                    // Invites are the normal path; this is the fallback for
                    // players who were given an id out of band.
                    string clipboard = GUIUtility.systemCopyBuffer;
                    ulong lobbyId;
                    if (!string.IsNullOrEmpty(clipboard) && ulong.TryParse(clipboard.Trim(), out lobbyId))
                        net.JoinLobbyById(lobbyId);
                    else
                        AddLine("Clipboard does not contain a lobby id.");
                }
            }
            GUILayout.EndHorizontal();

            // Story / save slot.
            GUILayout.BeginHorizontal();
            if (net.IsConnected && !net.IsHost)
            {
                if (GUILayout.Button("Get host's save", buttonStyle))
                    net.Saves.RequestFromHost();
            }
            else if (net.IsConnected && net.IsHost)
            {
                if (GUILayout.Button("Push save", buttonStyle))
                    net.Saves.PushToClients();
            }
            else
            {
                GUILayout.Label("Save transfer: connect to a host.", labelStyle);
            }
            GUILayout.EndHorizontal();

            if (net.IsConnected)
                GUILayout.Label(net.Saves.Status + "  |  story: " + net.Progress.TrackedCount + " global(s)",
                    labelStyle);

            GUILayout.EndArea();
        }

        private static string StatusText(CoopNet net)
        {
            if (!net.SteamAvailable)
                return "Steam: unavailable";
            if (!net.IsConnected)
                return "Not connected. Host or accept an invite.";
            return (net.IsHost ? "Hosting" : "Connected") + ", players: " + net.PeerCount;
        }

        private static void DrawStatusBadge(CoopNet net)
        {
            if (!net.IsConnected)
                return;
            EnsureStyles();
            GUI.depth = -100;
            GUI.Label(new Rect(12f, Screen.height - 34f, 260f, 22f), StatusText(net), labelStyle);
        }

        private static void EnsureStyles()
        {
            if (skin != null)
                return;

            skin = ScriptableObject.CreateInstance<GUISkin>();
            Font font = Font.CreateDynamicFontFromOSFont(new string[] { "Arial", "Liberation Sans", "DejaVu Sans", "Verdana" }, 13);
            if (font != null)
                skin.font = font;

            labelStyle = new GUIStyle(GUI.skin != null ? GUI.skin.label : skin.label);
            labelStyle.fontSize = 13;
            labelStyle.normal.textColor = new Color(0.92f, 0.92f, 0.85f, 1f);
            labelStyle.wordWrap = true;

            panelStyle = new GUIStyle(GUI.skin != null ? GUI.skin.box : skin.box);
            panelStyle.normal.background = MakeTexture(new Color(0.08f, 0.1f, 0.09f, 0.86f));

            buttonStyle = new GUIStyle(GUI.skin != null ? GUI.skin.button : skin.button);
            buttonStyle.fontSize = 12;

            titleStyle = new GUIStyle(labelStyle);
            titleStyle.fontSize = 15;
            titleStyle.normal.textColor = new Color(1f, 0.87f, 0.25f, 1f);

            nameStyle = new GUIStyle(labelStyle);
            nameStyle.alignment = TextAnchor.MiddleCenter;
            nameStyle.fontSize = 12;
        }

        private static Texture2D MakeTexture(Color color)
        {
            Texture2D texture = new Texture2D(1, 1);
            texture.SetPixel(0, 0, color);
            texture.Apply();
            return texture;
        }

        public static void DrawNameTag(GUIStyle style, Vector2 screenPosition, string name, float alpha)
        {
            if (style == null || string.IsNullOrEmpty(name))
                return;
            Color old = style.normal.textColor;
            style.normal.textColor = new Color(old.r, old.g, old.b, alpha);
            Vector2 size = style.CalcSize(new GUIContent(name));
            GUI.Label(new Rect(screenPosition.x - size.x * 0.5f, screenPosition.y, size.x + 8f, size.y + 4f), name, style);
            style.normal.textColor = old;
        }
    }
}
