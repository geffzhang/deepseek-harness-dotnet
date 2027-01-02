namespace Dsh.Desktop;

using System.Globalization;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Dsh.Desktop.Host;
using Dsh.Infra;

/// <summary>主窗口：启动状态 ＋ 一条可发送、可回放的时间线。</summary>
/// <remarks>
/// <para>
/// <b>它只认识 <see cref="DesktopStatus"/>、<see cref="DesktopSession"/> 与
/// <see cref="DesktopTurnEvent"/>，不认识 <c>Context</c>。</b> 界面显示什么因此能在
/// "不起核心"的情况下被判据钉住：判据喂一支事件列表，读回几行文本，不跑模型也不跑工具。
/// </para>
/// <para>
/// <b>两条构造器路径都在用。</b> 无参那个是 XAML 预览器要的；给它一支明确的"未启动"失败态，
/// 而不是伪造一个成功的样子。
/// </para>
/// </remarks>
public sealed partial class MainWindow : Window
{
    private readonly DesktopSession? _session;
    private readonly DesktopProjects? _projects;
    private readonly IDesktopSubagentSettings? _settings;
    private readonly IDesktopSubagentSettingsCard? _settingsCard;
    private bool _refreshingSettings;
    // §1214 审批接管：显式传进来的接缝优先（判据用它塞假接缝），否则跟着当前项目走。
    private readonly IDesktopApprovalAnswers? _answersOverride;
    private IDesktopApprovalAnswers? _answers;
    // §1216/§1217 审批明细接缝（上游 conversation.approval.detail 子槽，由聊天侧按当前会话快照解析）：
    // 显式传入优先，否则跟当前会话（再退到项目当前会话）。
    private readonly IDesktopApprovalDetails? _detailsOverride;
    private IDesktopApprovalDetails? _details;
    private string? _pendingApprovalTicket;
    private bool _approvalAnswered;
    // §1216 多张待决并存：登记序（上游 slot 选择器同优先级后到者胜），胜者是最后一支在册票据。
    private readonly List<(string Id, string ToolName, string Reason, string? CallId)> _liveTickets = [];
    private bool _composerVisible;
    private DesktopWorkspace? _workspace;
    private DesktopSession? _current;
    private bool _switching;
    private IDisposable? _sessionSubscription;
    private int _bindingGeneration;
    private readonly DesktopTimelineProjector _timeline = new();
    private readonly IDesktopClipboard _clipboard;
    private readonly ICodeHighlightTokenizer _tokenizer;
    private readonly Dictionary<int, StreamingHighlightSession> _streamSessions = [];
    private readonly List<List<Control>> _visualRows = [];

    /// <summary>建一个未启动状态的主窗口（XAML 预览器用）。</summary>
    public MainWindow()
        : this(DesktopStatus.Failed("preview: the core is not booted"))
    {
    }

    /// <summary>按一份启动状态建主窗口（不带会话，只读）。</summary>
    /// <param name="status">核心的启动状态。</param>
    public MainWindow(DesktopStatus status)
        : this(status, null)
    {
    }

    /// <summary>按启动状态和会话建主窗口。</summary>
    /// <param name="status">核心的启动状态。</param>
    /// <param name="session">能发消息的会话；失败启动时为 <see langword="null"/>。</param>
    public MainWindow(DesktopStatus status, DesktopSession? session)
        : this(status, session, null)
    {
    }

    /// <summary>按启动状态与多会话工作区建主窗口。</summary>
    /// <param name="status">核心的启动状态。</param>
    /// <param name="session">单会话（兼容旧入口）。</param>
    /// <param name="workspace">多会话工作区；给了它就以它的当前会话为准。</param>
    public MainWindow(DesktopStatus status, DesktopSession? session, DesktopWorkspace? workspace)
        : this(status, session, workspace, null)
    {
    }

    /// <summary>按启动状态与项目集合建主窗口（P3f）。</summary>
    /// <param name="status">核心的启动状态。</param>
    /// <param name="session">单会话（兼容旧入口）。</param>
    /// <param name="workspace">多会话工作区（兼容旧入口）。</param>
    /// <param name="projects">项目集合；给了它就以当前项目的工作区为准。</param>
    public MainWindow(
        DesktopStatus status,
        DesktopSession? session,
        DesktopWorkspace? workspace,
        DesktopProjects? projects,
        IDesktopClipboard? clipboard = null,
        ICodeHighlightTokenizer? tokenizer = null,
        IDesktopSubagentSettings? settings = null,
        IDesktopSubagentSettingsCard? settingsCard = null,
        IDesktopApprovalAnswers? answers = null,
        IDesktopApprovalDetails? details = null)
    {
        ArgumentNullException.ThrowIfNull(status);
        _session = session;
        _projects = projects;
        _workspace = projects?.Current.Workspace ?? workspace;
        _current = _workspace?.Current ?? session;
        _settings = settings ?? settingsCard ?? projects?.Settings;
        _settingsCard = settingsCard ?? settings as IDesktopSubagentSettingsCard ?? projects?.Settings;
        _answersOverride = answers;
        _answers = answers ?? projects?.Answers;
        _detailsOverride = details;
        _details = details ?? (IDesktopApprovalDetails?)_current ?? projects?.Details;

        InitializeComponent();
        _clipboard = clipboard ?? new AvaloniaDesktopClipboard(this);
        _tokenizer = tokenizer ?? PlainCodeHighlightTokenizer.Instance;
        Apply(status);
        RefreshProjectPicker();
        RefreshSessionPicker();

        SendButton.Click += OnSend;
        NewSessionButton.Click += OnNewSession;
        SessionPicker.SelectionChanged += OnSessionChanged;
        NewProjectButton.Click += OnNewProject;
        RenameProjectButton.Click += OnRenameProject;
        DeleteProjectButton.Click += OnDeleteProject;
        ProjectPicker.SelectionChanged += OnProjectChanged;
        SettingsToggleButton.Click += OnToggleSettings;
        SettingsCloseButton.Click += OnCloseSettings;
        SettingsSavePresetButton.Click += OnSavePreset;
        SettingsActivateButton.Click += OnActivatePreset;
        SettingsDeleteButton.Click += OnDeletePreset;
        // TextChanged 在 Avalonia 里是异步渲染后事件；用同步的 TextProperty 变更
        // 保证"改完立刻点保存"读到的是最新草稿。
        SettingsMaxDepthInput.PropertyChanged += OnEditLimitProperty;
        SettingsMaxActiveInput.PropertyChanged += OnEditLimitProperty;
        SettingsResetLimitsButton.Click += OnResetLimits;
        SettingsModelSelectionToggle.Click += OnToggleModelSelection;
        SettingsRetryCatalogButton.Click += OnRetryCatalog;
        SettingsSaveCardButton.Click += OnSaveCard;
        SettingsDiscardCardButton.Click += OnDiscardCard;
        // §1214 审批接管：按钮给出答案，键盘快捷键与上游 fixed shortcuts 同型
        // （approval.allow＝Enter，approval.reject＝Esc）。
        ApprovalAllowButton.Click += OnApprovalAllow;
        ApprovalRejectButton.Click += OnApprovalReject;
        KeyDown += OnApprovalKey;
        var limitsVisible = _settingsCard is not null;
        SettingsMaxDepthInput.IsVisible = limitsVisible;
        SettingsMaxActiveInput.IsVisible = limitsVisible;
        SettingsResetLimitsButton.IsVisible = limitsVisible;
        SettingsModelSelectionToggle.IsVisible = limitsVisible;
        SettingsRetryCatalogButton.IsVisible = limitsVisible;
        SettingsSaveCardButton.IsVisible = limitsVisible;
        SettingsDiscardCardButton.IsVisible = limitsVisible;
        SettingsToggleButton.IsVisible = _settings is not null;
        BindSession();
    }

