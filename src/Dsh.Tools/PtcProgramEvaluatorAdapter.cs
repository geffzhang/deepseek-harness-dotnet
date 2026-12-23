namespace Dsh.Tools;

/// <summary>
/// 把 §1124 子进程控制握手接缝接到 §1133 程序编排（上游 <c>process.ts</c> 调
/// <c>runProgram</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>只做端口/流/启动载荷的形状桥接。</b> <see cref="PtcChildProcess"/> 的
/// <see cref="IProgramEvaluator"/> 用 <see cref="IProgramPort"/> 与
/// <see cref="IProgramOutputStream"/>；<see cref="PtcProgramRunner"/> 用
/// <see cref="IPtcProgramPort"/> 与 <see cref="PtcProgramStream"/>。本适配器把
/// <c>OnReply</c> 接成事件、把输出流接成写入委托、把 <c>boot.data</c> 解析成
/// <see cref="PtcProgramBoot"/>，然后委托编排器跑完并发出唯一 <c>done</c>。
/// </para>
/// <para>
/// <b>形状差：</b> 程序求值体仍由 <see cref="IPtcProgramEvaluator"/> 注入；
/// 本仓不内嵌 JS/Python 解释器，启动载荷中的 <c>code</c> 只作为只读输入交给求值器。
/// </para>
/// </remarks>
public sealed class PtcProgramEvaluatorAdapter(IPtcProgramEvaluator evaluator) : IProgramEvaluator
{
    public async Task<PtcJsonValue?> EvaluateAsync(
        PtcJsonValue bootData,
        IProgramPort port,
        IProgramOutputStream stdout,
        IProgramOutputStream stderr)
    {
        ArgumentNullException.ThrowIfNull(port);
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);

        var boot = ParseBoot(bootData);
        var programPort = new ProgramPortAdapter(port);
        var done = await PtcProgramRunner.RunAsync(
            programPort,
            boot,
            evaluator,
            new PtcProgramStream((text, _) => stdout.Write(text)),
            new PtcProgramStream((text, _) => stderr.Write(text))).ConfigureAwait(false);
        return done.Entries.TryGetValue("value", out var wire) ? PtcJsonWireCodec.Decode(wire) : null;
    }

    /// <summary>解析宿主 boot 帧里的程序启动载荷（上游 <c>ProgramBootData</c>）。</summary>
    public static PtcProgramBoot ParseBoot(PtcJsonValue bootData)
    {
        if (bootData is not PtcJsonObject obj ||
            !obj.Entries.TryGetValue("maxOutputBytes", out var limitValue) ||
            limitValue is not PtcJsonNumber { Value: var limitNumber } ||
            !double.IsFinite(limitNumber) || limitNumber != Math.Floor(limitNumber) ||
            limitNumber < 4 || limitNumber > int.MaxValue ||
            !obj.Entries.TryGetValue("namespaces", out var namespacesValue) ||
            namespacesValue is not PtcJsonArray namespacesArray)
        {
            throw new InvalidOperationException("invalid program boot data");
        }

        var code = obj.Entries.TryGetValue("code", out var codeValue) && codeValue is PtcJsonString codeText
            ? codeText.Value
            : string.Empty;
        var declarations = new List<PtcNamespaceDeclaration>(namespacesArray.Items.Count);
        foreach (var item in namespacesArray.Items)
        {
            if (item is not PtcJsonObject ns ||
                !ns.Entries.TryGetValue("global", out var globalValue) ||
                globalValue is not PtcJsonString { Value: var global } ||
                string.IsNullOrEmpty(global) ||
                !ns.Entries.TryGetValue("names", out var namesValue) ||
                namesValue is not PtcJsonArray namesArray)
            {
                throw new InvalidOperationException("invalid program boot data");
            }

            var names = new List<string>(namesArray.Items.Count);
            foreach (var nameValue in namesArray.Items)
            {
                if (nameValue is not PtcJsonString name) throw new InvalidOperationException("invalid program boot data");
                names.Add(name.Value);
            }

            PtcBindingErrorDescriptor? errorClass = null;
            if (ns.Entries.TryGetValue("errorClass", out var classValue))
            {
                if (classValue is not PtcJsonObject classObj ||
                    !classObj.Entries.TryGetValue("name", out var className) ||
                    className is not PtcJsonString { Value: var classNameText } ||
                    !classObj.Entries.TryGetValue("memberNameProperty", out var memberName) ||
                    memberName is not PtcJsonString { Value: var memberNameText })
                {
                    throw new InvalidOperationException("invalid program boot data");
                }

                errorClass = new PtcBindingErrorDescriptor(classNameText, memberNameText);
            }

            declarations.Add(new PtcNamespaceDeclaration(global, names, errorClass));
        }

        return new PtcProgramBoot((int)limitNumber, declarations, code);
    }

    private sealed class ProgramPortAdapter : IPtcProgramPort
    {
        public ProgramPortAdapter(IProgramPort port)
        {
            port.OnReply(message => Message?.Invoke(message));
            _port = port;
        }

        private readonly IProgramPort _port;

        public event Action<PtcJsonValue>? Message;

        public void PostMessage(PtcJsonValue message) => _port.PostMessage(message);
    }
}
