using System.Xml;
using DynamicControls.Labels;
using NSubstitute;

namespace DynamicControls.Core.Tests.Labels;

/// <summary>
/// Unit tests for <see cref="LabelsFileReader"/>: one layer's Labels.xml read as written, with
/// nothing merged. The layer is rooted over a substitute filesystem, so each test supplies the
/// file's XML as a string at the path the layer joins.
/// </summary>
public class LabelsFileReaderTests
{
    private static readonly string LayerDir = Path.Combine(@"C:\plugin", "Defaults");
    private static readonly string Relative = Path.Combine("Platforms", "Sega Genesis", "Labels.xml");
    private static readonly string FullPath = Path.Combine(LayerDir, Relative);

    private readonly ILogger _logger = Substitute.For<ILogger>();
    private readonly IFileSystem _fs = TestFs.Create();
    private readonly RootedFileSystem _layer;
    private readonly LabelsFileReader _underTest;

    public LabelsFileReaderTests()
    {
        _layer = new RootedFileSystem(LayerDir, _fs);
        _underTest = new LabelsFileReader(_logger);
    }

    private ParsedLabelsFile ReadXml(string xml)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(xml);
        _fs.FileExists(FullPath).Returns(true);
        _fs.OpenRead(FullPath).Returns(_ => new MemoryStream(bytes));
        return _underTest.Read(_layer, Relative)!;
    }

    /// <summary>The labels of the one &lt;Game&gt; in <paramref name="xml"/>.</summary>
    private InputLabelsConfig ReadGame(string xml) => ReadXml(xml).Games.ShouldHaveSingleItem().Labels;

    /// <summary>A set as one comparable line, "Name: button=label, …", in file order.</summary>
    private static string Describe(ControlSetConfig set) =>
        $"{set.Name}: {string.Join(", ", set.Labels.Select(e => $"{e.Name}={e.Label}"))}";

    // ---- The file ----

    [Fact]
    public void Read_LayerWithoutTheFile_ReturnsNull()
    {
        // given a layer with no labels file
        // when it is read
        var result = _underTest.Read(_layer, Relative);

        // then there is nothing to merge from it, nothing is opened, and the log says where it looked
        result.ShouldBeNull();
        _fs.DidNotReceive().OpenRead(Arg.Any<string>());
        _logger.Received().Debug(Arg.Is<string>(s => s.Contains("No Labels file") && s.Contains(FullPath)));
    }

    [Fact]
    public void Read_ClosesTheFileItOpened()
    {
        // given a labels file
        var stream = new MemoryStream(Encoding.UTF8.GetBytes("<Labels />"));
        _fs.FileExists(FullPath).Returns(true);
        _fs.OpenRead(FullPath).Returns(stream);

        // when it is read
        _underTest.Read(_layer, Relative);

        // then the stream it opened is closed
        stream.CanRead.ShouldBeFalse();
    }

    [Fact]
    public void Read_FileThatIsNotWellFormed_IsClosedWhenTheParseThrows()
    {
        // given a labels file cut off part-way
        var stream = new MemoryStream(Encoding.UTF8.GetBytes("<Labels><Game romName='OutRun'>"));
        _fs.FileExists(FullPath).Returns(true);
        _fs.OpenRead(FullPath).Returns(stream);

        // when it is read, the parse throws
        Should.Throw<XmlException>(() => _underTest.Read(_layer, Relative));

        // and the stream it opened is closed all the same
        stream.CanRead.ShouldBeFalse();
    }

    [Fact]
    public void Read_FileThatIsNotWellFormed_IsNamedInTheLogBeforeItThrows()
    {
        // given a labels file cut off part-way, whose exception names no file
        _fs.FileExists(FullPath).Returns(true);
        _fs.OpenRead(FullPath).Returns(_ => new MemoryStream(Encoding.UTF8.GetBytes("<Labels><Game romName='OutRun'>")));

        // when it is read
        Should.Throw<XmlException>(() => _underTest.Read(_layer, Relative));

        // then the log has already named the file being read
        _logger.Received().Debug(Arg.Is<string>(s => s.Contains("Reading Labels file") && s.Contains(FullPath)));
    }

    [Fact]
    public void Read_NamesTheFileByItsFullPath()
    {
        // given a file with an entry it can't read
        var result = ReadXml("<Labels><Unknown /></Labels>");

        // then the file carries its full path, and the error names it so
        result.Path.ShouldBe(FullPath);
        _logger.Received().Error(Arg.Is<string>(s => s.Contains(FullPath)));
    }

    [Fact]
    public void Read_UnknownRootElement_IsSkippedAndLogged()
    {
        // given a misspelt <Game>
        var result = ReadXml("""<Labels><game romName="Pilotwings"><Input name="B">Turn Left</Input></game></Labels>""");

        // then it says why the game has no labels rather than leaving it silently unlabelled
        result.Games.ShouldBeEmpty();
        _logger.Received().Error(Arg.Is<string>(s => s.Contains("<game>") && s.Contains("expected <Defaults> or <Game>")));
    }

    // ---- Games ----

    [Fact]
    public void Read_Games_InDocumentOrder_WithTheirKeysAndLabels()
    {
        // given two games, one keyed by its LaunchBox ID as well as its ROM name
        var result = ReadXml("""
            <Labels>
              <Game launchBoxId="42" romName="OutRun">
                <Input name="A">Brake</Input>
                <Input name="B">Accelerate</Input>
              </Game>
              <Game romName="Sonic">
                <Input name="A">Jump</Input>
              </Game>
            </Labels>
            """);

        // then each is read as written
        result.Games.Select(g => (g.LaunchBoxId, g.RomName)).ShouldBe([(42, "OutRun"), (null, "Sonic")]);
        result.Games[0].Labels.Labels.Select(e => (e.Name, e.Label)).ShouldBe([("A", "Brake"), ("B", "Accelerate")]);
        result.Games[1].Labels.Labels.Select(e => (e.Name, e.Label)).ShouldBe([("A", "Jump")]);
    }

    [Fact]
    public void Read_GameKeyedByLaunchBoxIdAlone_HasNoRomName()
    {
        // given a game with an ID and no romName attribute
        var result = ReadXml("""<Labels><Game launchBoxId="42"><Input name="A">Brake</Input></Game></Labels>""");

        // then it is read with the ID alone
        result.Games.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            g => g.LaunchBoxId.ShouldBe(42),
            g => g.RomName.ShouldBeNull());
    }

    // ---- The Defaults block ----

    [Fact]
    public void Read_DefaultsBlock_IsReadApartFromTheGames()
    {
        // given a <Defaults> block beside a game
        var result = ReadXml("""
            <Labels>
              <Defaults><Input name="Start">Pause</Input></Defaults>
              <Game romName="OutRun"><Input name="A">Brake</Input></Game>
            </Labels>
            """);

        // then the block is the file's defaults and not a game
        result.Defaults!.Labels.Select(e => (e.Name, e.Label)).ShouldBe([("Start", "Pause")]);
        result.Games.ShouldHaveSingleItem().RomName.ShouldBe("OutRun");
    }

    [Fact]
    public void Read_NoDefaultsBlock_LeavesTheDefaultsNull()
    {
        var result = ReadXml("""<Labels><Game romName="OutRun"><Input name="A">Brake</Input></Game></Labels>""");

        result.Defaults.ShouldBeNull();
    }

    // ---- Entries ----

    [Fact]
    public void Read_EmptyLabelText_IsSkippedAndLogged()
    {
        var result = ReadGame("""
            <Labels>
              <Game romName="OutRun">
                <Input name="A">Brake</Input>
                <Input name="B"></Input>
              </Game>
            </Labels>
            """);

        result.Labels.Select(e => e.Name).ShouldBe(["A"]);
        _logger.Received().Error(Arg.Is<string>(s => s.Contains("name=\"B\"") && s.Contains("no text value")));
    }

    [Theory]
    [InlineData("<Input>Brake</Input>")]
    [InlineData("<Input name=\" \">Brake</Input>")]
    public void Read_InputWithoutAName_IsSkippedAndLogged(string input)
    {
        var result = ReadGame($"""
            <Labels>
              <Game romName="OutRun">
                <Input name="A">Accelerate</Input>
                {input}
              </Game>
            </Labels>
            """);

        result.Labels.Select(e => e.Name).ShouldBe(["A"]);
        _logger.Received().Error(Arg.Is<string>(s => s.Contains("missing 'name' attribute")));
    }

    [Fact]
    public void Read_CombinationName_IsCarriedThroughVerbatim()
    {
        var result = ReadGame("""
            <Labels>
              <Game romName="3countb">
                <Input name="BUTTON1">Punch</Input>
                <Input name="BUTTON1 BUTTON2">Power Move</Input>
              </Game>
            </Labels>
            """);

        // the reader does not interpret the name — resolving it against the mapping is the
        // service's job, so the entry arrives unchanged
        result.Labels.Select(e => e.Name).ShouldBe(["BUTTON1", "BUTTON1 BUTTON2"]);
    }

    [Fact]
    public void Read_UnknownElement_IsSkippedAndLogged()
    {
        var result = ReadGame("""
            <Labels>
              <Game romName="OutRun">
                <A>Brake</A>
                <Input name="B">Accelerate</Input>
              </Game>
            </Labels>
            """);

        // the retired element-name-as-data form is rejected rather than silently half-read
        result.Labels.Select(e => e.Name).ShouldBe(["B"]);
        _logger.Received().Error(Arg.Is<string>(s => s.Contains("<A>") && s.Contains("expected")));
    }

    [Fact]
    public void Read_LabelTextIsTrimmed()
    {
        var result = ReadGame("""
            <Labels>
              <Game romName="OutRun">
                <Input name="A">
                    Brake
                </Input>
              </Game>
            </Labels>
            """);

        result.Labels.Single().Label.ShouldBe("Brake");
    }

    [Theory]
    #pragma warning disable format
    [InlineData("Punch&#10;Block")]             // the documented form
    [InlineData("Punch &#10; Block")]           // spaced either side of the break
    [InlineData("Punch\r\nBlock")]              // typed into the file on Windows
    [InlineData("Punch\r\n            Block")]  // typed, and indented to match the file
    #pragma warning restore format
    public void Read_LineBreakInsideLabelText_IsKeptInOneForm(string written)
    {
        var result = ReadGame($"""
            <Labels>
              <Game romName="buriki">
                <Input name="P1_JOYSTICK">{written}</Input>
              </Game>
            </Labels>
            """);

        // the break survives to be drawn as a second line, and every way of writing it reads the
        // same: a plain \n, with each line trimmed, so equal labels compare equal
        result.Labels.Single().Label.ShouldBe("Punch\nBlock");
    }

    // ---- Control sets ----

    [Fact]
    public void Read_ControlSets_AreReadInOrder_BesideTheDefault()
    {
        var result = ReadGame("""
            <Labels>
              <Game romName="Pilotwings">
                <Input name="Dpad-Left">Turn Left</Input>
                <ControlSet name="Light Plane">
                  <Input name="Dpad-Left">Turn Left</Input>
                  <Input name="B">Throttle</Input>
                </ControlSet>
                <ControlSet name="Rocket Belt">
                  <Input name="A">Thrust</Input>
                </ControlSet>
              </Game>
            </Labels>
            """);

        // the direct inputs are the default, and each set is held whole beside it, not merged in
        result.Labels.Select(e => (e.Name, e.Label)).ShouldBe([("Dpad-Left", "Turn Left")]);
        result.ControlSets.Select(Describe).ShouldBe(
        [
            "Light Plane: Dpad-Left=Turn Left, B=Throttle",
            "Rocket Belt: A=Thrust",
        ]);
    }

    [Fact]
    public void Read_ControlSetsWithoutADefault_LeaveTheDefaultEmpty()
    {
        var result = ReadGame("""
            <Labels>
              <Game romName="Pilotwings">
                <ControlSet name="Rocket Belt"><Input name="A">Thrust</Input></ControlSet>
              </Game>
            </Labels>
            """);

        result.Labels.ShouldBeEmpty();
        result.ControlSets.Select(s => s.Name).ShouldBe(["Rocket Belt"]);
    }

    [Fact]
    public void Read_ControlSetWithoutAName_IsSkippedAndLogged()
    {
        var result = ReadGame("""
            <Labels>
              <Game romName="Pilotwings">
                <ControlSet><Input name="A">Thrust</Input></ControlSet>
                <ControlSet name=" "><Input name="A">Thrust</Input></ControlSet>
              </Game>
            </Labels>
            """);

        // a set is shown under its name, so one without a name has nothing to be shown as
        result.ControlSets.ShouldBeEmpty();
        _logger.Received(2).Error(Arg.Is<string>(s => s.Contains("<ControlSet>") && s.Contains("'name'")));
    }

    [Fact]
    public void Read_ControlSetNameRepeated_KeepsTheFirstAndLogs()
    {
        var result = ReadGame("""
            <Labels>
              <Game romName="Pilotwings">
                <ControlSet name="Rocket Belt"><Input name="A">Thrust</Input></ControlSet>
                <ControlSet name="rocket belt"><Input name="A">Lift</Input></ControlSet>
              </Game>
            </Labels>
            """);

        // names match case-insensitively, since two that differ only in case read as one
        result.ControlSets.Single().Labels.Single().Label.ShouldBe("Thrust");
        _logger.Received().Error(Arg.Is<string>(s => s.Contains("rocket belt") && s.Contains("already")));
    }

    [Fact]
    public void Read_ControlSetName_IsTrimmed_SoStraySpacesNeitherShowNorHideADuplicate()
    {
        var result = ReadGame("""
            <Labels>
              <Game romName="Pilotwings">
                <ControlSet name=" Rocket Belt "><Input name="A">Thrust</Input></ControlSet>
                <ControlSet name="Rocket Belt"><Input name="A">Lift</Input></ControlSet>
              </Game>
            </Labels>
            """);

        // the name is shown to the player, so it is kept as written less the stray spaces, and
        // the second set is the first's duplicate
        result.ControlSets.Select(s => s.Name).ShouldBe(["Rocket Belt"]);
        result.ControlSets.Single().Labels.Single().Label.ShouldBe("Thrust");
    }

    [Fact]
    public void Read_ControlSetWithNoInputs_IsSkippedAndLogged()
    {
        var result = ReadGame("""
            <Labels>
              <Game romName="Pilotwings">
                <Input name="Dpad-Left">Turn Left</Input>
                <ControlSet name="Rocket Belt" />
              </Game>
            </Labels>
            """);

        result.ControlSets.ShouldBeEmpty();
        _logger.Received().Error(Arg.Is<string>(s => s.Contains("Rocket Belt") && s.Contains("no <Input>")));
    }

    [Fact]
    public void Read_ControlSetInDefaults_IsSkippedAndLogged()
    {
        var result = ReadXml("""<Labels><Defaults><ControlSet name="X"><Input name="A">Jump</Input></ControlSet></Defaults></Labels>""");

        // in <Defaults> a set would belong to every game
        result.Defaults!.Labels.ShouldBeEmpty();
        result.Defaults.ControlSets.ShouldBeEmpty();
        _logger.Received().Error(Arg.Is<string>(s => s.Contains("<ControlSet>") && s.Contains("directly inside <Game>")));
    }

    [Fact]
    public void Read_ControlSetOutsideAnyGame_IsSkippedAndLogged()
    {
        var result = ReadXml("""
            <Labels>
              <ControlSet name="Light Plane"><Input name="A">Throttle</Input></ControlSet>
              <Game romName="Pilotwings"><Input name="B">Turn Left</Input></Game>
            </Labels>
            """);

        // directly under <Labels> a set belongs to no game: dropped, and the game beside it stays
        InputLabelsConfig game = result.Games.ShouldHaveSingleItem().Labels;
        game.Labels.Select(e => e.Name).ShouldBe(["B"]);
        game.ControlSets.ShouldBeEmpty();
        _logger.Received().Error(Arg.Is<string>(s => s.Contains("<ControlSet>") && s.Contains("directly inside <Game>")));
    }

    [Fact]
    public void Read_ControlSetInsideAControlSet_IsSkippedAndLogged_TheOuterSetKept()
    {
        var result = ReadGame("""
            <Labels>
              <Game romName="Pilotwings">
                <ControlSet name="X">
                  <Input name="B">Run</Input>
                  <ControlSet name="Y"><Input name="A">Jump</Input></ControlSet>
                </ControlSet>
              </Game>
            </Labels>
            """);

        // inside another set it would be a set of a set: dropped, and the set around it stays
        result.ControlSets.Select(Describe).ShouldBe(["X: B=Run"]);
        _logger.Received().Error(Arg.Is<string>(s => s.Contains("<ControlSet>") && s.Contains("directly inside <Game>")));
    }
}
