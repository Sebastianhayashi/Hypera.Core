using Hypera.Plugins;
using Hypera.Runtime;
using Hypera.Tests.Plugins;
using Hypera.VirtualFs;
using Xunit;
using static Hypera.Tests.Plugins.LinkerTestKit;

namespace Hypera.Tests.Persistence;

public sealed class SaveFileRepairTests
{
    private static HyperaGameHost Stored(InMemoryWritableStorage storage, string header, string script)
    {
        HyperaGameHost host = Game(script, header);
        host.Engine.ConfigureWritableStorage(storage);
        return host;
    }

    [Fact]
    public void LoadVar_OfAVariableThatChangedItsType_GivesTheDeclaredValue()
    {
        var storage = new InMemoryWritableStorage();
        using (HyperaGameHost old = Stored(storage, "#DIMS HELD\n#DIM OTHER\n", "@MAIN\nHELD = x\nOTHER = 3\nSAVEVAR \"d\", \"t\", HELD, OTHER\n"))
        {
            Run(old);
        }

        using HyperaGameHost updated = Stored(
            storage, "#DIM HELD = 5\n#DIMS OTHER = \"new\"\n", "@MAIN\nHELD = 1\nOTHER = y\nLOADVAR \"d\"\nPRINTFORML {RESULT} {HELD} %OTHER%\n");

        Assert.Equal("1 5 new\n", Run(updated));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LoadGlobal_SetsAllThatWasSaved_AndNothingElse(bool fromStorage)
    {
        const string Header = "#DIM GLOBAL SAVEDATA KEPT\n#DIMS GLOBAL SAVEDATA WORD\n#DIM GLOBAL PLAIN\n";
        const string Script = "@MAIN\nSAVEGLOBAL\nKEPT = 3\nWORD = x\nGLOBAL:0 = 4\nPLAIN = 7\nLOADGLOBAL\nPRINTFORML {RESULT} {KEPT} [%WORD%] {GLOBAL:0} {PLAIN}\n";
        using HyperaGameHost host = Game(Script, Header);
        if (fromStorage)
        {
            host.Engine.ConfigureWritableStorage(new InMemoryWritableStorage());
        }

        Assert.Equal("1 0 [] 0 7\n", Run(host));
    }

    [Fact]
    public void LoadVar_OfADamagedFile_AnswersNo()
    {
        var storage = new InMemoryWritableStorage();
        using HyperaGameHost host = Stored(storage, "#DIM HELD\n", "@MAIN\nHELD = 3\nSAVEVAR \"d\", \"t\", HELD\n");
        Run(host);
        string path = storage.GetDatVirtualPath("d", isCharaVar: false);
        byte[] whole = storage.ReadAllBytes(path);
        storage.WriteAllBytes(path, whole[..(whole.Length - 3)]);

        using HyperaGameHost reader = Stored(storage, "#DIM HELD\n", "@MAIN\nHELD = 1\nLOADVAR \"d\"\nPRINTFORML {RESULT} {HELD}\n");

        Assert.Equal("0 1\n", Run(reader));
    }

    [Fact]
    public void PluginCheck_NamesTheSaveDataThatATextSaveCannotHold()
    {
        using var dir = new PluginTestDirectory();
        string root = PluginTestDirectory.Plugin(dir.Root, "p", PluginTestDirectory.Manifest("a.deep", "1.0.0", instructions: ""), "@H\n");
        File.WriteAllText(
            Path.Combine(root, "ERB", "main.ERH"),
            "#DIM SAVEDATA CUBE, 2, 2, 2\n#DIMS SAVEDATA GRID, 2, 2\n#DIM SAVEDATA FLAT, 2, 2\n#DIM WORK, 2, 2, 2\n");

        PluginLoadResult checkedPlugin = PluginPackage.Check(root);

        Assert.NotNull(checkedPlugin.Package);
        Assert.Equal(["CUBE", "GRID"], checkedPlugin.Problems.Where(p => p.Code == "HPX1140").Select(p => p.Arguments[0]).Order());
    }
}
