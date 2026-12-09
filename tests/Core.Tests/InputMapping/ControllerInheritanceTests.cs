using DynamicControls.InputMapping;
using NSubstitute;
using static DynamicControls.Core.TestHelpers.InputMapping.ControllersFileFixtures;

namespace DynamicControls.Core.Tests.InputMapping;

/// <summary>
/// Unit tests for <see cref="ControllerInheritance"/>: each controller's inheritFrom chain resolved
/// into its full mappings, controls and mirror. The controllers arrive as parsed, so each test
/// states them directly rather than through a file.
/// </summary>
public class ControllerInheritanceTests
{
    private readonly ILogger _logger = Substitute.For<ILogger>();
    private readonly ControllerInheritance _underTest;

    public ControllerInheritanceTests()
    {
        _underTest = new ControllerInheritance(_logger);
    }

    private List<ControllerConfig> Resolve(params ParsedController[] controllers) =>
        _underTest.Resolve([.. controllers]);

    [Fact]
    public void Resolve_NoInheritFrom_ControllerKeepsItsOwnMappings()
    {
        // given a controller that inherits from nothing
        var result = Resolve(ParsedControllerOf("Pad", mappings: [("A", "ButtonA"), ("B", "ButtonB")]));

        // then its mappings are its own, unchanged
        result.ShouldHaveSingleItem().Mappings.Select(m => (m.Name, m.Input)).ShouldBe([("A", "ButtonA"), ("B", "ButtonB")]);
    }

    [Fact]
    public void Resolve_LeavesTheDefaultToTheCaller()
    {
        // given two controllers
        var result = Resolve(ParsedControllerOf("3-Button"), ParsedControllerOf("6-Button"));

        // then they come back in order, and neither is marked: which is the default is the root's
        // to say
        result.Select(c => (c.Name, c.IsDefault)).ShouldBe([("3-Button", false), ("6-Button", false)]);
    }

    [Fact]
    public void Resolve_TwoControllersWithOneName_KeepsTheFirstAndLogsTheSecond()
    {
        // given two controllers sharing a name, from different files
        var result = Resolve(
            ParsedControllerOf("Pad", mappings: [("A", "ButtonA")], path: "First.xml"),
            ParsedControllerOf("Pad", mappings: [("A", "ButtonB")], path: "Second.xml"));

        // then the first is resolved, and the second is reported, against its own file, rather than
        // thrown on
        result.ShouldHaveSingleItem().Mappings.Select(m => (m.Name, m.Input)).ShouldBe([("A", "ButtonA")]);
        _logger.Received().Error(Arg.Is<string>(s => s.Contains("'Pad' in Second.xml") && s.Contains("already taken")));
    }

    [Fact]
    public void Resolve_InheritFrom_PrependsTheBasesMappingsBeforeItsOwn()
    {
        // given 6-Button inheriting from 3-Button
        var result = Resolve(
            ParsedControllerOf("3-Button", mappings: [("A", "ButtonX"), ("Start", "ButtonStart")]),
            ParsedControllerOf("6-Button", inheritFrom: "3-Button", mappings: [("Y", "ButtonY")]));

        // then the base keeps its own, and the variant has the base's first, then its own
        result[0].Mappings.Select(m => (m.Name, m.Input)).ShouldBe([("A", "ButtonX"), ("Start", "ButtonStart")]);
        result[1].Mappings.Select(m => (m.Name, m.Input)).ShouldBe([("A", "ButtonX"), ("Start", "ButtonStart"), ("Y", "ButtonY")]);
    }

    [Fact]
    public void Resolve_InheritFrom_ForwardReference_Resolves()
    {
        // given the inheriting controller listed before its base
        var result = Resolve(
            ParsedControllerOf("6-Button", inheritFrom: "3-Button", mappings: [("Y", "ButtonY")]),
            ParsedControllerOf("3-Button", mappings: [("A", "ButtonX"), ("Start", "ButtonStart")]));

        // then the base is found anyway and its mappings prepended
        result[0].Name.ShouldBe("6-Button");
        result[0].Mappings.Select(m => (m.Name, m.Input)).ShouldBe([("A", "ButtonX"), ("Start", "ButtonStart"), ("Y", "ButtonY")]);
    }

    [Fact]
    public void Resolve_InheritFrom_IsTransitive()
    {
        // given A inheriting from B, which inherits from C
        var result = Resolve(
            ParsedControllerOf("C", mappings: [("X", "ButtonX")]),
            ParsedControllerOf("B", inheritFrom: "C", mappings: [("Y", "ButtonY")]),
            ParsedControllerOf("A", inheritFrom: "B", mappings: [("Z", "ButtonZ")]));

        // then each accumulates its whole chain, root first
        result[1].Mappings.Select(m => (m.Name, m.Input)).ShouldBe([("X", "ButtonX"), ("Y", "ButtonY")]);
        result[2].Mappings.Select(m => (m.Name, m.Input)).ShouldBe([("X", "ButtonX"), ("Y", "ButtonY"), ("Z", "ButtonZ")]);
    }

