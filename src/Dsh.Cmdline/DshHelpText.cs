namespace Dsh.Cmdline;

/// <summary>启动器自己的两段帮助文本（上游 commander 按命令树渲染的产物，逐字节照抄）。</summary>
/// <remarks>
/// <para>
/// <b>为什么是常量而不是渲染器。</b> 上游这两段文本由 commander 排版生成（列宽、折行、
/// 缩进都是它的算法）。本仓禁用 commander，若自己写一个排版器，产出的字节必须与它逐字节相同——
/// 那等于把它的排版算法抄一遍，而抄错一个空格就是"帮助文本变了"这类难查的差异。
/// 所以直接固化文本：**它是语料，不是代码**。
/// </para>
/// <para>
/// <b>代价写在这里。</b> 上游增删一个选项，这两段文本会变、本仓不会——症状是语料里
/// `stdout` 那一列对不上。这**是想要的**：语料由上游实跑生成（见
/// <c>fixtures/args-oracle.jsonl</c> 的 <c>_note</c>），重录时差异会直接显形。
/// </para>
/// <para>
/// <b>启动器的帮助只在"没有应用可交付时"打印</b>：上游把 <c>-h</c> 交给被启动的应用
/// （`helpOption(false)`），所以 `dsh web -h` 打的是 web 应用自己的帮助，不是这一段。
/// 这一段只在 <c>dsh -h</c>、`dsh --help`、以及"没有任何 profile 但参数里带 -h"时出现。
/// </para>
/// <para>
/// <b>两段的触发条件不同，而这是本层最容易混的一处。</b> <see cref="Launcher"/> 靠"参数里
/// 有没有 <c>-h</c>"触发（它是被当作未知选项收下的）；<see cref="Plugin"/> 是 <c>plugin</c>
/// 子命令**真的注册了** <c>helpOption</c>，所以它在两种情形下出现：扫描期就认出了
/// <c>-h/--help</c>，或者 <c>--help</c> 落在 commander 的 <c>unknown</c> 桶里
/// （即它前面已经出现过别的未知选项）。落在**操作数**桶里不算——`dsh plugin --profile tui add --help`
/// 里的 <c>--help</c> 是转发给 pnpm 的参数。
/// </para>
/// </remarks>
public static class DshHelpText
{
    /// <summary>启动器自己的帮助正文（含末尾空行，共 1818 字节）。</summary>
    public const string Launcher =
        """
        Usage: dsh [--profile] <name> [options] [app-args...]
               dsh plugin --profile <name> <pnpm-args...>

        dsh: boot a DeepSeek Harness profile — an ordered stack of plugin-bundle patch
        layers under your own overrides.

        Arguments:
          args                           arguments for the booted profile's app (see:
                                         dsh --profile <name> --help)

        Options:
          -V, --version                  output the version number
          --profile <name>               the profile under $DSH_HOME/profiles to boot
          --from-default-profile <name>  replace a custom profile with a fresh copy of a
                                         shipped profile template
          --patch <path>                 extra patch-list overlay applied after the
                                         profile layer (repeatable)
          --dump-config                  print the composed profile tree and exit
          --dump-config-schema           print JSON Schema for profile entries and
                                         patches without mounting
          --dump-default-config          print the profile tree without its user layer
                                         or --patch overlays and exit

        Examples:
          dsh web                                   boot the web profile (same as: dsh --profile web)
          dsh rescue --from-default-profile web
                                                    recreate rescue from the shipped web template, then boot it
          dsh headless "run the tests"              answer one task, print the result, and exit
          dsh tui --patch ./extra.yml               boot a custom profile with one extra overlay
          dsh tui --resume <session>                arguments after the launcher flags reach the app
          dsh web --help                            the web app's own flags and help
          dsh plugin --profile tui add <package>    install a plugin into the tui profile


        """;

    /// <summary>`dsh plugin --help` 的帮助正文（414 字节，末尾一个换行）。</summary>
    public const string Plugin =
        """
        Usage: dsh plugin [options] [args...]

        manage a profile's plugins by forwarding the remaining arguments to pnpm in the
        profile directory

        Arguments:
          args              pnpm arguments, forwarded verbatim (add <pkg>, remove <pkg>,
                            why <pkg>, ...)

        Options:
          --profile <name>  the profile whose plugins to manage (initialized on first
                            use)
          -h, --help        show this help

        """;
}