    private void OnToggleSettings(object? sender, RoutedEventArgs e)
    {
        SettingsPanel.IsVisible = true;
        RefreshSettings();
    }

    private void OnCloseSettings(object? sender, RoutedEventArgs e) => SettingsPanel.IsVisible = false;

    private void RefreshSettings()
    {
        if (_settings is null) return;
        _refreshingSettings = true;
        try
        {
            var document = _settings.Snapshot();
            var providers = _settings.ProviderNames();
            var active = document.ActivePresetId;
            SettingsProvidersText.Text = providers.Count == 0
                ? "外部 provider：无（在 config.json 的 desktop-subagent-providers 中声明）"
                : "外部 provider：" + string.Join("、", providers);
            SettingsProviderPicker.ItemsSource = providers;
            if (providers.Count > 0 && SettingsProviderPicker.SelectedItem is not string)
                SettingsProviderPicker.SelectedItem = active is not null
                    && document.Presets.FirstOrDefault(item => item.Id == active) is { } chosen
                    && providers.Contains(chosen.ProviderName)
                        ? chosen.ProviderName
                        : providers[0];
            SettingsPresetPicker.ItemsSource = document.Presets.Select(item => item.Id).ToArray();
            SettingsPresetPicker.SelectedItem = active;
            var status = active is null
                ? $"已保存 {document.Presets.Count} 个 preset；未选中"
                : $"已保存 {document.Presets.Count} 个 preset；当前：{active}";
            if (_settingsCard is not null) status += RefreshCardSettings(_settingsCard.Card);
            SettingsStatusText.Text = status;
            SettingsErrorText.IsVisible = false;
        }
        finally
        {
            _refreshingSettings = false;
        }
    }

    private string RefreshCardSettings(DesktopSubagentCard card)
    {
        var state = card.State();
        SettingsMaxDepthInput.Text = state.Limits.MaxDepth.Text;
        SettingsMaxActiveInput.Text = state.Limits.MaxActiveSubagents.Text;
        SettingsModelSelectionToggle.IsChecked = state.Models.Enabled;
        SettingsCatalogStatusText.Text = state.Models.Conflicted
            ? $"目录：{state.Models.CatalogStatus}（候选 {state.Models.Candidates.Count}）；配置已被外部改写，请放弃或重试"
            : $"目录：{state.Models.CatalogStatus}（候选 {state.Models.Candidates.Count}）";

        SettingsModelCandidates.Children.Clear();
        foreach (var candidate in state.Models.Candidates)
        {
            var box = new CheckBox
            {
                Content = candidate.Available
                    ? $"{candidate.ProviderName} / {candidate.ModelName}"
                    : $"{candidate.ProviderName} / {candidate.ModelName}（已下架）",
                IsChecked = candidate.Selected,
                Tag = candidate.Key,
            };
            box.Click += (_, _) =>
            {
                if (_settingsCard is null || _refreshingSettings) return;
                try
                {
                    _settingsCard.Card.Models.ToggleModel(candidate.Key);
                    RefreshSettings();
                }
                catch (Exception error)
                {
                    SettingError(error);
                }
            };
            SettingsModelCandidates.Children.Add(box);
        }

        var notes = new List<string>();
        if (state.Limits.MaxDepth.Invalid || state.Limits.MaxActiveSubagents.Invalid) notes.Add("上限格式非法");
        if (state.Models.Shell.Invalid) notes.Add("启用模型选择需至少一条授权路由");
        if (state.Models.Conflicted) notes.Add("草稿冲突");
        if (state.Shell.Saving) notes.Add("保存中");
        if (state.Shell.Failed) notes.Add("上次保存未落地");
        if (notes.Count == 0) return state.Shell.Dirty ? "；卡片有未保存草稿" : string.Empty;
        return "；" + string.Join("、", notes);
    }

