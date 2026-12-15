using Scarlett.Services;
using Xunit;
using Kind = Scarlett.Services.GamepadLeftOffRules.Kind;
using Rules = Scarlett.Services.GamepadLeftOffRules;
using State = Scarlett.Services.GamepadLeftOffRules.InterfaceState;

namespace Scarlett.Tests
{
    /// <summary>A gamepad that Windows left switched off after a refused or slow switch-off (GamepadLeftOffRules).</summary>
    public sealed class GamepadLeftOffTests
    {
        [Fact]
        public void ProblemTwentyTwoIsSwitchedOff()
        {
            Assert.Equal(State.Disabled, Rules.FromStatus(found: true, problem: 22));
            Assert.Equal(State.Running, Rules.FromStatus(found: true, problem: 0));
            Assert.Equal(State.Running, Rules.FromStatus(found: true, problem: 10));
            Assert.Equal(State.Absent, Rules.FromStatus(found: false, problem: 0));
        }

        [Fact]
        public void LeftOffWithNothingMeaningItOffIsSwitchedOn() =>
            Assert.Equal(Kind.SwitchOn, Rules.Decide(State.Disabled, installed: true, meantOff: false, tries: 0));

        [Fact]
        public void OffOnPurposeStaysOff() =>
            Assert.Equal(Kind.Nothing, Rules.Decide(State.Disabled, installed: true, meantOff: true, tries: 0));

        [Fact]
        public void WithoutTheTasksNothingIsDone() =>
            Assert.Equal(Kind.Nothing, Rules.Decide(State.Disabled, installed: false, meantOff: false, tries: 0));

        [Fact]
        public void OnlyASwitchedOffGamepadIsSwitchedOn()
        {
            foreach (var state in new[] { State.Running, State.Absent, State.Unknown })
                Assert.Equal(Kind.Nothing, Rules.Decide(state, installed: true, meantOff: false, tries: 0));
        }

        [Fact]
        public void StopsAfterThreeSwitchOnsThatDidNotTake()
        {
            Assert.Equal(Kind.SwitchOn, Rules.Decide(State.Disabled, true, false, Rules.MaxTries - 1));
            Assert.Equal(Kind.GiveUp, Rules.Decide(State.Disabled, true, false, Rules.MaxTries));
        }

        [Fact]
        public void TheInterfaceIsReadFromTheSwitchOnTask()
        {
            const string xml = """
                <?xml version="1.0" encoding="UTF-16"?>
                <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
                  <Actions Context="Author">
                    <Exec>
                      <Command>conhost.exe</Command>
                      <Arguments>--headless pnputil.exe /enable-device "USB\VID_17EF&amp;PID_61EB&amp;MI_00\7&amp;194b9d2e&amp;0&amp;0000"</Arguments>
                    </Exec>
                  </Actions>
                </Task>
                """;
            Assert.Equal(@"USB\VID_17EF&PID_61EB&MI_00\7&194b9d2e&0&0000", Rules.InterfaceFromTaskXml(xml));
        }

        [Fact]
        public void QuotesWrittenAsEntitiesAreRead() =>
            Assert.Equal(@"USB\VID_0B05&PID_1B4C&MI_00\7&1&0&0000",
                Rules.InterfaceFromTaskXml("<Arguments>--headless pnputil.exe /enable-device &quot;USB\\VID_0B05&amp;PID_1B4C&amp;MI_00\\7&amp;1&amp;0&amp;0000&quot;</Arguments>"));

        [Fact]
        public void NoTaskNoInterface()
        {
            Assert.Null(Rules.InterfaceFromTaskXml(""));
            Assert.Null(Rules.InterfaceFromTaskXml("ERROR: The system cannot find the file specified."));
        }
    }
}
