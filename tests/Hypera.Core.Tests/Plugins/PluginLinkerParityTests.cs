using Hypera.Plugins;
using Hypera.Runtime;
using Xunit;
using static Hypera.Tests.Plugins.LinkerTestKit;

namespace Hypera.Tests.Plugins;

public sealed class PluginLinkerParityTests : IDisposable
{
    private readonly LinkerTestKit _kit = new();

    public void Dispose() => _kit.Dispose();

    private const string Header = """
        #DIM GRID, 3, 4
        #DIM NUMBERS = 5, 1, 4
        #DIM COPY, 3
        #DIM CONST TOP_END = 4
        #DIMS WORDS = "a", "b"
        #DIM BIG
        """;

    private const string Body = """
        @BODY
        #DIM KEPT, 3
        #DIM DYNAMIC TEMP, 2
        FOR LOCAL, 0, TOP_END
            GRID:2:LOCAL = LOCAL * 10
            KEPT:1 += LOCAL
        NEXT
        BIG = 123456789012
        TEMP:1 = 7
        PRINTFORML {GRID:2:3} {KEPT:1} {BIG} {TEMP:1} %WORDS:1%
        SELECTCASE KEPT:1
            CASE 1, 2
                PRINTL low
            CASE 3 TO 9
                PRINTL middle
            CASEELSE
                PRINTL high
        ENDSELECT
        REPEAT 3
            LOCALS += TOSTR(COUNT)
        REND
        PRINTFORML %LOCALS%
        ARRAYCOPY "NUMBERS", "COPY"
        ARRAYSORT NUMBERS
        VARSET GRID, 2
        PRINTFORML {NUMBERS:0}{NUMBERS:1}{NUMBERS:2} {COPY:0}{COPY:1}{COPY:2} {GRID:1:1} {VARSIZE("GRID", 1)}
        CALL FILL(KEPT)
        CALL FILL(LOCAL)
        PRINTFORML {KEPT:2} {LOCAL:2} {GETVAR("LOCAL:2")} {GETVAR("LOCAL@BODY:2")}
        LOCALS:1 = NUMBERS
        PRINTFORML {GETVAR(LOCALS:1 + ":2")} {EXISTVAR("GRID") > 0} {FACT(5)} %TWICE("x")%
        LOCALS:2 = DEFAULTS
        CALLFORM %LOCALS:2%
        CALL DEFAULTS(1)
        TRYCCALL MISSING
            PRINTL found
        CATCH
            PRINTL missing
        ENDCATCH
        STRLEN abc
        PRINTFORML {RESULT} {MATCH(NUMBERS, 4)}
        GOTO DONE
        PRINTL skipped
        $DONE
        PRINTFORML %__FUNCTION__%

        @FILL(VALUES)
        #DIM REF VALUES
        VALUES:2 = 99

        @DEFAULTS(ARG = 6, ARG:1 = 7)
        PRINTFORML {ARG} {ARG:1}

        @FACT(ARG)
        #FUNCTION
        IF ARG <= 1
            RETURNF 1
        ENDIF
        RETURNF ARG * FACT(ARG - 1)

        @TWICE(ARGS)
        #FUNCTIONS
        RETURNF ARGS + ARGS
        """;

    [Fact]
    public void TheSameSource_BehavesTheSameAsAGameAndAsAPlugin()
    {
        PluginPackage alice = _kit.Plugin("alice.parity", "@H\nCALL BODY\n" + Body, ["GO()=H"], Header);
        using HyperaGameHost asGame = Game("@MAIN\nCALL BODY\n" + Body, Header);
        using HyperaGameHost asPlugin = Game(
            "@MAIN\nGO\n@BODY\nPRINTL the game's body\n",
            "#HPR_INSTR GO()\n#DIM GRID, 9\n#DIM NUMBERS, 9\n",
            [alice]);

        string expected = Run(asGame);

        Assert.Contains("missing", expected);
        Assert.Equal(expected, Run(asPlugin));
    }