    [Fact]
    public void Resolve_InheritFrom_SameNameInChild_ReplacesTheParentsEntry()
    {
        // given a variant redeclaring a button its base has
        var result = Resolve(
            ParsedControllerOf("3-Button", mappings: [("A", "ButtonX"), ("Start", "ButtonStart")]),
            ParsedControllerOf("6-Button", inheritFrom: "3-Button", mappings: [("A", "ButtonRightShoulder")]));

        // then the variant's A replaces the base's rather than adding to it, and Start is inherited
        result[1].Mappings.Select(m => (m.Name, m.Input)).ShouldBe([("Start", "ButtonStart"), ("A", "ButtonRightShoulder")]);
    }

    [Fact]
    public void Resolve_InheritFrom_SameNameTwiceInParent_ChildsSingleEntryReplacesBoth()
    {
        // given a base binding A twice, and a variant binding it once
        var result = Resolve(
            ParsedControllerOf("3-Button", mappings: [("A", "ButtonX"), ("A", "ButtonRightShoulder"), ("Start", "ButtonStart")]),
            ParsedControllerOf("6-Button", inheritFrom: "3-Button", mappings: [("A", "ButtonY")]));

        // then both of the base's A entries give way to the variant's one
        result[1].Mappings.Select(m => (m.Name, m.Input)).ShouldBe([("Start", "ButtonStart"), ("A", "ButtonY")]);
    }

    [Fact]
    public void Resolve_InheritFrom_SameNameTwiceInChild_BothEntriesSurvive()
    {
        // given a variant binding A twice over its base's A
        var result = Resolve(
            ParsedControllerOf("3-Button", mappings: [("A", "ButtonX"), ("Start", "ButtonStart")]),
            ParsedControllerOf("6-Button", inheritFrom: "3-Button", mappings: [("A", "ButtonRightShoulder"), ("A", "ButtonY")]));

        // then the base's A is replaced and both of the variant's survive, for the resolver to
        // drive two inputs from one button
        result[1].Mappings.Select(m => (m.Name, m.Input))
            .ShouldBe([("Start", "ButtonStart"), ("A", "ButtonRightShoulder"), ("A", "ButtonY")]);
    }

    [Fact]
    public void Resolve_InheritFrom_UnmapDropsABaseButton()
    {
        // given a base with A, B and C, and a variant without B
        var result = Resolve(
            ParsedControllerOf("Base", mappings: [("A", "ButtonA"), ("B", "ButtonB"), ("C", "ButtonX")]),
            ParsedControllerOf("Fewer", inheritFrom: "Base", unmaps: ["B"]));

        // then the variant has the base's buttons but B
        result[1].Mappings.Select(m => (m.Name, m.Input)).ShouldBe([("A", "ButtonA"), ("C", "ButtonX")]);
    }

    [Fact]
    public void Resolve_InheritFrom_UnmapDropsABaseControl()
    {
        // given a base with a control, and a variant that doesn't have it
        var result = Resolve(
            ParsedControllerOf("Base",
                mappings: [("Dpad-Up", "ButtonDpadUp"), ("Dpad-Down", "ButtonDpadDown")],
                controls: [("Dpad-Any", "Dpad-Up Dpad-Down")]),
            ParsedControllerOf("Child", inheritFrom: "Base", unmaps: ["Dpad-Any"]));

        // then the control is gone from the variant, as an unmapped button would be
        result[1].Controls.ShouldBeEmpty();
        result[1].Mappings.Select(m => m.Name).ShouldBe(["Dpad-Up", "Dpad-Down"]);
    }

    [Fact]
    public void Resolve_Control_InheritsAndIsReplacedByNameLikeAMapping()
    {
        // given a variant redeclaring one of its base's controls: it replaces it outright rather
        // than adding members, so what a name stands for is stated in one place
        var result = Resolve(
            ParsedControllerOf("3-Button", controls: [("Dpad-Any", "Dpad-Up Dpad-Down"), ("Stick-Any", "L-Up L-Down")]),
            ParsedControllerOf("6-Button", inheritFrom: "3-Button", controls: [("Dpad-Any", "Dpad-Up Dpad-Down Dpad-Left Dpad-Right")]));

        // then the variant has its own Dpad-Any and the base's Stick-Any
        result[1].Controls.Select(c => (c.Name, string.Join(" ", c.Mappings)))
            .ShouldBe([("Dpad-Any", "Dpad-Up Dpad-Down Dpad-Left Dpad-Right"), ("Stick-Any", "L-Up L-Down")]);
    }

    [Fact]
    public void Resolve_InheritFrom_InheritsAnalogToDigitalThroughTheChain()
    {
        // given A inheriting from B, which inherits from C, and only C mirroring
        var result = Resolve(
            ParsedControllerOf("C", analogToDigital: AnalogToDigitalMode.Left),
            ParsedControllerOf("B", inheritFrom: "C"),
            ParsedControllerOf("A", inheritFrom: "B"));

        // then every level mirrors as C does, since none of them says otherwise
        result.Select(c => (c.Name, c.AnalogToDigital)).ShouldBe(
        [
            ("C", AnalogToDigitalMode.Left),
            ("B", AnalogToDigitalMode.Left),
            ("A", AnalogToDigitalMode.Left),
        ]);
    }

