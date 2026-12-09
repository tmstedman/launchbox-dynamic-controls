using System.Xml;
using DynamicControls.InputMapping;
using NSubstitute;

namespace DynamicControls.Core.Tests.InputMapping;

/// <summary>
/// Unit tests for <see cref="ControllersFileReader"/>: one layer's Controllers.xml read as written,
/// with nothing merged and no inheritance resolved. The layer is rooted over a substitute
/// filesystem, so each test supplies the file's XML as a string at the path the layer joins.
/// </summary>
public class ControllersFileReaderTests
{
    private static readonly string LayerDir = Path.Combine(@"C:\plugin", "Defaults");
    private static readonly string Relative = Path.Combine("Platforms", "Sega Genesis", "Controllers.xml");
    private static readonly string FullPath = Path.Combine(LayerDir, Relative);

    private readonly ILogger _logger = Substitute.For<ILogger>();
    private readonly IFileSystem _fs = TestFs.Create();
    private readonly RootedFileSystem _layer;
    private readonly ControllersFileReader _underTest;

    public ControllersFileReaderTests()
    {
        _layer = new RootedFileSystem(LayerDir, _fs);
        _underTest = new ControllersFileReader(_logger);
    }

    private ParsedFile ReadXml(string xml)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(xml);
        _fs.FileExists(FullPath).Returns(true);
        _fs.OpenRead(FullPath).Returns(_ => new MemoryStream(bytes));
        return _underTest.Read(_layer, Relative)!;
    }

    private GameMappingConfig ReadGame(string gameXml) =>
        ReadXml($"<Controllers>{gameXml}</Controllers>").Games.ShouldHaveSingleItem();

    // ---- The file ----

    [Fact]
    public void Read_LayerWithoutTheFile_ReturnsNull()
    {
        // given a layer with no controllers file
        // when it is read
        var result = _underTest.Read(_layer, Relative);

        // then there is nothing to merge from it, and the log says where it looked
        result.ShouldBeNull();
        _logger.Received().Debug(Arg.Is<string>(s => s.Contains("No Controllers file") && s.Contains(FullPath)));
    }

    [Fact]
    public void Read_ClosesTheFileItOpened()
    {
        // given a controllers file
        var stream = new MemoryStream(Encoding.UTF8.GetBytes("<Controllers />"));
        _fs.FileExists(FullPath).Returns(true);
        _fs.OpenRead(FullPath).Returns(stream);

        // when it is read
        _underTest.Read(_layer, Relative);

        // then the reader, which opened it, has closed it
        stream.CanRead.ShouldBeFalse();
    }

    [Fact]
    public void Read_FileThatIsNotWellFormed_IsClosedWhenTheParseThrows()
    {
        // given a file cut off mid-element
        var stream = new MemoryStream(Encoding.UTF8.GetBytes("<Controllers><oops"));
        _fs.FileExists(FullPath).Returns(true);
        _fs.OpenRead(FullPath).Returns(stream);

        // when it is read, the parse throws
        Should.Throw<XmlException>(() => _underTest.Read(_layer, Relative));

        // then the file is closed all the same, so the user's editor can save the fix
        stream.CanRead.ShouldBeFalse();
    }

    [Fact]
    public void Read_NamesTheFileByItsFullPathInTheLog()
    {
        // given a file with a typo'd root child
        ReadXml("<Controllers><Controler name='Pad' /></Controllers>");

        // then the error names the file where the user can open it
        _logger.Received().Error(Arg.Is<string>(s => s.Contains(FullPath)));
    }

    [Fact]
    public void Read_FileThatIsNotWellFormed_IsNamedInTheLogBeforeItThrows()
    {
        // given a file cut off mid-element
        _fs.FileExists(FullPath).Returns(true);
        _fs.OpenRead(FullPath).Returns(_ => new MemoryStream(Encoding.UTF8.GetBytes("<Controllers><oops")));

        // when it is read, the parse throws an exception that names no file
        Should.Throw<XmlException>(() => _underTest.Read(_layer, Relative));

        // then the log already names the file it was reading
        _logger.Received().Debug(Arg.Is<string>(s => s.Contains(FullPath)));
    }

    [Fact]
    public void Read_UnrecognisedRootElement_SkippedWithError()
    {
        // given a file with a typo'd root child
        ReadXml("""
            <Controllers>
              <Controler name='Pad' />
            </Controllers>
            """);

        // then it is logged rather than silently dropped
        _logger.Received().Error(Arg.Is<string>(s => s.Contains("<Controler>") && s.Contains("expected <Controller> or <Game>")));
    }

    [Fact]
    public void Read_RootDefaultAndInheritFrom_AreTrimmed()
    {
        // given a root naming its default and base with stray spaces
        var result = ReadXml("<Controllers default=' 6-Button ' inheritFrom=' _Base ' />");

        // then both are read without them
        result.Default.ShouldBe("6-Button");
        result.InheritFrom.ShouldBe("_Base");
    }

    [Fact]
    public void Read_RootEmptyInheritFrom_IsStated_AndAnAbsentOneIsNot()
    {
        // given one file inheriting from nothing and another saying nothing about it
        var empty = ReadXml("<Controllers inheritFrom='' />");
        var absent = ReadXml("<Controllers />");

        // then the first states it, which is how a user's file drops the shipped pointer, and the
        // second leaves the pointer to the other layer
        empty.InheritFrom.ShouldBe("");
        absent.InheritFrom.ShouldBeNull();
    }

    // ---- <Controller> ----

    [Fact]
    public void Read_Controllers_InDocumentOrder_WithTheirOwnMappingsAndAnalogToDigital()
    {
        // given two controllers, one mirroring its d-pad
        var result = ReadXml("""
            <Controllers default='Pad-6btn'>
              <Controller name='Pad-3btn'>
                <Mapping name='A' input='ButtonA' />
              </Controller>
              <Controller name='Pad-6btn' analogToDigital='left'>
                <Mapping name='A' input='ButtonA' />
                <Mapping name='B' input='ButtonB' />
              </Controller>
            </Controllers>
            """);

        // then each is read as written, naming the file it came from, and the root names the default
        result.Default.ShouldBe("Pad-6btn");
        result.Controllers.Select(c => (c.Name, c.Path)).ShouldBe([("Pad-3btn", FullPath), ("Pad-6btn", FullPath)]);
        result.Controllers[0].StatesAnalogToDigital.ShouldBeFalse();
        result.Controllers[0].OwnMappings.Select(m => (m.Name, m.Input)).ShouldBe([("A", "ButtonA")]);
        result.Controllers[1].StatesAnalogToDigital.ShouldBeTrue();
        result.Controllers[1].AnalogToDigital.ShouldBe(AnalogToDigitalMode.Left);
        result.Controllers[1].OwnMappings.Select(m => (m.Name, m.Input)).ShouldBe([("A", "ButtonA"), ("B", "ButtonB")]);
    }

    [Fact]
    public void Read_ControllerName_IsTrimmed()
    {
        // given a controller named with stray spaces
        var result = ReadXml("<Controllers><Controller name=' 6-Button ' /></Controllers>");

        // then its name is read without them, with no error
        result.Controllers.ShouldHaveSingleItem().Name.ShouldBe("6-Button");
        _logger.DidNotReceive().Error(Arg.Any<string>());
    }

    [Fact]
    public void Read_ControllerNamedOnlySpaces_SkippedAsUnnamed()
    {
        // given a controller whose name is only spaces
        var result = ReadXml("<Controllers><Controller name='  ' /></Controllers>");

        // then it is skipped as having no name, as an empty one is
        result.Controllers.ShouldBeEmpty();
        _logger.Received().Error(Arg.Is<string>(s => s.Contains("missing 'name'")));
    }

    [Fact]
    public void Read_ControllerInheritFrom_IsTrimmed()
    {
        // given a controller naming its base with stray spaces
        var result = ReadXml("<Controllers><Controller name='6-Button' inheritFrom=' 3-Button ' /></Controllers>");

        // then the base is named without them, with no error
        result.Controllers.ShouldHaveSingleItem().InheritFrom.ShouldBe("3-Button");
        _logger.DidNotReceive().Error(Arg.Any<string>());
    }

    [Fact]
    public void Read_ControllerEmptyInheritFrom_NamesNoController()
    {
        // given a controller with an empty inheritFrom
        var result = ReadXml("<Controllers><Controller name='3-Button' inheritFrom=' ' /></Controllers>");

        // then it names no base, as a game or a root with an empty inheritFrom does, rather than
        // one called ''
        result.Controllers.ShouldHaveSingleItem().InheritFrom.ShouldBeNull();
        _logger.DidNotReceive().Error(Arg.Any<string>());
    }

    [Fact]
    public void Read_ControllerAnalogToDigitalNone_IsStatedWithNoMode_InAnyCase()
    {
        // given a controller switching the mirror off
        var result = ReadXml("<Controllers><Controller name='3D Control Pad' analogToDigital='None' /></Controllers>");

        // then it states a value, which is no mirroring, rather than inheriting its base's
        ParsedController controller = result.Controllers.ShouldHaveSingleItem();
        controller.StatesAnalogToDigital.ShouldBeTrue();
        controller.AnalogToDigital.ShouldBeNull();
        _logger.DidNotReceive().Error(Arg.Any<string>());
    }

    [Fact]
    public void Read_ControllerInvalidAnalogToDigital_IsLoggedAndCountsAsUnstated()
    {
        // given a controller with a value the reader doesn't know
        var result = ReadXml("<Controllers><Controller name='6-Button' analogToDigital='off' /></Controllers>");

        // then the value is reported, and leaves the mirror to the controller's base; switching it
        // off takes "none"
        result.Controllers.ShouldHaveSingleItem().StatesAnalogToDigital.ShouldBeFalse();
        _logger.Received().Error(Arg.Is<string>(s => s.Contains("'off'") && s.Contains("'none'")));
    }

    [Fact]
    public void Read_ControllerUnmap_IsReadIntoItsOwnUnmaps()
    {
        // given a controller without one of its base's buttons
        var result = ReadXml("""
            <Controllers>
              <Controller name='Fewer' inheritFrom='Base'>
                <Unmap name='B' />
              </Controller>
            </Controllers>
            """);

        // then the button is listed for the inheritance to drop
        result.Controllers.ShouldHaveSingleItem().OwnUnmaps.ShouldBe(["B"]);
    }

    [Fact]
    public void Read_Control_IsReadAlongsideMappings()
    {
        // given a controller declaring a button standing for two others
        var result = ReadXml("""
            <Controllers>
              <Controller name='Pad'>
                <Mapping name='C-Up' input='AxisRightStickUp' />
                <Mapping name='C-Down' input='AxisRightStickDown' />
                <Control name='C-Any' mappings='C-Up C-Down' />
              </Controller>
            </Controllers>
            """);

        // then the control is read with its members
        ControlEntry control = result.Controllers.ShouldHaveSingleItem().OwnControls.ShouldHaveSingleItem();
        control.Name.ShouldBe("C-Any");
        control.Mappings.ShouldBe(["C-Up", "C-Down"]);
    }

    [Theory]
    [InlineData("<Control mappings='A B' />", "name")]
    [InlineData("<Control name='X' />", "mappings")]
    [InlineData("<Control name='X' mappings='A' />", "mappings")]
    public void Read_IncompleteControl_IsLoggedAndSkipped(string control, string expected)
    {
        // given a control missing a name, or standing for fewer than two buttons — a single member
        // is that button under another name, which the mappings already express
        var result = ReadXml($"""
            <Controllers>
              <Controller name='Pad'>
                <Mapping name='A' input='ButtonA' />
                {control}
              </Controller>
            </Controllers>
            """);

        // then it is dropped and reported, and the rest of the controller is still read
        ParsedController pad = result.Controllers.ShouldHaveSingleItem();
        pad.OwnControls.ShouldBeEmpty();
        pad.OwnMappings.ShouldHaveSingleItem();
        _logger.Received().Error(Arg.Is<string>(s => s.Contains("Control") && s.Contains(expected)));
    }

    [Fact]
    public void Read_UnrecognisedElementInController_SkippedWithError()
    {
        // given a typo'd element, which used to be dropped without a word: how a whole button goes
        // missing with nothing to read afterwards
        var result = ReadXml("""
            <Controllers>
              <Controller name='Pad'>
                <Mapping name='C-Up' input='AxisRightStickUp' />
                <Mappping name='C-Down' input='AxisRightStickDown' />
              </Controller>
            </Controllers>
            """);

        // then it is reported and the rest is read
        result.Controllers.ShouldHaveSingleItem().OwnMappings.ShouldHaveSingleItem().Name.ShouldBe("C-Up");
        _logger.Received().Error(Arg.Is<string>(s => s.Contains("Mappping") && s.Contains("Pad")));
    }

    [Fact]
    public void Read_DefaultOnAController_IsLoggedAndIgnored()
    {
        // given a file in the old form, marking its default on a controller
        var result = ReadXml("""
            <Controllers>
              <Controller name='3-Button' />
              <Controller name='6-Button' default='true' />
            </Controllers>
            """);

        // then the attribute is reported with where the default belongs, and no default is named
        _logger.Received().Error(Arg.Is<string>(s => s.Contains("6-Button") && s.Contains("<Controllers default=")));
        result.Default.ShouldBeNull();
    }

    [Fact]
    public void Read_ControllerMissingName_SkippedWithError()
    {
        // given one named controller and one missing its name
        var result = ReadXml("""
            <Controllers>
              <Controller name='Pad' />
              <Controller />
            </Controllers>
            """);

        // then only the named one is read, and the other is reported
        result.Controllers.Select(c => c.Name).ShouldBe(["Pad"]);
        _logger.Received().Error(Arg.Is<string>(s => s.Contains("missing 'name'")));
    }

    [Fact]
    public void Read_TwoControllersWithOneName_KeepsTheFirstAndLogs()
    {
        // given a file declaring the same controller twice
        var result = ReadXml("""
            <Controllers>
              <Controller name='Pad'>
                <Mapping name='A' input='ButtonA' />
              </Controller>
              <Controller name='Pad'>
                <Mapping name='A' input='ButtonB' />
              </Controller>
            </Controllers>
            """);

        // then the first stands and the second is reported
        result.Controllers.ShouldHaveSingleItem().OwnMappings.Select(m => (m.Name, m.Input)).ShouldBe([("A", "ButtonA")]);
        _logger.Received().Error(Arg.Is<string>(s => s.Contains("second <Controller name=\"Pad\">")));
    }

    // ---- <Game> ----

    [Fact]
    public void Read_Game_InheritFromAndMappingEntries()
    {
        // given an entry selecting a controller and remapping two buttons
        var result = ReadGame("""
            <Game romName='OutRun' inheritFrom='Zapper'>
              <Mapping name='Trigger' input='ButtonA' />
              <Mapping name='Start' input='ButtonStart' />
            </Game>
            """);

        // then the controller and both entries are captured in document order
        result.InheritFrom.ShouldBe("Zapper");
        result.Mappings.Select(m => (m.Name, m.Input)).ShouldBe(
        [
            ("Trigger", "ButtonA"),
            ("Start", "ButtonStart"),
        ]);
    }

    [Fact]
    public void Read_GameInheritFrom_IsTrimmed()
    {
        // given an entry naming its controller with stray spaces
        var result = ReadGame("<Game romName='OutRun' inheritFrom=' Zapper '/>");

        // then the controller is named without them
        result.InheritFrom.ShouldBe("Zapper");
    }

    [Fact]
    public void Read_GameEmptyInheritFrom_NamesNoController()
    {
        // given an entry with an empty inheritFrom
        var result = ReadGame("<Game romName='OutRun' inheritFrom='' />");

        // then it names no controller, as one leaving the attribute out does, rather than one
        // called ''
        result.InheritFrom.ShouldBeNull();
    }

    [Fact]
    public void Read_GameKeys_AreTrimmed()
    {
        // given an entry whose ID and ROM name carry stray spaces
        var result = ReadGame("<Game launchBoxId=' 42 ' romName=' OutRun ' />");

        // then both are read without them, with no error
        result.LaunchBoxId.ShouldBe(42);
        result.RomName.ShouldBe("OutRun");
        _logger.DidNotReceive().Error(Arg.Any<string>());
    }

    [Fact]
    public void Read_GameKeyedByLaunchBoxIdAlone_IsKept()
    {
        // given an entry giving only the game's LaunchBox ID, which covers every ROM filed under it
        var result = ReadGame("<Game launchBoxId='42' inheritFrom='Pad' />");

        // then it is kept with no ROM name, and nothing is reported
        result.LaunchBoxId.ShouldBe(42);
        result.RomName.ShouldBeNull();
        _logger.DidNotReceive().Error(Arg.Any<string>());
    }

    [Fact]
    public void Read_GameEmptyLaunchBoxId_IsAbsent()
    {
        // given an entry with an empty launchBoxId beside its ROM name
        var result = ReadGame("<Game launchBoxId='' romName='OutRun' />");

        // then it is keyed by ROM name alone, with no complaint about a number
        result.LaunchBoxId.ShouldBeNull();
        _logger.DidNotReceive().Error(Arg.Any<string>());
    }

    [Fact]
    public void Read_GameLaunchBoxIdNotANumber_IgnoredWithError()
    {
        // given an entry whose launchBoxId isn't a number, beside a ROM name
        var result = ReadGame("<Game launchBoxId='abc' romName='OutRun' />");

        // then the entry is keyed by ROM name alone, and the bad ID is reported
        result.LaunchBoxId.ShouldBeNull();
        _logger.Received().Error(Arg.Is<string>(s => s.Contains("launchBoxId=\"abc\"") && s.Contains("not a number")));
    }

    [Fact]
    public void Read_GameWithNeitherKey_SkippedWithError()
    {
        // given an entry with no launchBoxId and no romName
        var result = ReadXml("<Controllers><Game inheritFrom='Pad' /></Controllers>");

        // then the entry, which nothing could find, is dropped and logged
        result.Games.ShouldBeEmpty();
        _logger.Received().Error(Arg.Is<string>(s => s.Contains("<Game>") && s.Contains("launchBoxId or a romName")));
    }

    [Fact]
    public void Read_TwoGamesWithTheSameKey_KeepsTheFirstAndLogs()
    {
        // given two entries in one file naming the same ROM
        var result = ReadXml("""
            <Controllers>
              <Game romName='OutRun' inheritFrom='First' />
              <Game romName='OUTRUN' inheritFrom='Second' />
            </Controllers>
            """);

        // then the first stands and the second is reported
        result.Games.Select(g => g.InheritFrom).ShouldBe(["First"]);
        _logger.Received().Error(Arg.Is<string>(s => s.Contains("OUTRUN") && s.Contains("already names that game")));
    }

    [Theory]
    [InlineData("left", AnalogToDigitalMode.Left)]
    [InlineData("right", AnalogToDigitalMode.Right)]
    [InlineData("LEFT", AnalogToDigitalMode.Left)]
    [InlineData("Right", AnalogToDigitalMode.Right)]
    public void Read_GameAnalogToDigital_IsCaseInsensitive(string attrValue, AnalogToDigitalMode expected)
    {
        // given an entry with analogToDigital in varying case
        var result = ReadGame($"<Game romName='OutRun' analogToDigital='{attrValue}' />");

        // then the mode is parsed to the matching enumerator regardless of case
        result.AnalogToDigital.ShouldBe(expected);
    }

    [Fact]
    public void Read_GameAnalogToDigitalNone_IsStatedWithNoMode()
    {
        // given an entry switching the mirror off
        var result = ReadGame("<Game romName='OutRun' analogToDigital='none' />");

        // then it states a value, which is no mirroring, rather than inheriting the controller's
        result.StatesAnalogToDigital.ShouldBeTrue();
        result.AnalogToDigital.ShouldBeNull();
    }

    [Fact]
    public void Read_GameInvalidAnalogToDigital_LogsErrorAndLeavesUnset()
    {
        // given an entry with an unrecognized analogToDigital value
        var result = ReadGame("<Game romName='OutRun' analogToDigital='diagonal' />");

        // then it is left unstated and the invalid value is logged
        result.StatesAnalogToDigital.ShouldBeFalse();
        result.AnalogToDigital.ShouldBeNull();
        _logger.Received().Error(Arg.Is<string>(s => s.Contains("diagonal") && s.Contains("analogToDigital")));
    }

    [Fact]
    public void Read_GameMappingEntryMissingNameOrInput_SkippedWithError()
    {
        // given an entry with one valid mapping, one missing name, and one missing input
        var result = ReadGame("""
            <Game romName='OutRun'>
              <Mapping name='A' input='ButtonA' />
              <Mapping input='ButtonB' />
              <Mapping name='C' />
            </Game>
            """);

        // then only the complete entry is kept; each malformed entry produced an error log
        result.Mappings.Select(m => (m.Name, m.Input)).ShouldBe([("A", "ButtonA")]);
        _logger.Received(2).Error(Arg.Is<string>(s => s.Contains("missing 'name' or 'input'")));
    }

    [Fact]
    public void Read_GameUnmap_IsReadIntoTheUnmapsList()
    {
        // given an entry with a mix of <Mapping> and <Unmap> elements
        var result = ReadGame("""
            <Game romName='OutRun'>
              <Mapping name='A' input='ButtonA' />
              <Unmap name='B' />
              <Unmap name='Mode' />
            </Game>
            """);

        // then Unmaps collects the names; Mappings is unaffected
        result.Mappings.Select(m => (m.Name, m.Input)).ShouldBe([("A", "ButtonA")]);
        result.Unmaps.ShouldBe(["B", "Mode"]);
    }

    [Fact]
    public void Read_GameUnmapMissingName_SkippedWithError()
    {
        // given an entry with an <Unmap> that has no name attribute
        var result = ReadGame("""
            <Game romName='OutRun'>
              <Unmap name='B' />
              <Unmap />
            </Game>
            """);

        // then the malformed element is dropped and the rest survive
        result.Unmaps.ShouldBe(["B"]);
        _logger.Received().Error(Arg.Is<string>(s => s.Contains("<Unmap>") && s.Contains("missing 'name'")));
    }

    [Fact]
    public void Read_GameControl_IsReadAlongsideMappings()
    {
        // given an entry declaring a control of its own
        var result = ReadGame("""
            <Game romName='OutRun'>
              <Control name='Pedals' mappings='A B' />
              <Mapping name='A' input='ButtonX' />
            </Game>
            """);

        // then the control is read as a controller's would be
        result.Controls.Select(c => (c.Name, string.Join(" ", c.Mappings))).ShouldBe([("Pedals", "A B")]);
        _logger.DidNotReceive().Error(Arg.Any<string>());
    }

    [Fact]
    public void Read_GameUnrecognisedElement_SkippedWithError()
    {
        // given an entry with a typo'd element
        var result = ReadGame("""
            <Game romName='OutRun'>
              <Mappin name='A' input='ButtonA' />
            </Game>
            """);

        // then it is logged rather than silently dropped
        result.Mappings.ShouldBeEmpty();
        _logger.Received().Error(Arg.Is<string>(s => s.Contains("<Mappin>") && s.Contains("romName=\"OutRun\"")));
    }
}