    private void OnEditLimitProperty(object? sender, Avalonia.AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == TextBox.TextProperty) OnEditLimit(sender);
    }

    private void OnEditLimit(object? sender)
    {
        if (_settingsCard is null || _refreshingSettings) return;
        var field = ReferenceEquals(sender, SettingsMaxDepthInput) ? "maxDepth" : "maxActiveSubagents";
        _settingsCard.Card.Limits.Edit(field, (sender as TextBox)?.Text ?? string.Empty);
        var state = _settingsCard.Card.State();
        if (state.Limits.MaxDepth.Invalid)
        {
            SettingsErrorText.Text = "maxDepth 需为非负安全整数";
            SettingsErrorText.IsVisible = true;
        }
        else if (state.Limits.MaxActiveSubagents.Invalid)
        {
            SettingsErrorText.Text = "maxActiveSubagents 需为正安全整数";
            SettingsErrorText.IsVisible = true;
        }
        else SettingsErrorText.IsVisible = false;
    }

    private void OnResetLimits(object? sender, RoutedEventArgs e)
    {
        if (_settingsCard is null) return;
        _settingsCard.Card.Limits.ResetField("maxDepth");
        _settingsCard.Card.Limits.ResetField("maxActiveSubagents");
        RefreshSettings();
    }

    private void OnToggleModelSelection(object? sender, RoutedEventArgs e)
    {
        if (_settingsCard is null) return;
        _settingsCard.Card.Models.ToggleEnabled();
        RefreshSettings();
    }

    private void OnRetryCatalog(object? sender, RoutedEventArgs e)
    {
        if (_settingsCard is null) return;
        _settingsCard.Card.Models.RetryCatalog();
        RefreshSettings();
    }

    private void OnSaveCard(object? sender, RoutedEventArgs e)
    {
        if (_settingsCard is null) return;
        try
        {
            _settingsCard.Card.Save();
            RefreshSettings();
        }
        catch (Exception error)
        {
            SettingError(error);
        }
    }

    private void OnDiscardCard(object? sender, RoutedEventArgs e)
    {
        if (_settingsCard is null) return;
        _settingsCard.Card.Discard();
        RefreshSettings();
    }

    private void SettingError(Exception error)
    {
        SettingsErrorText.Text = error.Message;
        SettingsErrorText.IsVisible = true;
    }

    private void OnSavePreset(object? sender, RoutedEventArgs e)
    {
        if (_settings is null) return;
        try
        {
            var id = SettingsPresetIdInput.Text?.Trim() ?? string.Empty;
            var name = SettingsPresetNameInput.Text?.Trim() ?? string.Empty;
            var provider = SettingsProviderPicker.SelectedItem as string ?? string.Empty;
            var model = string.IsNullOrWhiteSpace(SettingsPresetModelInput.Text)
                ? null : SettingsPresetModelInput.Text.Trim();
            var description = SettingsPresetDescriptionInput.Text?.Trim() ?? string.Empty;
            _settings.SavePreset(SubagentPreset.Create(id, name, provider, model, description));
            SettingsPresetIdInput.Text = string.Empty;
            SettingsPresetNameInput.Text = string.Empty;
            SettingsPresetModelInput.Text = string.Empty;
            SettingsPresetDescriptionInput.Text = string.Empty;
            RefreshSettings();
        }
        catch (Exception error)
        {
            SettingError(error);
        }
    }

    private void OnActivatePreset(object? sender, RoutedEventArgs e)
    {
        if (_settings is null || SettingsPresetPicker.SelectedItem is not string id) return;
        try
        {
            _settings.SelectPreset(id);
            RefreshSettings();
        }
        catch (Exception error)
        {
            SettingError(error);
        }
    }

    private void OnDeletePreset(object? sender, RoutedEventArgs e)
    {
        if (_settings is null || SettingsPresetPicker.SelectedItem is not string id) return;
        try
        {
            _settings.DeletePreset(id);
            RefreshSettings();
        }
        catch (Exception error)
        {
            SettingError(error);
        }
    }

    private void RefreshProjectPicker()
    {
        if (_projects is null)
        {
            ProjectPicker.ItemsSource = null;
            ProjectPicker.IsVisible = false;
            NewProjectButton.IsVisible = false;
            RenameProjectButton.IsVisible = false;
            DeleteProjectButton.IsVisible = false;
            ProjectNameInput.IsVisible = false;
            ProjectNameText.IsVisible = false;
            ProjectNameText.Text = string.Empty;
            return;
        }

        ProjectPicker.IsVisible = true;
        NewProjectButton.IsVisible = true;
        RenameProjectButton.IsVisible = true;
        DeleteProjectButton.IsVisible = true;
        ProjectNameInput.IsVisible = true;
        ProjectNameText.IsVisible = true;
        ProjectNameText.Text = $"项目：{_projects.Current.Name}";
        ProjectPicker.ItemsSource = _projects.ProjectIds();
        ProjectPicker.SelectedItem = _projects.CurrentId;
    }

    private void OnNewProject(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
    {
        if (_projects is null)
        {
            return;
        }

        // ⚠️ boot 是同步阻塞的 GetAwaiter().GetResult()；在 Avalonia 的 UI 线程上直接调
        //    会撞同步上下文死锁。挪到线程池，等结果回来再更新视图。
        var project = Task.Run(() => _projects.CreateAsync()).GetAwaiter().GetResult();
        SwitchProject(project);
    }

    private void OnRenameProject(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
    {
        if (_projects is null || string.IsNullOrWhiteSpace(ProjectNameInput.Text))
        {
            return;
        }

        // ⚠️ 先把 UI 属性读成局部变量：闭包里直接写 ProjectNameInput.Text 会在
        //    线程池线程上读 Avalonia 对象，抛"另一个线程拥有该对象"。
        var name = ProjectNameInput.Text!;
        var id = _projects.CurrentId;
        // 与新建同因：catalog 写盘是同步阻塞的，挪到线程池再回 UI。
        Task.Run(() => _projects.RenameAsync(id, name)).GetAwaiter().GetResult();
        RefreshProjectPicker();
        ProjectNameInput.Text = string.Empty;
    }

    private void OnDeleteProject(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
    {
        if (_projects is null)
        {
            return;
        }

        var id = _projects.CurrentId;
        Task.Run(() => _projects.DeleteAsync(id)).GetAwaiter().GetResult();
        SwitchProject(_projects.Current);
    }

    private void OnProjectChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (_projects is null || _switching || ProjectPicker.SelectedItem is not string id)
        {
            return;
        }

        SwitchProject(_projects.Switch(id));
    }

    private void SwitchProject(DesktopProject project)
    {
        // ⚠️ 切项目时**整条会话选择器都换掉**，而不是把新会话追加进旧列表：
        //    那会让"项目 A 的 session-1"和"项目 B 的 session-1"两个同名身份同时出现在界面上。
        _workspace = project.Workspace;
        _current = _workspace.Current;
        // 审批答案接缝跟着当前项目走：每个项目有自己的核心上下文与自己的应答者。
        _answers = _answersOverride ?? _projects?.Answers;
        _switching = true;
        try
        {
            RefreshProjectPicker();
            RefreshSessionPicker();
        }
        finally
        {
            _switching = false;
        }

        BindSession();
        SendError.IsVisible = false;
    }

    private void RefreshSessionPicker()
    {
        if (_workspace is null)
        {
            SessionPicker.ItemsSource = null;
            SessionPicker.IsVisible = false;
            NewSessionButton.IsVisible = false;
            return;
        }

        SessionPicker.IsVisible = true;
        NewSessionButton.IsVisible = true;
        SessionPicker.ItemsSource = _workspace.SessionIds();
        SessionPicker.SelectedItem = _current?.Id;
    }

    private void OnNewSession(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
    {
        if (_workspace is null)
        {
            return;
        }

        SwitchTo(_workspace.Create());
    }

    private void OnSessionChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (_workspace is null || _switching || SessionPicker.SelectedItem is not string id)
        {
            return;
        }

        SwitchTo(_workspace.Switch(id));
    }

    private void SwitchTo(DesktopSession session)
    {
        _current = session;
        _switching = true;
        try
        {
            RefreshSessionPicker();
        }
        finally
        {
            _switching = false;
        }

        BindSession();
        SendError.IsVisible = false;
    }

    /// <summary>
    /// 把窗口绑到当前会话的事件流：先清空旧时间线，再由订阅者按序重放历史并继续收实时事件。
    /// </summary>
    /// <remarks>
    /// 切会话时旧订阅必须退掉；但已经投递到 UI 队列里的事件还会到达，
    /// 所以用 generation 号把它们挡在本次绑定之外，避免 B 会话的事件落进 A 的时间线。
    /// </remarks>
    private void BindSession()
    {
        _sessionSubscription?.Dispose();
        _sessionSubscription = null;
        var generation = ++_bindingGeneration;
        _timeline.Reset();
        _streamSessions.Clear();
        _visualRows.Clear();
        Timeline.Children.Clear();
        // 换会话就是换一批待决：旧会话的接管卡片不留残影，重放历史会把还活着的待决再摆出来。
        HideApprovalTakeover();
        // 审批明细跟着当前会话的聊天快照走（§1217 上游 ui-chat ApprovalCommand）：显式接缝优先，
        // 否则取当前会话（会话自己就是聊天侧明细所有者）；重放历史里的待决会用到它，所以先换再订阅。
        _details = _detailsOverride ?? (IDesktopApprovalDetails?)_current ?? _projects?.Details;

        if (_current is null) return;
        _sessionSubscription = _current.Subscribe(
            envelope => DispatchStreamEvent(generation, envelope),
            onError: error => DispatchStreamError(
                generation, $"事件流异常：{error.GetType().Name}: {error.Message}"),
            replayHistory: true);
    }

    private void DispatchStreamEvent(int generation, DesktopStreamEvent envelope)
    {
        void Apply()
        {
            if (generation == _bindingGeneration)
            {
                ObserveApproval(envelope.Event);
                ApplyMutations(_timeline.Apply(envelope));
            }
        }

        if (Dispatcher.UIThread.CheckAccess()) Apply();
        else Dispatcher.UIThread.Post(Apply);
    }

    private void DispatchStreamError(int generation, string text)
    {
        void Apply()
        {
            if (generation != _bindingGeneration) return;
            SendError.Text = text;
            SendError.IsVisible = true;
        }

        if (Dispatcher.UIThread.CheckAccess()) Apply();
        else Dispatcher.UIThread.Post(Apply);
    }

    /// <summary>把一支事件交给审批接管：待决把输入区换成可答的卡片，结论把卡片收回去。</summary>
    /// <remarks>
    /// <b>接管的前提是接缝在场且票据真的在册。</b> 没装应答者（老装配）时审批行仍走时间线里
    /// 的普通一行；重放历史里早已结算的待决（票据已不在册）也不会摆出一张答不了的卡。
    /// 桥接行（票据身份空串，§1216）没有应答缝，同样只走时间线。
    /// </remarks>
    private void ObserveApproval(DesktopTurnEvent evt)
    {
        switch (evt)
        {
            case DesktopTurnEvent.ApprovalPending pending:
                ObserveApprovalPending(pending);
                break;
            case DesktopTurnEvent.ApprovalResolved resolved:
                ObserveApprovalResolved(resolved);
                break;
        }
    }

    /// <summary>
    /// 多张待决并存（上游 slot 选择器）：在册票据按登记序入队，胜者是最后一支；
    /// 胜者换了（同优先级后到者胜）卡片就地换脸，应答态按上游 key 重挂轴复位。
    /// </summary>
    private void ObserveApprovalPending(DesktopTurnEvent.ApprovalPending pending)
    {
        if (pending.Id.Length == 0) return;
        if (_answers?.Pending.Any(item => item.Id == pending.Id) is not true) return;
        _liveTickets.RemoveAll(item => item.Id == pending.Id);
        _liveTickets.Add((pending.Id, pending.ToolName, pending.Reason, pending.CallId));
        ShowApprovalTakeover();
    }

    /// <summary>
    /// 一支待决结算：胜者结算 ⇒ 亮下一张（登记序最后一支），队列空了才收卡；
    /// 非胜者结算 ⇒ 卡片与应答态都不动（上游快照重算仍选中原胜者）。
    /// </summary>
    private void ObserveApprovalResolved(DesktopTurnEvent.ApprovalResolved resolved)
    {
        if (resolved.Id.Length == 0) return;
        var wasWinner = resolved.Id == _pendingApprovalTicket;
        _ = _liveTickets.RemoveAll(item => item.Id == resolved.Id);
        if (!wasWinner) return;
        if (_liveTickets.Count > 0)
        {
            ShowApprovalTakeover();
        }
        else
        {
            HideApprovalTakeover();
        }
    }

    /// <summary>把输入区换成一张待决卡片（上游 ui-approval 的 composer takeover）。</summary>
    private void ShowApprovalTakeover()
    {
        // 登记序最后一支是胜者（上游 slot 选择器同优先级 >= 覆盖的等价物）。
        var (id, toolName, reason, callId) = _liveTickets[^1];
        _pendingApprovalTicket = id;
        _approvalAnswered = false;
        ApprovalAllowButton.IsEnabled = true;
        ApprovalRejectButton.IsEnabled = true;
        // 上游 ApprovalFlow：headline 用理由，没有理由时才是 escalation 文案（zh 词典逐字）。
        ApprovalReason.Text = string.IsNullOrEmpty(reason)
            ? $"工具 {toolName} 请求越权执行"
            : reason;
        // 上游 conversation.approval.detail 子槽：有关联调用且登记了工具自有明细才显示。
        var detail = callId is not null ? _details?.DetailFor(callId) : null;
        ApprovalDetail.Text = detail ?? string.Empty;
        ApprovalDetail.IsVisible = detail is not null;
        ApprovalPanel.IsVisible = true;
        Input.IsVisible = false;
        SendButton.IsVisible = false;
    }

    /// <summary>把卡片收回去、输入区按启动口径复原（启动失败或没有会话时输入区仍该藏着）。</summary>
    private void HideApprovalTakeover()
    {
        _pendingApprovalTicket = null;
        _approvalAnswered = false;
        _liveTickets.Clear();
        ApprovalPanel.IsVisible = false;
        ApprovalAllowButton.IsEnabled = true;
        ApprovalRejectButton.IsEnabled = true;
        ApprovalDetail.IsVisible = false;
        Input.IsVisible = _composerVisible;
        SendButton.IsVisible = _composerVisible;
    }

    private void OnApprovalAllow(object? sender, RoutedEventArgs args) => AnswerApprovalTicket(true);

    private void OnApprovalReject(object? sender, RoutedEventArgs args) => AnswerApprovalTicket(false);

    /// <summary>把人对回票据：成功后卡片进入"已应答"态（上游 aria-busy），等结论事件收卡。</summary>
    private void AnswerApprovalTicket(bool approved)
    {
        if (_approvalAnswered || _pendingApprovalTicket is not { } id) return;
        if (_answers?.Answer(id, approved) is not true) return;
        _approvalAnswered = true;
        ApprovalAllowButton.IsEnabled = false;
        ApprovalRejectButton.IsEnabled = false;
    }

    /// <summary>
    /// 键盘快捷键：Enter＝允许一次，Esc＝拒绝（上游 fixed shortcuts
    /// <c>approval.allow</c>／<c>approval.reject</c> 的键位；不带修饰键、被路由事件处理过的不再接）。
    /// </summary>
    private void OnApprovalKey(object? sender, KeyEventArgs args)
    {
        if (!ApprovalPanel.IsVisible || args.Handled) return;
        if (args.Key is not (Key.Enter or Key.Escape)) return;
        if (args.KeyModifiers != KeyModifiers.None) return;
        args.Handled = true;
        AnswerApprovalTicket(args.Key == Key.Enter);
    }

    /// <summary>把一份启动状态渲染到界面上。</summary>
    /// <param name="status">核心的启动状态。</param>
    /// <remarks>
    /// <b>两支分开写，不用"字段非空则显示"。</b> 失败那一支必须**同时**把成功那两行藏起来——
    /// 否则一个失败的启动会顶着"工作区: (空)"的残影，看起来像启动成功但路径是空的。
    /// </remarks>
    public void Apply(DesktopStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);

        WorkspaceText.Text = status.HasError ? string.Empty : $"工作区：{status.Workspace}";
        ToolsText.Text = status.HasError
            ? string.Empty
            : $"工具（{status.Tools.Count}）：{string.Join(" · ", status.Tools)}";

        WorkspaceText.IsVisible = !status.HasError;
        ToolsText.IsVisible = !status.HasError;

        ErrorText.Text = status.Error ?? string.Empty;
        ErrorText.IsVisible = status.HasError;
        Headline.Text = status.HasError ? "dsh desktop — 核心没装起来" : "dsh desktop";

        // 启动失败时连输入框一起藏：一个显示着错误却还能发消息的界面，
        // 只会让用户对着一个永远不会回应的按钮反复点。
        var canSend = !status.HasError && _current is not null;
        _composerVisible = canSend;
        Input.IsVisible = canSend;
        SendButton.IsVisible = canSend;
        Timeline.IsVisible = !status.HasError;
        SendError.IsVisible = false;
    }

    /// <summary>把一支事件列表画成时间线（整表重建，供无会话的视图判据使用）。</summary>
    /// <param name="events">按到达序的事件。</param>
    /// <remarks>
    /// 正常运行时窗口不调这个方法：订阅者直接走 <see cref="ApplyMutations"/> 增量更新。
    /// 整表重建只留给"喂一支列表、读回几行"的判据，以及切会话时清空后的首次快照边界。
    /// </remarks>
    public void RenderEvents(IReadOnlyList<DesktopTurnEvent> events)
    {
        ArgumentNullException.ThrowIfNull(events);
        _timeline.Reset();
        _streamSessions.Clear();
        _visualRows.Clear();
        Timeline.Children.Clear();

        foreach (var evt in events)
        {
            ObserveApproval(evt);
            ApplyMutations(_timeline.Apply(evt));
        }
    }

    /// <summary>把投影器给出的增量落到视图：Append 加行，UpdateText 只改同一时间线行。</summary>
    /// <param name="mutations">按到达序的变更。</param>
    /// <remarks>
    /// 时间线行下标始终来自投影器；模型文本再拆成的多个视觉行只是这一行的子控件，
    /// 更新时按原来的下标整组替换，不让一块 Markdown 把别的事件行挤走。
    /// </remarks>
    private void ApplyMutations(IReadOnlyList<DesktopTimelineMutation> mutations)
    {
        foreach (var mutation in mutations)
        {
            var session = mutation.Row.Kind == DesktopTimelineRowKind.Stream
                ? GetStreamSession(mutation.RowIndex)
                : null;
            var visuals = DesktopTimelineVisualProjection.Project(
                mutation.Row,
                mutation.RowIndex,
                tokenizer: _tokenizer,
                streamingSession: session);
            if (mutation.Kind == DesktopTimelineMutationKind.Append)
            {
                AddVisualRows(visuals);
            }
            else
            {
                ReplaceVisualRows(mutation.RowIndex, visuals);
            }
        }
    }

    /// <summary>同一模型行的代码块共用一份流式会话，增量只 tokenize 新段。</summary>
    private StreamingHighlightSession GetStreamSession(int rowIndex)
    {
        if (_streamSessions.TryGetValue(rowIndex, out var session)) return session;
        session = new StreamingHighlightSession(new CodeHighlightTokenizerAdapter(_tokenizer));
        _streamSessions[rowIndex] = session;
        return session;
    }

    private void AddVisualRows(IReadOnlyList<DesktopVisualRow> visuals)
    {
        var controls = new List<Control>();
        for (var index = 0; index < visuals.Count; index += 1)
        {
            foreach (var control in CreateVisualControls(visuals[index], index, visuals.Count))
            {
                Timeline.Children.Add(control);
                controls.Add(control);
            }
        }

        _visualRows.Add(controls);
    }

    private void ReplaceVisualRows(int timelineIndex, IReadOnlyList<DesktopVisualRow> visuals)
    {
        var previous = _visualRows[timelineIndex];
        var previousText = previous.OfType<TextBlock>().FirstOrDefault();
        var expectedControls = visuals.Count == 1 ? ControlCount(visuals[0]) : 1;

        // 带工具栏的代码块走原地更新，保住 wrap 与复制反馈的控件身份。
        if (TryUpdateToolbarRow(previous, visuals)) return;

        // 单段纯文本仍走原地改 Text：其它形态按原来的下标整组替换。
        if (visuals.Count == 1 && visuals[0].Toolbar is null
            && previousText is not null && previous.Count == expectedControls
            && previousText.Name == VisualName(visuals[0], 0, 1))
        {
            ApplyVisualText(previousText, visuals[0]);
            if (visuals[0].CopyText is { } payload
                && previous.OfType<Button>().FirstOrDefault(button => button.Tag is CopyButtonState)?.Tag is CopyButtonState state)
            {
                state.Text = payload;
            }
            return;
        }

        var insertAt = Timeline.Children.IndexOf(previous[0]);
        if (insertAt < 0) insertAt = Timeline.Children.Count;
        foreach (var control in previous) Timeline.Children.Remove(control);

        var fresh = new List<Control>();
        for (var index = 0; index < visuals.Count; index += 1)
        {
            foreach (var control in CreateVisualControls(visuals[index], index, visuals.Count))
            {
                Timeline.Children.Insert(insertAt + fresh.Count, control);
                fresh.Add(control);
            }
        }

        _visualRows[timelineIndex] = fresh;
    }

    /// <summary>
    /// 单个带工具栏的代码块增长时只改内容：语言标签、复制负载随投影更新，
    /// wrap 状态与按钮上的复制反馈留在原控件里，不让流式增量把交互状态冲掉。
    /// </summary>
    private static bool TryUpdateToolbarRow(
        IReadOnlyList<Control> previous,
        IReadOnlyList<DesktopVisualRow> visuals)
    {
        if (visuals.Count != 1 || visuals[0].Toolbar is not { } toolbar) return false;
        if (previous.Count != ControlCount(visuals[0])) return false;

        var block = previous.OfType<TextBlock>().FirstOrDefault();
        var label = previous.OfType<Label>().FirstOrDefault();
        if (block is null || label is null) return false;

        label.Content = toolbar.Language;
        label.Tag = toolbar.DataBanner;

        var wrapState = previous.OfType<Button>()
            .Select(button => button.Tag)
            .OfType<CodeWrapButtonState>()
            .FirstOrDefault();
        block.TextWrapping = wrapState is { } state
            ? state.Wrapped ? TextWrapping.Wrap : TextWrapping.NoWrap
            : toolbar.WrapPressed ? TextWrapping.Wrap : TextWrapping.NoWrap;

        if (previous.OfType<Button>()
            .Select(button => button.Tag)
            .OfType<CopyButtonState>()
            .FirstOrDefault() is { } copyState
            && visuals[0].CopyText is { } payload)
        {
            copyState.Text = payload;
        }

        ApplyVisualText(block, visuals[0]);
        return true;
    }

    private IReadOnlyList<Control> CreateVisualControls(
        DesktopVisualRow visual,
        int subIndex,
        int count)
    {
        var block = CreateVisualBlock(visual, subIndex, count);
        var controls = new List<Control> { block };
        if (visual.Toolbar is { } toolbar)
        {
            block.TextWrapping = toolbar.WrapPressed ? TextWrapping.Wrap : TextWrapping.NoWrap;
            controls.Insert(0, new Label
            {
                Name = ToolbarName(visual, subIndex, count, "toolbar-language"),
                Content = toolbar.Language,
                Tag = toolbar.DataBanner,
            });
            if (toolbar.WrapButtonVisible)
            {
                var wrap = new Button
                {
                    Name = ToolbarName(visual, subIndex, count, "toolbar-wrap"),
                    Content = toolbar.WrapTooltip,
                    Tag = new CodeWrapButtonState(toolbar, block),
                };
                wrap.Click += OnWrapClick;
                controls.Add(wrap);
            }
            if (toolbar.CopyButtonVisible && visual.CopyText is { } toolbarPayload)
            {
                var copy = new Button
                {
                    Name = ToolbarName(visual, subIndex, count, "toolbar-copy"),
                    Content = toolbar.ClipboardTooltip,
                    Tag = new CopyButtonState(toolbarPayload, new CardCopyFeedback(), toolbar.CopyLabel, toolbar.CopiedLabel),
                };
                copy.Click += OnCopyClick;
                controls.Add(copy);
            }
            return controls;
        }
        if (visual.CopyText is { Length: > 0 } text)
        {
            var button = new Button
            {
                Name = CopyName(visual, subIndex, count),
                Content = "复制",
                Tag = new CopyButtonState(text, new CardCopyFeedback()),
            };
            button.Click += OnCopyClick;
            controls.Add(button);
        }
        return controls;
    }

    private static void OnWrapClick(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button button || button.Tag is not CodeWrapButtonState state) return;
        state.Wrapped = !state.Wrapped;
        state.Code.TextWrapping = state.Wrapped ? TextWrapping.Wrap : TextWrapping.NoWrap;
        button.Content = CodeToolbarRules.WrapTooltip(state.Wrapped, state.View.WrapLabel, state.View.UnwrapLabel);
    }

    private async void OnCopyClick(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button button || button.Tag is not CopyButtonState state) return;
        if (state.Feedback.Copied || state.Feedback.InFlight) return;
        state.Feedback.Copy(state.Text);

        var accepted = await _clipboard.WriteTextAsync(state.Text);
        if (Dispatcher.UIThread.CheckAccess()) FinishCopy(button, state, accepted);
        else Dispatcher.UIThread.Post(() => FinishCopy(button, state, accepted));
    }

    private static void FinishCopy(Button button, CopyButtonState state, bool accepted)
    {
        state.Feedback.Resolve(accepted);
        if (!state.Feedback.Copied) return;
        button.Content = state.CopiedLabel;
        _ = Task.Delay(CardCopyFeedback.FeedbackMs).ContinueWith(
            task => Dispatcher.UIThread.Post(() =>
            {
                state.Feedback.Advance(CardCopyFeedback.FeedbackMs);
                if (!state.Feedback.Copied) button.Content = state.CopyLabel;
            }));
    }

    private static TextBlock CreateVisualBlock(DesktopVisualRow visual, int subIndex, int count)
    {
        var block = new TextBlock
        {
            Name = VisualName(visual, subIndex, count),
            TextWrapping = TextWrapping.Wrap,
        };

        switch (visual.Kind)
        {
            case DesktopVisualRowKind.Heading:
                block.FontWeight = FontWeight.Bold;
                block.FontSize = 16;
                break;
            case DesktopVisualRowKind.Code:
                block.FontFamily = new FontFamily("Consolas, Monaco, monospace");
                break;
            case DesktopVisualRowKind.Quote:
                block.FontStyle = FontStyle.Italic;
                break;
            case DesktopVisualRowKind.Failed:
            case DesktopVisualRowKind.Canceled:
                block.Foreground = Brushes.OrangeRed;
                break;
        }

        ApplyVisualText(block, visual);
        return block;
    }

    private static void ApplyMarkdownInlineStyle(Run run, MarkdownInlineRunStyle style)
    {
        if ((style & MarkdownInlineRunStyle.Bold) != 0) run.FontWeight = FontWeight.Bold;
        if ((style & MarkdownInlineRunStyle.Italic) != 0) run.FontStyle = FontStyle.Italic;
        if ((style & MarkdownInlineRunStyle.Monospace) != 0)
            run.FontFamily = new FontFamily("Consolas, Monaco, monospace");
        if ((style & MarkdownInlineRunStyle.Strikethrough) != 0)
            run.TextDecorations = TextDecorations.Strikethrough;
        else if ((style & MarkdownInlineRunStyle.Link) != 0)
            run.TextDecorations = TextDecorations.Underline;
    }

    private static InlineCollection BeginInline(TextBlock block)
    {
        block.Text = string.Empty;
        block.Inlines?.Clear();
        return block.Inlines ??= new InlineCollection();
    }

    private static void SetPlainText(TextBlock block, string text)
    {
        block.Inlines?.Clear();
        block.Text = text;
    }

    /// <summary>Markdown 标题/段落按行内样式 run 落盘；终端按 SGR run，代码块按灰色行号 Run + 正文 Run；其它仍是单个文本。</summary>
    private static void ApplyVisualText(TextBlock block, DesktopVisualRow visual)
    {
        if (visual.InlineRuns is { Count: > 0 } inlineRuns)
        {
            var inlines = BeginInline(block);
            foreach (var inline in inlineRuns)
            {
                var run = new Run { Text = inline.Text };
                ApplyMarkdownInlineStyle(run, inline.Style);
                inlines.Add(run);
            }
            return;
        }

        if (visual.ReadBlock is { } read && visual.ReadLines is { Count: > 0 } readLines)
        {
            var inlines = BeginInline(block);
            if (read.StatusVisible && read.StatusText is { } status)
            {
                inlines.Add(new Run { Text = status + "\n", Foreground = Brushes.Gray });
            }
            for (var index = 0; index < readLines.Count; index += 1)
            {
                var line = readLines[index];
                var gutter = line.Number
                    .ToString(CultureInfo.InvariantCulture)
                    .PadLeft(read.GutterDigits) + "  ";
                inlines.Add(new Run { Text = gutter, Foreground = Brushes.Gray });
                inlines.Add(new Run { Text = line.Text });
                if (index + 1 < readLines.Count) inlines.Add(new Run { Text = "\n" });
            }
            return;
        }

        if (visual.AnsiSpans is { } spans)
        {
            var inlines = BeginInline(block);
            foreach (var span in spans)
            {
                var run = new Run { Text = span.Text };
                ApplyAnsiStyle(run, span.Style);
                inlines.Add(run);
            }
            return;
        }

        var projection = visual.CodeBlock;
        if (projection?.SourceLines is not { Count: > 0 } lines)
        {
            SetPlainText(block, visual.Text);
            return;
        }

        var width = int.Parse(projection.GutterVarValue![..^2], CultureInfo.InvariantCulture);
        var codeInlines = BeginInline(block);
        for (var index = 0; index < lines.Count; index += 1)
        {
            var number = (index + 1).ToString(CultureInfo.InvariantCulture).PadLeft(width);
            var gutter = number + "  ";
            codeInlines.Add(new Run { Text = gutter, Foreground = Brushes.Gray });
            if (visual.HighlightLines is { Count: > 0 } highlights && index < highlights.Count)
            {
                foreach (var span in highlights[index])
                {
                    var run = new Run { Text = span.Text };
                    ApplyHighlightStyle(run, span);
                    codeInlines.Add(run);
                }
            }
            else
            {
                codeInlines.Add(new Run { Text = lines[index] });
            }
            if (index + 1 < lines.Count) codeInlines.Add(new Run { Text = "\n" });
        }
    }

    /// <summary>把高亮 span 的主题变量与 fontStyle 落到 Run；不做 CSS/DOM 等价。</summary>
    private static void ApplyHighlightStyle(Run run, HighlightSpan span)
    {
        if (span.Color.Length > 0) run.Foreground = HighlightBrush(span.Color);
        if (span.FontStyle == "italic") run.FontStyle = FontStyle.Italic;
        if (span.FontWeight == "bold") run.FontWeight = FontWeight.Bold;
        if (span.TextDecoration == "underline") run.TextDecorations = TextDecorations.Underline;
        else if (span.TextDecoration == "line-through") run.TextDecorations = TextDecorations.Strikethrough;
    }

    private static IBrush HighlightBrush(string value) => value switch
    {
        "var(--shiki-token-constant)" => new SolidColorBrush(Color.FromRgb(0x1c, 0x7e, 0xd6)),
        "var(--shiki-token-string)" => new SolidColorBrush(Color.FromRgb(0x2f, 0x9e, 0x44)),
        "var(--shiki-token-comment)" => new SolidColorBrush(Color.FromRgb(0x86, 0x8e, 0x96)),
        "var(--shiki-token-keyword)" => new SolidColorBrush(Color.FromRgb(0xd6, 0x33, 0x6c)),
        "var(--shiki-token-parameter)" => new SolidColorBrush(Color.FromRgb(0xe8, 0x59, 0x0c)),
        "var(--shiki-token-function)" => new SolidColorBrush(Color.FromRgb(0x67, 0x41, 0xd9)),
        "var(--shiki-token-string-expression)" => new SolidColorBrush(Color.FromRgb(0x2b, 0x8a, 0x3e)),
        "var(--shiki-token-punctuation)" => new SolidColorBrush(Color.FromRgb(0x49, 0x50, 0x57)),
        "var(--shiki-token-link)" => new SolidColorBrush(Color.FromRgb(0x19, 0x71, 0xc2)),
        _ => Brushes.Black,
    };

    /// <summary>把规则层解析出的颜色与字重落到 Run；不实现 CSS 装饰与闪烁。</summary>
    private static void ApplyAnsiStyle(Run run, AnsiStyle? style)
    {
        if (style is null) return;
        if (style.Color is { Length: > 0 } color) run.Foreground = AnsiBrush(color);
        if (style.BackgroundColor is { Length: > 0 } background) run.Background = AnsiBrush(background);
        if (style.FontWeight == 700) run.FontWeight = FontWeight.Bold;
        if (style.FontStyle == "italic") run.FontStyle = FontStyle.Italic;
    }

    private static IBrush AnsiBrush(string value)
    {
        if (value.StartsWith("rgb(", StringComparison.Ordinal) && value.EndsWith(')'))
        {
            var parts = value[4..^1].Split(',', StringSplitOptions.TrimEntries);
            if (parts.Length == 3
                && byte.TryParse(parts[0], out var red)
                && byte.TryParse(parts[1], out var green)
                && byte.TryParse(parts[2], out var blue))
            {
                return new SolidColorBrush(Color.FromRgb(red, green, blue));
            }
        }

        return value switch
        {
            "var(--dsw-alias-label-primary)" => new SolidColorBrush(Color.FromRgb(26, 26, 26)),
            "var(--dsw-alias-label-tertiary)" => new SolidColorBrush(Color.FromRgb(102, 102, 102)),
            "var(--dsw-alias-state-error-primary)" => new SolidColorBrush(Color.FromRgb(232, 17, 35)),
            "var(--dsw-alias-state-error-secondary)" => new SolidColorBrush(Color.FromRgb(255, 85, 85)),
            "var(--dsw-alias-state-success-primary)" => new SolidColorBrush(Color.FromRgb(16, 137, 62)),
            "var(--dsw-alias-state-success-secondary)" => new SolidColorBrush(Color.FromRgb(0, 255, 0)),
            "var(--dsw-alias-state-warn-primary)" => new SolidColorBrush(Color.FromRgb(191, 136, 0)),
            "var(--dsw-alias-state-warn-secondary)" => new SolidColorBrush(Color.FromRgb(255, 255, 85)),
            "var(--dsw-alias-state-business-primary)" => new SolidColorBrush(Color.FromRgb(0, 120, 212)),
            "var(--dsw-static-blue-400)" => new SolidColorBrush(Color.FromRgb(79, 142, 247)),
            "var(--dsw-static-blue-500)" => new SolidColorBrush(Color.FromRgb(85, 255, 255)),
            "var(--dsw-static-blue-600)" => new SolidColorBrush(Color.FromRgb(0, 187, 187)),
            _ => Brushes.Black,
        };
    }

    private static string VisualName(DesktopVisualRow visual, int subIndex, int count) =>
        count == 1
            ? $"event-{visual.TimelineIndex}-{visual.StyleToken}"
            : $"event-{visual.TimelineIndex}-{visual.StyleToken}-{subIndex}";

    private static string CopyName(DesktopVisualRow visual, int subIndex, int count) =>
        count == 1
            ? $"event-{visual.TimelineIndex}-{visual.StyleToken}-copy"
            : $"event-{visual.TimelineIndex}-{visual.StyleToken}-{subIndex}-copy";

    private static string ToolbarName(DesktopVisualRow visual, int subIndex, int count, string part) =>
        count == 1
            ? $"event-{visual.TimelineIndex}-{visual.StyleToken}-{part}"
            : $"event-{visual.TimelineIndex}-{visual.StyleToken}-{subIndex}-{part}";

    private static int ControlCount(DesktopVisualRow visual)
    {
        if (visual.Toolbar is { } toolbar)
        {
            return 2 + (toolbar.WrapButtonVisible ? 1 : 0) + (toolbar.CopyButtonVisible ? 1 : 0);
        }

        return visual.CopyText is { Length: > 0 } ? 2 : 1;
    }

    private sealed class CopyButtonState(
        string text,
        CardCopyFeedback feedback,
        string copyLabel = "复制",
        string copiedLabel = "已复制")
    {
        public string Text { get; set; } = text;
        public CardCopyFeedback Feedback { get; } = feedback;
        public string CopyLabel { get; } = copyLabel;
        public string CopiedLabel { get; } = copiedLabel;
    }

    private sealed class CodeWrapButtonState(CodeToolbarView view, TextBlock code)
    {
        public CodeToolbarView View { get; } = view;
        public TextBlock Code { get; } = code;
        public bool Wrapped { get; set; } = view.WrapPressed;
    }

    private async void OnSend(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
    {
        if (_current is null || string.IsNullOrWhiteSpace(Input.Text))
        {
            return;
        }

        var text = Input.Text;
        Input.Text = string.Empty;
        SendError.IsVisible = false;

        try
        {
            // 时间线由事件流订阅增量更新；回合结束不再整表重画。
            await _current.SendAsync(text);
        }
        catch (Exception error)
        {
            // `async void` 的异常不会有人接住：不在这里吞掉，进程会直接崩。
            SendError.Text = $"{error.GetType().Name}: {error.Message}";
            SendError.IsVisible = true;
        }
    }

    /// <inheritdoc />
    protected override void OnClosed(EventArgs e)
    {
        _sessionSubscription?.Dispose();
        _sessionSubscription = null;
        base.OnClosed(e);
    }
}