    [Fact]
    public void Resolve_InheritFrom_OwnAnalogToDigitalWins_AndNoneSwitchesItOff()
    {
        // given a base mirroring left, one variant mirroring right, and one with a stick of its own
        // stating none
        var result = Resolve(
            ParsedControllerOf("Control Pad", analogToDigital: AnalogToDigitalMode.Left),
            ParsedControllerOf("Right", inheritFrom: "Control Pad", analogToDigital: AnalogToDigitalMode.Right),
            ParsedControllerOf("3D Control Pad", inheritFrom: "Control Pad", statesAnalogToDigital: true),
            ParsedControllerOf("Below 3D", inheritFrom: "3D Control Pad"));

        // then each variant's own statement wins, and none is inherited like any other value
        result.Select(c => (c.Name, c.AnalogToDigital)).ShouldBe(
        [
            ("Control Pad", AnalogToDigitalMode.Left),
            ("Right", AnalogToDigitalMode.Right),
            ("3D Control Pad", null),
            ("Below 3D", null),
        ]);
        _logger.DidNotReceive().Error(Arg.Any<string>());
    }

    [Fact]
    public void Resolve_InheritFrom_UnknownController_LogsErrorAndUsesItsOwnMappingsOnly()
    {
        // given a controller inheriting from one that doesn't exist
        var result = Resolve(ParsedControllerOf("6-Button", inheritFrom: "DoesNotExist", mappings: [("Y", "ButtonY")], path: "Mine.xml"));

        // then it keeps its own mappings and the missing base is reported against its file
        result.ShouldHaveSingleItem().Mappings.Select(m => (m.Name, m.Input)).ShouldBe([("Y", "ButtonY")]);
        _logger.Received().Error(Arg.Is<string>(s => s.Contains("'6-Button' in Mine.xml") && s.Contains("DoesNotExist")));
    }

    [Fact]
    public void Resolve_InheritFrom_UnknownControllerFurtherUpTheChain_NamesTheFileThatNamesIt()
    {
        // given a shipped 6-Button inheriting a 3-Button from the user's file, which inherits from a
        // controller that doesn't exist
        Resolve(
            ParsedControllerOf("3-Button", inheritFrom: "DoesNotExist", path: "User.xml"),
            ParsedControllerOf("6-Button", inheritFrom: "3-Button", path: "Shipped.xml"));

        // then resolving either reports the user's 3-Button, in the user's file, and never blames the
        // shipped one
        _logger.Received(2).Error(Arg.Is<string>(s => s.Contains("'3-Button' in User.xml") && s.Contains("DoesNotExist")));
        _logger.DidNotReceive().Error(Arg.Is<string>(s => s.Contains("Shipped.xml")));
    }

    [Fact]
    public void Resolve_InheritFrom_Cycle_LogsErrorAndStopsWithoutLooping()
    {
        // given A inheriting from B, which inherits from A, each in a file of its own
        var result = Resolve(
            ParsedControllerOf("A", inheritFrom: "B", mappings: [("Za", "ButtonZ")], path: "a.xml"),
            ParsedControllerOf("B", inheritFrom: "A", mappings: [("Yb", "ButtonY")], path: "b.xml"));

        // then resolution ends: A has B's own then its own, each once, and the cycle is reported for
        // each controller against its own file
        result[0].Mappings.Select(m => (m.Name, m.Input)).ShouldBe([("Yb", "ButtonY"), ("Za", "ButtonZ")]);
        _logger.Received().Error(Arg.Is<string>(s => s.Contains("'A' in a.xml") && s.Contains("cycle")));
        _logger.Received().Error(Arg.Is<string>(s => s.Contains("'B' in b.xml") && s.Contains("cycle")));
    }

    [Fact]
    public void Resolve_InheritFrom_CycleReachedFromOutside_NamesTheFileOfTheControllerClosingIt()
    {
        // given a shipped 6-Button inheriting a 3-Button from the user's file, where the user's
        // 3-Button and 2-Button inherit from each other
        Resolve(
            ParsedControllerOf("3-Button", inheritFrom: "2-Button", path: "User.xml"),
            ParsedControllerOf("2-Button", inheritFrom: "3-Button", path: "User.xml"),
            ParsedControllerOf("6-Button", inheritFrom: "3-Button", path: "Shipped.xml"));

        // then resolving 6-Button reports the user's 2-Button, whose inheritFrom closes the loop, and
        // never blames the shipped file that only leads into it
        _logger.Received().Error(Arg.Is<string>(s => s.Contains("'2-Button' in User.xml") && s.Contains("inheritFrom='3-Button'") && s.Contains("cycle")));
        _logger.DidNotReceive().Error(Arg.Is<string>(s => s.Contains("Shipped.xml")));
    }
}
