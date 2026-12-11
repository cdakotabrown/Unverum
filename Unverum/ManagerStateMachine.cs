using System;

namespace Unverum
{
    /// <summary>
    /// What the Mod Manager tab is busy doing. Only one long operation runs at a time.
    /// </summary>
    public enum ManagerState
    {
        /// <summary>Nothing running; the user can interact with the manager tab.</summary>
        Idle,
        /// <summary>Checking GameBanana for mod updates (on startup, Update Mods, and after a game switch).</summary>
        CheckingUpdates,
        /// <summary>Running the Setup flow for the current game (dialogs, file pickers).</summary>
        SettingUp,
        /// <summary>Building the mod loadout before launching.</summary>
        Building,
        /// <summary>Switching the current game; always followed by an update check.</summary>
        SwitchingGame
    }

    /// <summary>
    /// The Mod Manager tab controls whose enabled state depends on <see cref="ManagerState"/>.
    /// </summary>
    [Flags]
    public enum ManagerControls
    {
        None = 0,
        GameBox = 1 << 0,
        ModGrid = 1 << 1,
        ConfigButton = 1 << 2,
        LaunchButton = 1 << 3,
        OpenModsButton = 1 << 4,
        UpdateButton = 1 << 5,
        EditLoadoutsButton = 1 << 6,
        LoadoutsBox = 1 << 7,
        LauncherOptionsBox = 1 << 8,
        ModGridSearchButton = 1 << 9,
        All = GameBox | ModGrid | ConfigButton | LaunchButton | OpenModsButton | UpdateButton
            | EditLoadoutsButton | LoadoutsBox | LauncherOptionsBox | ModGridSearchButton
    }

    /// <summary>
    /// Explicit busy/idle state machine for the Mod Manager tab. Free of WPF so it can be unit tested;
    /// MainWindow applies <see cref="EnabledControls"/> to the actual controls after each transition.
    /// </summary>
    public class ManagerStateMachine
    {
        public const string DragonBallFighterZ = "Dragon Ball FighterZ";
        public const string ShinMegamiTenseiV = "Shin Megami Tensei V";

        public ManagerState State { get; private set; } = ManagerState.Idle;

        public bool IsIdle => State == ManagerState.Idle;

        /// <summary>
        /// Whether <paramref name="from"/> may move to <paramref name="to"/>. Every operation starts from Idle
        /// (so a second operation can't start while one runs), every operation may return to Idle,
        /// and a game switch hands over to the update check that follows it.
        /// </summary>
        public static bool CanTransition(ManagerState from, ManagerState to)
        {
            if (from == to)
                return false;
            if (to == ManagerState.Idle)
                return true;
            if (from == ManagerState.Idle)
                return true;
            return from == ManagerState.SwitchingGame && to == ManagerState.CheckingUpdates;
        }

        /// <summary>
        /// Moves to <paramref name="to"/> if allowed. Returns false and leaves the state unchanged otherwise,
        /// e.g. starting a build while an update check runs.
        /// </summary>
        public bool TryTransition(ManagerState to)
        {
            if (!CanTransition(State, to))
                return false;
            State = to;
            return true;
        }

        /// <summary>Returns to Idle from any state. Safe to call from finally blocks.</summary>
        public void ReturnToIdle()
        {
            State = ManagerState.Idle;
        }

        /// <summary>
        /// Whether the current game is set up enough for the Launch (or SMTV Hardware "Build") button:
        /// it needs a mods folder, and a launcher exe unless it's SMTV on hardware (which only builds).
        /// </summary>
        public static bool IsLaunchReady(string game, string modsFolder, bool launcherExists, int launcherOptionIndex)
        {
            if (String.IsNullOrEmpty(modsFolder))
                return false;
            if (IsGame(game, ShinMegamiTenseiV) && launcherOptionIndex == 1)
                return true;
            return launcherExists;
        }

        /// <summary>
        /// Which manager controls are enabled in <paramref name="state"/>. Everything is disabled while busy.
        /// When idle, Launch needs <paramref name="launchReady"/> and the launcher option box stays
        /// disabled for Dragon Ball FighterZ (its launch method isn't user-selectable).
        /// </summary>
        public static ManagerControls EnabledControls(ManagerState state, string game, bool launchReady)
        {
            if (state != ManagerState.Idle)
                return ManagerControls.None;
            var enabled = ManagerControls.All;
            if (!launchReady)
                enabled &= ~ManagerControls.LaunchButton;
            if (IsGame(game, DragonBallFighterZ))
                enabled &= ~ManagerControls.LauncherOptionsBox;
            return enabled;
        }

        private static bool IsGame(string game, string name)
        {
            return name.Equals(game, StringComparison.InvariantCultureIgnoreCase);
        }
    }
}
