using System;
using Hypera.Bytecode;
using Hypera.Runtime;
using Hypera.Tests.Compiler;
using Xunit;

namespace Hypera.Core.Tests;

public sealed class UnimplementedOpCodeTests
{
    [Theory]
    [InlineData(OpCode.CallExtension)]
    [InlineData(OpCode.LoadByRefTarget)]
    public void Run_ReservedOpCode_FaultsWithNotSupported(OpCode op)
    {
        var module = new BytecodeModule
        {
            Header = BytecodeModuleHeader.Create(2, 1, 0, 0, 0),
            Instructions = [Instruction.Simple(op), Instruction.Simple(OpCode.ReturnVoid)],
            Functions = [new FunctionDescriptor(0, "SYSTEM_TITLE", 0, 2, 1, 1, false, null, EventDirectiveFlags.None, [], [])],
        };
        BytecodeVerifier.Verify(module);
        using var engine = new EmueraEngine(module, new CompilerMemoryVfs());

        engine.PushEntryFrame(module.Functions[0]);
        EngineStepStatus status = engine.Step(10);

        Assert.Equal(EngineStepStatus.Faulted, status);
        NotSupportedException fault = Assert.IsType<NotSupportedException>(engine.FaultException);
        Assert.Contains(op.ToString(), fault.Message);
    }
}
