using Unverum;

namespace Unverum.Tests
{
    /// <summary>The Mod Manager tab's busy/idle state machine and which controls each state enables.</summary>
    public class ManagerStateMachineTests
    {
        private const string Dbfz = "Dragon Ball FighterZ";
        private const string Smtv = "Shin Megami Tensei V";
        private const string Ggst = "Guilty Gear -Strive-";

        private static readonly ManagerState[] Busy =
        {
            ManagerState.CheckingUpdates,
            ManagerState.SettingUp,
            ManagerState.Building,
            ManagerState.SwitchingGame
        };

        public static TheoryData<ManagerState> BusyStates()
        {
            var data = new TheoryData<ManagerState>();
            foreach (var state in Busy)
                data.Add(state);
            return data;
        }

        [Fact]
        public void StartsIdle()
        {
            var machine = new ManagerStateMachine();
            Assert.Equal(ManagerState.Idle, machine.State);
            Assert.True(machine.IsIdle);
        }

        [Theory]
        [MemberData(nameof(BusyStates))]
        public void EveryOperationStartsFromIdleAndReturnsToIdle(ManagerState state)
        {
            var machine = new ManagerStateMachine();
            Assert.True(machine.TryTransition(state));
            Assert.Equal(state, machine.State);
            Assert.False(machine.IsIdle);
            Assert.True(machine.TryTransition(ManagerState.Idle));
            Assert.True(machine.IsIdle);
        }

        [Theory]
        [MemberData(nameof(BusyStates))]
        public void CannotStartAnotherOperationWhileBusy(ManagerState running)
        {
            foreach (var next in Busy)
            {
                if (running == ManagerState.SwitchingGame && next == ManagerState.CheckingUpdates)
                    continue; // the one allowed hand-over, tested separately
                var machine = new ManagerStateMachine();
                machine.TryTransition(running);
                Assert.False(machine.TryTransition(next), $"{running} -> {next} should be rejected");
                Assert.Equal(running, machine.State);
            }
        }

        [Fact]
        public void BuildIsRejectedWhileCheckingUpdates()
        {
            var machine = new ManagerStateMachine();
            Assert.True(machine.TryTransition(ManagerState.CheckingUpdates));
            Assert.False(machine.TryTransition(ManagerState.Building));
            Assert.Equal(ManagerState.CheckingUpdates, machine.State);
        }

        [Fact]
        public void GameSwitchHandsOverToUpdateCheck()
        {
            var machine = new ManagerStateMachine();
            Assert.True(machine.TryTransition(ManagerState.SwitchingGame));
            Assert.True(machine.TryTransition(ManagerState.CheckingUpdates));
            Assert.Equal(ManagerState.CheckingUpdates, machine.State);
            Assert.False(machine.TryTransition(ManagerState.SwitchingGame));
        }

        [Fact]
        public void IdleToIdleIsNotATransition()
        {
            Assert.False(ManagerStateMachine.CanTransition(ManagerState.Idle, ManagerState.Idle));
        }

        [Theory]
        [MemberData(nameof(BusyStates))]
        public void ReturnToIdleAlwaysWorks(ManagerState state)
        {
            var machine = new ManagerStateMachine();
            machine.TryTransition(state);
            machine.ReturnToIdle();
            Assert.True(machine.IsIdle);
            machine.ReturnToIdle();
            Assert.True(machine.IsIdle);
        }

        [Fact]
        public void TransitionTableIsExactlyAsDocumented()
        {
            foreach (var from in Enum.GetValues<ManagerState>())
                foreach (var to in Enum.GetValues<ManagerState>())
                {
                    var expected = from != to
                        && (to == ManagerState.Idle
                            || from == ManagerState.Idle
                            || (from == ManagerState.SwitchingGame && to == ManagerState.CheckingUpdates));
                    Assert.Equal(expected, ManagerStateMachine.CanTransition(from, to));
                }
        }

        [Theory]
        [MemberData(nameof(BusyStates))]
        public void BusyStatesDisableEveryControl(ManagerState state)
        {
            Assert.Equal(ManagerControls.None, ManagerStateMachine.EnabledControls(state, Ggst, true));
            Assert.Equal(ManagerControls.None, ManagerStateMachine.EnabledControls(state, Dbfz, true));
        }

        [Fact]
        public void IdleEnablesEverythingForAReadyGame()
        {
            Assert.Equal(ManagerControls.All, ManagerStateMachine.EnabledControls(ManagerState.Idle, Ggst, true));
        }

        [Fact]
        public void IdleKeepsLaunchDisabledUntilSetUp()
        {
            var enabled = ManagerStateMachine.EnabledControls(ManagerState.Idle, Ggst, false);
            Assert.False(enabled.HasFlag(ManagerControls.LaunchButton));
            Assert.Equal(ManagerControls.All & ~ManagerControls.LaunchButton, enabled);
        }

        [Theory]
        [InlineData(Dbfz)]
        [InlineData("dragon ball fighterz")]
        public void IdleKeepsLauncherOptionsDisabledForDbfz(string game)
        {
            var enabled = ManagerStateMachine.EnabledControls(ManagerState.Idle, game, true);
            Assert.False(enabled.HasFlag(ManagerControls.LauncherOptionsBox));
            Assert.Equal(ManagerControls.All & ~ManagerControls.LauncherOptionsBox, enabled);
        }

        [Fact]
        public void AllCoversTheTenManagerControls()
        {
            var count = 0;
            foreach (var flag in Enum.GetValues<ManagerControls>())
                if (flag != ManagerControls.None && flag != ManagerControls.All && ManagerControls.All.HasFlag(flag))
                    count++;
            Assert.Equal(10, count);
        }

        [Theory]
        [InlineData(Ggst, null, true, 0, false)]          // never set up
        [InlineData(Ggst, "", true, 0, false)]
        [InlineData(Ggst, @"C:\mods", false, 0, false)]   // launcher exe missing
        [InlineData(Ggst, @"C:\mods", false, 1, false)]   // Steam still needs the exe path
        [InlineData(Ggst, @"C:\mods", true, 0, true)]
        [InlineData(Ggst, @"C:\mods", true, 1, true)]
        [InlineData(Smtv, @"C:\mods", false, 1, true)]    // SMTV Hardware only builds, no launcher
        [InlineData(Smtv, null, false, 1, false)]
        [InlineData(Smtv, @"C:\mods", false, 0, false)]   // SMTV Emulator needs the emulator exe
        [InlineData(Smtv, @"C:\mods", true, 0, true)]
        public void LaunchReadiness(string game, string modsFolder, bool launcherExists, int launcherOption, bool expected)
        {
            Assert.Equal(expected, ManagerStateMachine.IsLaunchReady(game, modsFolder, launcherExists, launcherOption));
        }
    }
}
