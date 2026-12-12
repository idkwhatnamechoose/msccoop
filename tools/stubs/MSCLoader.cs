// Build-time stub: MSCLoader public API used by the co-op mod.
// Derived from MSCModLoader sources (MSCLoader/MSCLoader) on master.
using System;
using UnityEngine;

namespace MSCLoader
{
    public abstract class Mod
    {
        public abstract string ID { get; }
        public virtual string Name { get { return ID; } }
        public abstract string Version { get; }
        public abstract string Author { get; }
        public virtual string Description { get; set; }
        public virtual Game SupportedGames { get { return Game.MySummerCar; } }

        public enum Setup
        {
            OnNewGame, OnMenuLoad, PreLoad, OnLoad, PostLoad, OnSave, OnGUI, Update, FixedUpdate,
            OnModEnabled, OnModDisabled, ModSettingsLoaded, ModSettings
        }

        public virtual void ModSetup() { }
        public void SetupFunction(Setup functionType, Action function) { }
        public void SetupFunction(Setup functionType, Action function, string customStatusText) { }
    }

    // Values are not cosmetic: MSCLoader does
    //     if ((m.SupportedGames & currentGame) == 0)  ->  "not compatible"
    // and the game's own enum starts at 1, so a mod compiled against a stub
    // with MySummerCar = 0 would mismatch the loader's bit test.
    public enum Game { MySummerCar = 1, MyWinterCar = 2, MySummerCar_And_MyWinterCar = 3 }
    public enum CurrentScene { MainMenu, NewGameIntro, Game, Ending }

    public static class ModLoader
    {
        public static CurrentScene CurrentScene { get { return CurrentScene.MainMenu; } }
        public static Game CurrentGame { get { return Game.MySummerCar; } }
        public static bool CheckSteam() { return true; }
        public static string GetModSettingsFolder(Mod mod) { return string.Empty; }
        public static string GetModAssetsFolder(Mod mod) { return string.Empty; }
    }

    public static class ModConsole
    {
        public static void Print(string str) { }
        public static void Print(object obj) { }
        public static void Error(string str) { }
        public static void Warning(string str) { }
    }

    public abstract class ConsoleCommand
    {
        public abstract string Name { get; }
        public abstract string Help { get; }
        public virtual bool ShowInHelp { get { return true; } }
        public virtual string Alias { get { return null; } }
        public abstract void Run(string[] args);
        public static void Add(ConsoleCommand cmd) { }
    }

    public class SettingsHeader { }
    public class SettingsText { }
    public class SettingsButton { }

    public class SettingsCheckBox
    {
        public bool GetValue() { return false; }
        public void SetValue(bool value) { }
    }

    public class SettingsTextBox
    {
        public string GetValue() { return string.Empty; }
        public void SetValue(string value) { }
    }

    public class SettingsDropDownList
    {
        public int GetSelectedItemIndex() { return 0; }
        public string GetSelectedItemName() { return string.Empty; }
        public void SetSelectedItemIndex(int value) { }
    }

    public class SettingsSlider
    {
        public float GetValue() { return 0f; }
        public void SetValue(float value) { }
    }

    public static class Settings
    {
        public static SettingsHeader AddHeader(string HeaderTitle, bool collapsedByDefault = false, bool visibleByDefault = true) { return null; }
        public static SettingsText AddText(string text, bool visibleByDefault = true) { return null; }
        public static SettingsButton AddButton(string name, Action onClick, bool visibleByDefault = true) { return null; }
        public static SettingsCheckBox AddCheckBox(string settingID, string name, bool value = false, Action onValueChanged = null, bool visibleByDefault = true) { return null; }
        public static SettingsSlider AddSlider(string settingID, string name, float minValue, float maxValue, float value = 0f, Action onValueChanged = null, int decimalPoints = 2, bool visibleByDefault = true) { return null; }
        public static SettingsTextBox AddTextBox(string settingID, string name, string value, string placeholderText, bool visibleByDefault = true) { return null; }
        public static SettingsDropDownList AddDropDownList(string settingID, string name, string[] arrayOfItems, int defaultSelected = 0, Action OnSelectionChanged = null, bool visibleByDefault = true) { return null; }
    }

    public class SettingsKeybind
    {
        public KeyCode GetKeyValue { get { return KeyCode.None; } }
        public KeyCode GetModifierValue { get { return KeyCode.None; } }
        public string GetKeybindValue { get { return string.Empty; } }
        public bool GetKeybind() { return false; }
        public bool GetKeybindDown() { return false; }
        public bool GetKeybindUp() { return false; }
    }

    public static class Keybind
    {
        public static SettingsKeybind Add(string id, string name, KeyCode key) { return null; }
        public static SettingsKeybind Add(string id, string name, KeyCode key, KeyCode modifier) { return null; }
    }

    public class MsgBoxBtn { }

    public class ModUI
    {
        public static MsgBoxBtn CreateMessageBoxBtn(string ButtonText, Action ifClicked = null, bool noClosing = false) { return null; }
        public static void ShowMessage(string message) { }
        public static void ShowYesNoMessage(string message, Action ifYes) { }
        public static void ShowCustomMessage(string message, string title, MsgBoxBtn[] buttons) { }
        public static GameObject CreateCanvas(string name, bool dontDestroyOnLoad = false) { return null; }
    }

    public static class PlayMakerExtensions
    {
        public static HutongGames.PlayMaker.PlayMakerFSM GetPlayMaker(this GameObject go, string playmakerName) { return null; }
        public static HutongGames.PlayMaker.PlayMakerFSM[] GetPlayMakers(this GameObject go) { return new HutongGames.PlayMaker.PlayMakerFSM[0]; }
        public static bool FsmInject(this HutongGames.PlayMaker.PlayMakerFSM fsm, string stateName, Action hook, bool everyFrame = false, int index = -1, bool replace = false) { return true; }
        public static HutongGames.PlayMaker.FsmState GetState(this HutongGames.PlayMaker.PlayMakerFSM pm, string stateName) { return null; }
        public static HutongGames.PlayMaker.FsmState GetState(this HutongGames.PlayMaker.PlayMakerFSM pm, int index) { return null; }
        public static void InitializeFSM(this HutongGames.PlayMaker.PlayMakerFSM pm) { }
        public static bool FsmInject(this GameObject go, string stateName, Action hook, bool everyFrame = false, int index = -1, bool replace = false) { return true; }
    }

    public static class LoadAssets
    {
        public static void MakeGameObjectPickable(GameObject go) { }
    }
}
