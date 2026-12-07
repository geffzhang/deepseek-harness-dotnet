namespace Dsh.Tools.Tests;

public sealed class WorkflowErrorRulesTests
{
    [Fact]
    public void T561WorkflowErrorIsFatalByNameAndDefault()
    {
        var error = new WorkflowError("bad meta", "META_INVALID");

        Assert.Equal("bad meta", error.Message);
        Assert.Equal("META_INVALID", error.Code);
        Assert.Equal("WorkflowError", error.Name);
        Assert.True(error.Fatal);
        Assert.True(WorkflowErrorRules.IsFatal(error));
    }

    [Fact]
    public void T562FatalityRequiresRealWorkflowErrorWithFatalSet()
    {
        Assert.False(WorkflowErrorRules.IsFatal(new WorkflowError("soft", "AGENT_RESULT", fatal: false)));
        Assert.False(WorkflowErrorRules.IsFatal(new InvalidOperationException("ordinary")));
        Assert.False(WorkflowErrorRules.IsFatal(null));
        Assert.False(WorkflowErrorRules.IsFatal(new FakeFatalError()));
    }

    [Fact]
    public void T563ErrorCodeTaxonomyIsClosed()
    {
        Assert.Equal(
        [
            "SCRIPT_PARSE", "META_INVALID", "INVALID_ARGUMENT", "UNSUPPORTED_OPTION",
            "UNSUPPORTED_SCHEMA", "AGENT_CAP", "ITEM_CAP", "AGENT_START", "AGENT_RESULT",
            "RESULT_UNSERIALIZABLE", "CANCELLED",
        ], WorkflowErrorRules.Codes);

        foreach (var code in WorkflowErrorRules.Codes)
        {
            Assert.True(WorkflowErrorRules.IsFatal(new WorkflowError(code, code)));
        }
    }

    [Fact]
    public void T564ListenerErrorsRenderEvenWhenCoercionThrows()
    {
        Assert.Equal("boom", WorkflowErrorRules.RenderListenerError(new RenderableError()));
        Assert.Equal("null", WorkflowErrorRules.RenderListenerError(null));
        Assert.Equal("[unrenderable thrown value]", WorkflowErrorRules.RenderListenerError(new UnrenderableError()));
    }

    private sealed class RenderableError
    {
        public override string ToString() => "boom";
    }

    private sealed class FakeFatalError
    {
        public bool Fatal => true;
    }

    private sealed class UnrenderableError
    {
        public override string ToString() => throw new InvalidOperationException("cannot render");
    }
}