    [Fact]
    public void ArgumentCount_IsTheNumberTheCallerWrote()
    {
        using HyperaGameHost host = Game(
            "@MAIN\nCALL COUNTED\nCALL COUNTED(1)\nCALL COUNTED(1, 2)\nCALLFORM COUNTED(1)\n@COUNTED(ARG = 6, ARG:1 = 7)\nPRINTFORM {HPR_ARGCOUNT()}\n");

        Assert.Equal("0121\n", Run(host));
    }

    [Fact]
    public void GameSlots_KeepTheirNumbers_WithPluginsThatCreateMoreWhileRunning()
    {
        PluginPackage alice = _kit.Plugin("alice.slots", "@H\nCALL NOARGS, 8, 9\n@NOARGS\nPRINTFORML {ARG}{ARG:1}\n", ["GO()=H"]);
        const string Script = "@MAIN\nGO\nCALL LATE, 1\n@LATE\nPRINTFORML {LOCAL:0}{ARG}\n";
        using HyperaGameHost plain = Game(Script, "#HPR_INSTR GO()\n");
        using HyperaGameHost linked = Game(Script, "#HPR_INSTR GO()\n", [alice]);
        Start(plain);
        Assert.Equal("89\n01\n", Run(linked));

        var names = (VariableStore)plain.Engine.Variables!;
        var linkedNames = (VariableStore)linked.Engine.Variables!;
        foreach (string name in new[] { "RESULT", "FLAG", "LOCAL@LATE", "ARG@LATE" })
        {
            Assert.Equal(names.TryResolveSlot(name, out int a) ? a : -1, linkedNames.TryResolveSlot(name, out int b) ? b : -1);
        }
    }

    [Fact]
    public void SaveState_TakenInTheGame_KeepsEachPluginsValuesItsOwn()
    {
        PluginPackage alice = _kit.Plugin("alice.keep", "@H\nSEEN += 5\nPRINTFORML {SEEN}\n", ["GO()=H"], "#DIM SEEN\n");
        PluginPackage bob = _kit.Plugin("bob.keep", "@H\nSEEN += 1\nPRINTFORML {SEEN}\n", ["GO()=H"], "#DIM SEEN\n");
        const string Script = "@MAIN\nGO\nMINE = 3\nINPUT\nPRINTFORML {MINE}\nGO\n";
        const string Declarations = "#HPR_INSTR GO()\n#DIM MINE\n";
        using HyperaGameHost first = Game(Script, Declarations, [alice]);
        Start(first);
        byte[] saved = first.Engine.ExportSaveState();

        string Resume(params PluginPackage[] plugins)
        {
            using HyperaGameHost host = Game(Script, Declarations, plugins);
            var result = host.Engine.ImportSaveState(saved);
            Assert.True(result.Succeeded, result.ErrorMessage);
            host.Engine.SubmitInput(new InputResponse(host.Engine.PendingInputRequest!.GenerationId, IntValue: 0));
            host.Engine.Step(10_000);
            return Output(host.Engine);
        }

        Assert.Equal("3\n10\n", Resume(alice));
        Assert.Equal("3\n1\n", Resume(bob));
        Assert.Equal("3\n1\n", Resume(bob, alice));
        Assert.Equal("3\n", Resume());
    }

    [Fact]
    public void Groups_GoToOnePlugin_AndAMisfitDoesNotServe()
    {
        PluginPackage alice = _kit.Plugin("alice.pair", "@A\nPRINTL alice open\n@B\nPRINTL alice close\n", ["OPEN()=A", "CLOSE()=B"]);
        PluginPackage bob = _kit.Plugin("bob.half", "@A\nPRINTL bob open\n", ["OPEN()=A"]);
        PluginPackage carol = _kit.Plugin("carol.wrong", "@A(ARGS)\nPRINTL carol\n", ["OPEN(STR s)=A"]);
        using HyperaGameHost host = Game(
            "@MAIN\nOPEN\nCLOSE\n",
            "#HPR_INSTR OPEN()\n#HPR_INSTR CLOSE()\n",
            [carol, alice, bob]);

        Assert.Equal("alice open\nalice close\n", Run(host));
        Assert.DoesNotContain(host.Binding.Instructions, i => i.ProviderId != "alice.pair");
    }
}
