// windows/AlienHarnessADE/MainWindow.cs -- Native Windows WPF 3-column AGUL ADE shell (C# 5).
// Supports true concurrent multi-session isolation (SessionRpcPool), rich expandable Tool Call Cards
// with human-readable descriptions, Tool-First toggle, AlienTouch generated WPF view, and Repo Maintainer.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AlienHarnessADE.Generated;

namespace AlienHarnessADE
{
  public sealed class MainWindow : Window
  {
    private static readonly SolidColorBrush BgCanvas = MkBrush(0x16, 0x17, 0x1A);
    private static readonly SolidColorBrush BgSidebar = MkBrush(0x1E, 0x20, 0x26);
    private static readonly SolidColorBrush BgCard = MkBrush(0x25, 0x28, 0x30);
    private static readonly SolidColorBrush BgToolCard = MkBrush(0x1B, 0x1E, 0x26);
    private static readonly SolidColorBrush BgInput = MkBrush(0x1B, 0x1D, 0x22);
    private static readonly SolidColorBrush BgUserBubble = MkBrush(0x2B, 0x32, 0x42);
    private static readonly SolidColorBrush BgAccent = MkBrush(0x0A, 0x84, 0xFF);
    private static readonly SolidColorBrush BgGreen = MkBrush(0x1F, 0x8B, 0x4C);
    private static readonly SolidColorBrush BgAmber = MkBrush(0xB4, 0x69, 0x0E);
    private static readonly SolidColorBrush BgPurple = MkBrush(0x6D, 0x4A, 0xFF);
    private static readonly SolidColorBrush BgRed = MkBrush(0xC0, 0x39, 0x2B);
    private static readonly SolidColorBrush FgPrimary = MkBrush(0xF3, 0xF5, 0xF8);
    private static readonly SolidColorBrush FgMuted = MkBrush(0x9A, 0xA4, 0xB2);
    private static readonly SolidColorBrush BorderBrushSubtle = MkBrush(0x32, 0x36, 0x42);

    private readonly string _workspace;
    private readonly string _harnessPath;
    private readonly AgulDesktopKernel _kernel;
    private readonly SessionRpcPool _pool;
    private readonly SessionStore _sessions;
    private readonly ModelCatalogStore _catalog;
    private readonly AutomationStore _automation;
    private readonly RepoMaintainerStore _maintainer;
    private readonly DynamicUiStore _dynamicUi;
    private readonly Dictionary<string, DynamicUiSurface> _inlineSurfaces;
    private readonly AlienHarnessADETouchStore _touchStore;
    private readonly bool _autoConnect;

    private bool _showLeft = true;
    private bool _showRight = true;
    private int _leftWidthPref = 276;
    private int _rightWidthPref = 356;
    private string _leftTab = "Sessions";
    private string _rightTab = "Canvas";
    private string _activeMode = "act";
    private string _sessionFilter = "All";
    private bool _showPalette;

    private ColumnDefinition _colLeft;
    private ColumnDefinition _colDivL;
    private ColumnDefinition _colCenter;
    private ColumnDefinition _colDivR;
    private ColumnDefinition _colRight;

    private Border _leftPane;
    private Border _rightPane;
    private StackPanel _leftContent;
    private StackPanel _rightContent;
    private StackPanel _chatStack;
    private ScrollViewer _chatScroll;
    private Border _approvalBanner;
    private TextBox _promptBox;
    private TextBlock _statusBadge;
    private TextBlock _layoutBadge;
    private TextBlock _usageBadge;
    private Button _modelBtn;
    private Button _modeBtn;
    private Button _toolFirstBtn;
    private WrapPanel _leftTabsBar;
    private WrapPanel _rightTabsBar;
    private Border _paletteOverlay;
    private TextBox _paletteSearch;
    private StackPanel _paletteList;
    private DispatcherTimer _schedTimer;

    public AgulLayoutResult LastLayout { get; private set; }

    public HarnessRpcClient ActiveClient
    {
      get
      {
        ADESessionItem cur = _sessions.Current;
        if (cur == null) cur = _sessions.CreateNewSession("Main Workspace Thread", _workspace, _catalog.Active.Label, "", "current-thread");
        _sessions.EnsureMessagesLoaded(cur, _kernel, 80);
        return _pool.GetOrCreate(cur, _catalog.Active, _activeMode, _autoConnect);
      }
    }

    public MainWindow(
      string workspace, string harnessPath, AgulDesktopKernel kernel,
      SessionRpcPool pool, SessionStore sessions, ModelCatalogStore catalog,
      AutomationStore automation, RepoMaintainerStore maintainer, bool demoChat, bool autoConnect)
    {
      _workspace = workspace;
      _harnessPath = harnessPath;
      _kernel = kernel;
      _pool = pool;
      _sessions = sessions;
      _catalog = catalog;
      _automation = automation;
      _maintainer = maintainer;
      _dynamicUi = new DynamicUiStore(workspace, kernel, delegate(Action a)
      {
        Dispatcher.BeginInvoke(a);
      });
      _inlineSurfaces = new Dictionary<string, DynamicUiSurface>(StringComparer.Ordinal);
      _touchStore = new AlienHarnessADETouchStore();
      _autoConnect = autoConnect;
      if (!string.IsNullOrEmpty(_catalog.DefaultMode)) _activeMode = _catalog.DefaultMode;

      Title = AgulSurfaceCatalog.AppTitle + " (Windows AGUL | Multi-Session | " + AgulSurfaceCatalog.AppTarget + ")";
      Width = 1400;
      Height = 860;
      MinWidth = 980;
      MinHeight = 640;
      Background = BgCanvas;
      Foreground = FgPrimary;
      FontFamily = new FontFamily("Segoe UI");

      WireStores();
      BuildChrome();
      if (demoChat)
      {
        SeedDemoConversation();
      }
      else
      {
        _sessions.ImportExternalSessions(_workspace, 25);
        HarnessRpcClient initClient = ActiveClient;
        if (initClient != null && initClient.Messages.Count > 0)
        {
          _sessions.SyncMessagesForSession(initClient.ClientKey, initClient.Messages);
        }
      }
      ApplyAgulLayout(1400);
      RefreshAll();

      SizeChanged += delegate { ApplyAgulLayout((int)ActualWidth); };
      PreviewKeyDown += HandleKeyDown;
      Closed += delegate
      {
        if (_schedTimer != null) _schedTimer.Stop();
        _dynamicUi.Dispose();
        _pool.Dispose();
        _kernel.Dispose();
      };

      _schedTimer = new DispatcherTimer();
      _schedTimer.Interval = TimeSpan.FromSeconds(30);
      _schedTimer.Tick += delegate { _automation.CheckDueAndRun(SessionStore.NowEpoch()); };
      _schedTimer.Start();
    }

    private void WireStores()
    {
      _pool.AnyClientChanged += delegate(string sid)
      {
        HarnessRpcClient c = _pool.TryGet(sid);
        if (c != null) _sessions.SyncMessagesForSession(sid, c.Messages);
        if (c != null && !c.Busy) _dynamicUi.ReloadWorkspaceDir();
        RefreshLeftPane();
        RefreshTopBadges();
        if (sid == _sessions.SelectedSessionId)
        {
          RefreshChat();
          if (_rightTab == "RPC" || _rightTab == "Tools" || _rightTab == "Canvas") RefreshRightPane();
        }
      };
      _dynamicUi.Changed += delegate
      {
        RefreshTopBadges();
        if (_rightTab == "Canvas") RefreshRightPane();
      };
      _sessions.Changed += delegate { RefreshLeftPane(); RefreshTopBadges(); };
      _automation.Changed += delegate { RefreshLeftPane(); };
      _automation.GetCurrentSessionId = delegate
      {
        ADESessionItem cur = _sessions.Current;
        return cur != null ? cur.Id : "";
      };
      _automation.OnTriggerTask = delegate(ADEScheduleTask task, AgulSessionPlan plan)
      {
        ADESessionItem targetSess = _sessions.Current;
        if (plan.Mode == "fork-from-thread")
        {
          targetSess = _sessions.ForkSession(plan.ParentId, plan.SessionId, "[Sched] " + task.Title);
        }
        else if (plan.Mode == "new-session")
        {
          targetSess = _sessions.CreateNewSession("[Sched] " + task.Title, _workspace, _catalog.Active.Label, "", "new-session");
        }
        HarnessRpcClient c = _pool.GetOrCreate(targetSess, _catalog.Active, _activeMode, _autoConnect);
        c.SendScheduledPrompt(plan, task.Title, task.Prompt);
        RefreshAll();
      };
    }

    private void SeedDemoConversation()
    {
      HarnessRpcClient c = ActiveClient;
      ADEChatMsg u = new ADEChatMsg("user", "Inspect src/plugins and verify the Repo Maintainer & dev_gate modules.");
      ADEChatMsg a = new ADEChatMsg("assistant",
        "I inspected `src/plugins/` using workspace tools. All 15 Pure-Alien leaf plugins (including `dynamic_ui.aln`, `repo_maintainer.aln`, and `dev_gate.aln`) are verified under `--strict-types --caps none`.\n\n" +
        "```agul-ui\n" +
        "{\"version\":1,\"id\":\"quick-vitals-card\",\"title\":\"Quick Vitals & Action Card\",\"subtitle\":\"Inline AGUL Dynamic UI inside chat\",\"slot\":\"inline\",\"components\":[{\"kind\":\"kpi_row\",\"items\":[{\"label\":\"Vitals\",\"value\":\"10.00/10\",\"delta\":\"PASS\",\"tone\":\"success\"},{\"label\":\"Plugins\",\"value\":\"15/15\",\"delta\":\"PIT>=90%\",\"tone\":\"info\"}]},{\"kind\":\"action_bar\",\"actions\":[{\"id\":\"verify_now\",\"label\":\"Run /verify\",\"actionKind\":\"slash_cmd\",\"slashCmd\":\"/verify\",\"style\":\"primary\"},{\"id\":\"audit_now\",\"label\":\"Send Audit Event\",\"actionKind\":\"emit_event\",\"style\":\"success\"}]}]}\n" +
        "```");
      _dynamicUi.LoadDemoSurface();
      a.Reasoning = "Preferring find + read tool calls over guessing from memory.";
      a.ModelLabel = _catalog.Active.Provider + "/" + _catalog.Active.Model;
      a.TurnCachePct = 88;
      ADEToolCallStep t1 = new ADEToolCallStep("tc-1", "find", "Find files matching `*.aln` in `src/plugins`", "{\"pattern\":\"*.aln\",\"path\":\"src/plugins\"}");
      t1.Status = "ok";
      t1.Output = "14 files matched (including repo_maintainer.aln, dev_gate.aln)";
      ADEToolCallStep t2 = new ADEToolCallStep("tc-2", "read", "Read file `ade-budgets.json`", "{\"path\":\"ade-budgets.json\"}");
      t2.Status = "ok";
      t2.Output = "{ \"desktop-cli\": { \"limit_mb\": 8 } }";
      a.ToolCalls.Add(t1);
      a.ToolCalls.Add(t2);
      c.Messages.Add(u);
      c.Messages.Add(a);
      _sessions.SyncMessagesForSession(c.ClientKey, c.Messages);
    }

    private void BuildChrome()
    {
      Grid shell = new Grid();
      shell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(48) });
      shell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
      shell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(28) });

      Border topBar = BuildTopBar();
      Grid.SetRow(topBar, 0);
      shell.Children.Add(topBar);

      Grid bodyGrid = new Grid();
      _colLeft = new ColumnDefinition { Width = new GridLength(_leftWidthPref) };
      _colDivL = new ColumnDefinition { Width = new GridLength(5) };
      _colCenter = new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) };
      _colDivR = new ColumnDefinition { Width = new GridLength(5) };
      _colRight = new ColumnDefinition { Width = new GridLength(_rightWidthPref) };
      bodyGrid.ColumnDefinitions.Add(_colLeft);
      bodyGrid.ColumnDefinitions.Add(_colDivL);
      bodyGrid.ColumnDefinitions.Add(_colCenter);
      bodyGrid.ColumnDefinitions.Add(_colDivR);
      bodyGrid.ColumnDefinitions.Add(_colRight);

      _leftPane = BuildLeftSidebar();
      Grid.SetColumn(_leftPane, 0);
      bodyGrid.Children.Add(_leftPane);

      Border divL = new Border { Background = BorderBrushSubtle, Width = 1, HorizontalAlignment = HorizontalAlignment.Center };
      Grid.SetColumn(divL, 1);
      bodyGrid.Children.Add(divL);

      Border centerPane = BuildCenterStage();
      Grid.SetColumn(centerPane, 2);
      bodyGrid.Children.Add(centerPane);

      Border divR = new Border { Background = BorderBrushSubtle, Width = 1, HorizontalAlignment = HorizontalAlignment.Center };
      Grid.SetColumn(divR, 3);
      bodyGrid.Children.Add(divR);

      _rightPane = BuildRightDock();
      Grid.SetColumn(_rightPane, 4);
      bodyGrid.Children.Add(_rightPane);

      Grid.SetRow(bodyGrid, 1);
      shell.Children.Add(bodyGrid);

      Border footer = BuildFooterBar();
      Grid.SetRow(footer, 2);
      shell.Children.Add(footer);

      _paletteOverlay = BuildPaletteOverlay();
      Grid.SetRowSpan(_paletteOverlay, 3);
      shell.Children.Add(_paletteOverlay);

      Content = shell;
    }

    private Border BuildTopBar()
    {
      DockPanel bar = new DockPanel { Margin = new Thickness(12, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };

      StackPanel leftGroup = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
      leftGroup.Children.Add(MkBtn("Left", BgCard, delegate { _showLeft = !_showLeft; ApplyAgulLayout((int)ActualWidth); }));
      leftGroup.Children.Add(new TextBlock
      {
        Text = "Alien Harness ADE",
        FontSize = 14,
        FontWeight = FontWeights.Bold,
        Foreground = FgPrimary,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(6, 0, 8, 0)
      });

      _statusBadge = new TextBlock { FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = FgPrimary, VerticalAlignment = VerticalAlignment.Center };
      leftGroup.Children.Add(new Border
      {
        Background = _kernel.IsPureAlienActive ? BgGreen : BgAmber,
        CornerRadius = new CornerRadius(10),
        Padding = new Thickness(8, 3, 8, 3),
        Margin = new Thickness(0, 0, 8, 0),
        Child = _statusBadge
      });

      _modelBtn = MkBtn(_catalog.Active.Label + " v", BgCard, delegate { ShowModelMenu(); });
      _modelBtn.Margin = new Thickness(0, 0, 6, 0);
      leftGroup.Children.Add(_modelBtn);

      _modeBtn = MkBtn("mode: " + _activeMode + " v", ModeBrush(_activeMode), delegate { ShowModeMenu(); });
      _modeBtn.Margin = new Thickness(0, 0, 6, 0);
      leftGroup.Children.Add(_modeBtn);

      _toolFirstBtn = MkBtn("Tool-First: ON", BgGreen, delegate
      {
        bool next = !_pool.PreferToolCalls;
        _pool.SetPreferToolCallsAll(next);
        _toolFirstBtn.Content = next ? "Tool-First: ON" : "Tool-First: OFF";
        _toolFirstBtn.Background = next ? BgGreen : BgCard;
        if (_rightTab == "Tools") RefreshRightPane();
      });
      _toolFirstBtn.Margin = new Thickness(0, 0, 6, 0);
      leftGroup.Children.Add(_toolFirstBtn);

      DockPanel.SetDock(leftGroup, Dock.Left);
      bar.Children.Add(leftGroup);

      StackPanel rightGroup = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
      rightGroup.Children.Add(MkBtn("Reconnect", BgAccent, delegate { ActiveClient.Connect(_harnessPath, null); RefreshTopBadges(); RefreshLeftPane(); }));
      rightGroup.Children.Add(MkBtn("AlienTouch", BgCard, delegate { _showRight = true; _rightTab = "AlienTouch"; ApplyAgulLayout((int)ActualWidth); RefreshRightPane(); }));
      rightGroup.Children.Add(MkBtn("Ctrl+K", BgCard, delegate { TogglePalette(); }));
      rightGroup.Children.Add(MkBtn("Right", BgCard, delegate { _showRight = !_showRight; ApplyAgulLayout((int)ActualWidth); }));
      DockPanel.SetDock(rightGroup, Dock.Right);
      bar.Children.Add(rightGroup);

      return new Border { Background = BgSidebar, BorderBrush = BorderBrushSubtle, BorderThickness = new Thickness(0, 0, 0, 1), Child = bar };
    }

    private Border BuildLeftSidebar()
    {
      Grid g = new Grid();
      g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
      g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

      _leftTabsBar = new WrapPanel { Margin = new Thickness(8, 8, 8, 6) };
      Grid.SetRow(_leftTabsBar, 0);
      g.Children.Add(_leftTabsBar);

      _leftContent = new StackPanel { Margin = new Thickness(8, 0, 8, 8) };
      ScrollViewer sv = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _leftContent };
      Grid.SetRow(sv, 1);
      g.Children.Add(sv);

      return new Border { Background = BgSidebar, Child = g };
    }

    private Border BuildCenterStage()
    {
      Grid g = new Grid();
      g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
      g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
      g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

      _chatStack = new StackPanel { Margin = new Thickness(16, 12, 16, 12) };
      _chatScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _chatStack };
      Grid.SetRow(_chatScroll, 0);
      g.Children.Add(_chatScroll);

      _approvalBanner = new Border
      {
        Visibility = Visibility.Collapsed,
        Background = BgAmber,
        CornerRadius = new CornerRadius(8),
        Margin = new Thickness(16, 4, 16, 4),
        Padding = new Thickness(10)
      };
      Grid.SetRow(_approvalBanner, 1);
      g.Children.Add(_approvalBanner);

      StackPanel composerWrap = new StackPanel { Margin = new Thickness(14, 8, 14, 12) };
      WrapPanel quickRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
      string[] slashes = new string[] { "/verify", "/goal", "/graph", "/branches", "/cost" };
      for (int i = 0; i < slashes.Length; i++)
      {
        string cmd = slashes[i];
        quickRow.Children.Add(MkBtn(cmd, BgCard, delegate { _promptBox.Text = cmd + " "; _promptBox.Focus(); _promptBox.CaretIndex = _promptBox.Text.Length; }));
      }
      composerWrap.Children.Add(quickRow);

      Grid inputRow = new Grid();
      inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
      inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

      _promptBox = new TextBox
      {
        Background = BgInput,
        Foreground = FgPrimary,
        CaretBrush = FgPrimary,
        BorderBrush = BorderBrushSubtle,
        BorderThickness = new Thickness(1),
        Padding = new Thickness(10, 8, 10, 8),
        FontSize = 13,
        AcceptsReturn = false
      };
      _promptBox.KeyDown += delegate(object s, KeyEventArgs e)
      {
        if (e.Key == Key.Enter) { SendCurrentPrompt(); e.Handled = true; }
      };
      Grid.SetColumn(_promptBox, 0);
      inputRow.Children.Add(_promptBox);

      Button sendBtn = MkBtn("Send", BgAccent, delegate { SendCurrentPrompt(); });
      sendBtn.Margin = new Thickness(8, 0, 0, 0);
      sendBtn.Padding = new Thickness(16, 8, 16, 8);
      Grid.SetColumn(sendBtn, 1);
      inputRow.Children.Add(sendBtn);

      composerWrap.Children.Add(inputRow);
      Border compCard = new Border { Background = BgSidebar, BorderBrush = BorderBrushSubtle, BorderThickness = new Thickness(0, 1, 0, 0), Child = composerWrap };
      Grid.SetRow(compCard, 2);
      g.Children.Add(compCard);

      return new Border { Background = BgCanvas, Child = g };
    }

    private Border BuildRightDock()
    {
      Grid g = new Grid();
      g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
      g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

      _rightTabsBar = new WrapPanel { Margin = new Thickness(8, 8, 8, 6) };
      Grid.SetRow(_rightTabsBar, 0);
      g.Children.Add(_rightTabsBar);

      _rightContent = new StackPanel { Margin = new Thickness(8, 0, 8, 8) };
      ScrollViewer sv = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _rightContent };
      Grid.SetRow(sv, 1);
      g.Children.Add(sv);

      return new Border { Background = BgSidebar, Child = g };
    }

    private Border BuildFooterBar()
    {
      DockPanel dp = new DockPanel { Margin = new Thickness(12, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
      _layoutBadge = new TextBlock { FontSize = 11, Foreground = FgMuted, VerticalAlignment = VerticalAlignment.Center };
      DockPanel.SetDock(_layoutBadge, Dock.Left);
      dp.Children.Add(_layoutBadge);

      _usageBadge = new TextBlock { FontSize = 11, Foreground = FgMuted, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
      DockPanel.SetDock(_usageBadge, Dock.Right);
      dp.Children.Add(_usageBadge);

      return new Border { Background = BgSidebar, BorderBrush = BorderBrushSubtle, BorderThickness = new Thickness(0, 1, 0, 0), Child = dp };
    }

    private Border BuildPaletteOverlay()
    {
      StackPanel box = new StackPanel { Width = 460, Background = BgSidebar };
      box.Children.Add(new TextBlock { Text = "Command Palette (AGUL Keybind: Ctrl+K)", FontWeight = FontWeights.Bold, Foreground = FgPrimary, Margin = new Thickness(12, 10, 12, 6) });
      _paletteSearch = new TextBox { Background = BgInput, Foreground = FgPrimary, CaretBrush = FgPrimary, BorderBrush = BorderBrushSubtle, Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(12, 0, 12, 8) };
      _paletteSearch.TextChanged += delegate { PopulatePalette(); };
      box.Children.Add(_paletteSearch);
      _paletteList = new StackPanel { Margin = new Thickness(12, 0, 12, 12) };
      box.Children.Add(_paletteList);

      Border card = new Border
      {
        Background = BgSidebar, BorderBrush = BgAccent, BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(10), HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 72, 0, 0), Child = box
      };
      return new Border { Background = new SolidColorBrush(Color.FromArgb(170, 8, 10, 14)), Visibility = Visibility.Collapsed, Child = card };
    }

    private void PopulatePalette()
    {
      _paletteList.Children.Clear();
      string q = (_paletteSearch.Text ?? "").Trim().ToLowerInvariant();
      string[][] items = new string[][] {
        new string[] { "New Isolated Session (Ctrl+N)", "new_session" },
        new string[] { "Fork Current Thread (New Session)", "fork_session" },
        new string[] { "Open Dynamic UI Canvas (LLM Surfaces)", "canvas_tab" },
        new string[] { "Reload Local IDE Session History", "reload_history" },
        new string[] { "Open Tools Inspector & Call Timeline", "tools_tab" },
        new string[] { "Run Repo Maintainer Dry-Run Self-Audit", "maint_audit" },
        new string[] { "Open AlienTouch Generated WPF Canvas", "touch_ui" },
        new string[] { "Toggle Left Sidebar (Ctrl+B)", "toggle_left" },
        new string[] { "Toggle Right Dock (Ctrl+J)", "toggle_right" },
        new string[] { "Reconnect Active Session RPC", "connect_rpc" }
      };
      for (int i = 0; i < items.Length; i++)
      {
        string label = items[i][0];
        string act = items[i][1];
        if (q.Length > 0 && label.ToLowerInvariant().IndexOf(q, StringComparison.Ordinal) < 0) continue;
        Button b = MkBtn(label, BgCard, delegate
        {
          TogglePalette();
          if (act == "new_session") StartNewSession();
          else if (act == "fork_session") ForkActiveSession();
          else if (act == "canvas_tab") { _showRight = true; _rightTab = "Canvas"; ApplyAgulLayout((int)ActualWidth); RefreshRightPane(); }
          else if (act == "reload_history") { _sessions.ImportExternalSessions(_workspace, 25); RefreshAll(); }
          else if (act == "tools_tab") { _showRight = true; _rightTab = "Tools"; ApplyAgulLayout((int)ActualWidth); RefreshRightPane(); }
          else if (act == "maint_audit") { _showRight = true; _rightTab = "Maintainer"; _maintainer.RunDryRunSelfAudit(); RefreshAll(); }
          else if (act == "touch_ui") { _showRight = true; _rightTab = "AlienTouch"; ApplyAgulLayout((int)ActualWidth); RefreshRightPane(); }
          else if (act == "toggle_left") { _showLeft = !_showLeft; ApplyAgulLayout((int)ActualWidth); }
          else if (act == "toggle_right") { _showRight = !_showRight; ApplyAgulLayout((int)ActualWidth); }
          else if (act == "connect_rpc") { ActiveClient.Connect(_harnessPath, null); RefreshAll(); }
        });
        b.HorizontalAlignment = HorizontalAlignment.Stretch;
        b.HorizontalContentAlignment = HorizontalAlignment.Left;
        b.Margin = new Thickness(0, 0, 0, 6);
        _paletteList.Children.Add(b);
      }
    }

    private void TogglePalette()
    {
      _showPalette = !_showPalette;
      _paletteOverlay.Visibility = _showPalette ? Visibility.Visible : Visibility.Collapsed;
      if (_showPalette) { _paletteSearch.Text = ""; PopulatePalette(); _paletteSearch.Focus(); }
    }

    private void HandleKeyDown(object sender, KeyEventArgs e)
    {
      bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
      bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;
      if (e.Key == Key.Escape && _showPalette) { TogglePalette(); e.Handled = true; return; }
      if (ctrl && e.Key == Key.K) { TogglePalette(); e.Handled = true; }
      else if (ctrl && e.Key == Key.B) { _showLeft = !_showLeft; ApplyAgulLayout((int)ActualWidth); e.Handled = true; }
      else if (ctrl && e.Key == Key.J) { _showRight = !_showRight; ApplyAgulLayout((int)ActualWidth); e.Handled = true; }
      else if (ctrl && e.Key == Key.N) { StartNewSession(); e.Handled = true; }
      else if (ctrl && shift && e.Key == Key.G) { _showRight = true; _rightTab = "Maintainer"; ApplyAgulLayout((int)ActualWidth); RefreshRightPane(); e.Handled = true; }
    }

    public void ApplyAgulLayout(int totalWidth)
    {
      int w = totalWidth > 100 ? totalWidth : 1400;
      AgulLayoutResult r = _kernel.SolveLayout(w, _leftWidthPref, _rightWidthPref, _showLeft, _showRight);
      LastLayout = r;
      _colLeft.Width = new GridLength(r.LeftWidth);
      _colDivL.Width = new GridLength(_showLeft ? 5 : 0);
      _colRight.Width = new GridLength(r.RightWidth);
      _colDivR.Width = new GridLength(_showRight ? 5 : 0);
      _leftPane.Visibility = _showLeft ? Visibility.Visible : Visibility.Collapsed;
      _rightPane.Visibility = _showRight ? Visibility.Visible : Visibility.Collapsed;
      RefreshTopBadges();
    }

    private void ShowModelMenu()
    {
      ContextMenu menu = new ContextMenu();
      for (int i = 0; i < _catalog.Presets.Count; i++)
      {
        ADEProviderPreset p = _catalog.Presets[i];
        MenuItem mi = new MenuItem { Header = p.Label };
        mi.Click += delegate
        {
          _catalog.Active = p;
          HarnessRpcClient c = ActiveClient;
          c.Provider = p.Provider; c.ModelId = p.Model; c.ApiBase = p.ApiBase;
          c.ApiDialect = p.ApiDialect; c.ApiKeyEnv = p.ApiKeyEnv;
          _modelBtn.Content = p.Label + " v";
          if (_autoConnect) c.Connect(_harnessPath, null);
          RefreshTopBadges();
        };
        menu.Items.Add(mi);
      }
      menu.PlacementTarget = _modelBtn;
      menu.IsOpen = true;
    }

    private void ShowModeMenu()
    {
      ContextMenu menu = new ContextMenu();
      string[] modes = new string[] { "act", "plan", "architect", "review" };
      for (int i = 0; i < modes.Length; i++)
      {
        string m = modes[i];
        MenuItem mi = new MenuItem { Header = m };
        mi.Click += delegate
        {
          _activeMode = m;
          HarnessRpcClient c = ActiveClient;
          c.ActiveMode = m;
          _modeBtn.Content = "mode: " + m + " v";
          _modeBtn.Background = ModeBrush(m);
          if (_autoConnect) c.Connect(_harnessPath, null);
          RefreshTopBadges();
        };
        menu.Items.Add(mi);
      }
      menu.PlacementTarget = _modeBtn;
      menu.IsOpen = true;
    }

    private void OpenSessionById(string sessionId)
    {
      _sessions.SelectSession(sessionId);
      ADESessionItem picked = _sessions.Current;
      if (picked != null)
      {
        _sessions.EnsureMessagesLoaded(picked, _kernel, 80);
        HarnessRpcClient cl = _pool.GetOrCreate(picked, _catalog.Active, _activeMode, _autoConnect);
        if (picked.Messages.Count > 0 && cl.Messages.Count == 0)
        {
          cl.LoadPriorMessages(picked.Messages);
        }
      }
      RefreshAll();
    }

    private static Brush ModeBrush(string mode)
    {
      if (mode == "act") return BgAccent;
      if (mode == "architect") return BgAmber;
      return BgCard;
    }

    private static Brush SourceBrush(string source)
    {
      if (source == "ade") return BgAccent;
      if (source == "antigravity") return BgPurple;
      if (source == "codex") return BgGreen;
      return BgAmber;
    }

    private void SendCurrentPrompt()
    {
      string txt = _promptBox.Text;
      if (string.IsNullOrWhiteSpace(txt)) return;
      _promptBox.Text = "";
      ActiveClient.SendPrompt(txt);
    }

    private void StartNewSession()
    {
      ADESessionItem s = _sessions.CreateNewSession("Session " + (_sessions.Sessions.Count + 1), _workspace, _catalog.Active.Label, "", "new-session");
      _pool.GetOrCreate(s, _catalog.Active, _activeMode, _autoConnect);
      RefreshAll();
    }

    private void ForkActiveSession()
    {
      ADESessionItem cur = _sessions.Current;
      ADESessionItem forked = _sessions.ForkSession(cur != null ? cur.Id : "", null, null);
      _pool.GetOrCreate(forked, _catalog.Active, _activeMode, _autoConnect);
      RefreshAll();
    }

    private void RefreshAll()
    {
      RefreshTopBadges();
      RefreshLeftPane();
      RefreshChat();
      RefreshRightPane();
    }

    private void RefreshTopBadges()
    {
      HarnessRpcClient c = ActiveClient;
      bool candleLive = ModelCatalogStore.IsLoopbackPortListening("127.0.0.1", 18461);
      int busyCnt = _pool.BusyCount;
      _statusBadge.Text = (_kernel.IsPureAlienActive ? "AGUL 31 ops" : "AGUL Fallback") +
        " | Sessions: " + _sessions.Sessions.Count + (busyCnt > 0 ? (" (" + busyCnt + " busy)") : "") +
        " | UI: " + _dynamicUi.Surfaces.Count +
        " | RPC: " + (c.Connected ? "Live" : "Standby") +
        " | Candle: " + (candleLive ? "Online" : "Idle");
      if (LastLayout != null)
      {
        _layoutBadge.Text = "AGUL solve_layout: L=" + LastLayout.LeftWidth + " C=" + LastLayout.CenterWidth +
          " R=" + LastLayout.RightWidth + " | Active=" + c.ClientKey + " (" + c.SessionId + ")";
      }
      _usageBadge.Text = "Tools=" + c.TotalToolCallCount() + " | Tokens in=" + c.TotalInputTokens +
        " out=" + c.TotalOutputTokens + " | Cache=" + c.CacheHitPct + "% | Vitals=" + _maintainer.VitalsScore;
    }

    private void RefreshLeftPane()
    {
      _leftTabsBar.Children.Clear();
      string[] lNames = new string[] { "Sessions", "Schedule", "Files", "Plugins" };
      for (int i = 0; i < lNames.Length; i++)
      {
        string tabName = lNames[i];
        _leftTabsBar.Children.Add(MkBtn(tabName, _leftTab == tabName ? BgAccent : BgCard, delegate { _leftTab = tabName; RefreshLeftPane(); }));
      }
      _leftContent.Children.Clear();

      if (_leftTab == "Sessions")
      {
        int cntAde = 0, cntAgy = 0, cntCodex = 0, cntOther = 0;
        for (int i = 0; i < _sessions.Sessions.Count; i++)
        {
          string bk = SessionImporter.FilterBucket(_sessions.Sessions[i].Source);
          if (bk == "ADE") cntAde++;
          else if (bk == "AGY") cntAgy++;
          else if (bk == "Codex") cntCodex++;
          else cntOther++;
        }

        _leftContent.Children.Add(new TextBlock
        {
          Text = "Sessions (" + _pool.ActiveCount + " live RPC | " + _sessions.Sessions.Count + " threads)",
          Foreground = FgMuted, FontSize = 10, Margin = new Thickness(2, 0, 2, 6)
        });
        WrapPanel actions = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        actions.Children.Add(MkBtn("+ New", BgAccent, delegate { StartNewSession(); }));
        actions.Children.Add(MkBtn("Fork", BgCard, delegate { ForkActiveSession(); }));
        actions.Children.Add(MkBtn("Reload History", BgCard, delegate { _sessions.ImportExternalSessions(_workspace, 25); RefreshAll(); }));
        _leftContent.Children.Add(actions);

        WrapPanel filterRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        string[][] filters = new string[][] {
          new string[] { "All", "All (" + _sessions.Sessions.Count + ")" },
          new string[] { "ADE", "ADE (" + cntAde + ")" },
          new string[] { "AGY", "AGY (" + cntAgy + ")" },
          new string[] { "Codex", "Codex (" + cntCodex + ")" }
        };
        for (int i = 0; i < filters.Length; i++)
        {
          string fk = filters[i][0];
          string fl = filters[i][1];
          Button fb = MkBtn(fl, _sessionFilter == fk ? BgAccent : BgCard, delegate { _sessionFilter = fk; RefreshLeftPane(); });
          fb.Padding = new Thickness(6, 2, 6, 2);
          fb.FontSize = 10;
          filterRow.Children.Add(fb);
        }
        if (cntOther > 0)
        {
          Button ob = MkBtn("Other (" + cntOther + ")", _sessionFilter == "Other" ? BgAccent : BgCard, delegate { _sessionFilter = "Other"; RefreshLeftPane(); });
          ob.Padding = new Thickness(6, 2, 6, 2);
          ob.FontSize = 10;
          filterRow.Children.Add(ob);
        }
        _leftContent.Children.Add(filterRow);

        for (int i = 0; i < _sessions.Sessions.Count; i++)
        {
          ADESessionItem s = _sessions.Sessions[i];
          if (_sessionFilter != "All" && SessionImporter.FilterBucket(s.Source) != _sessionFilter) continue;
          bool active = s.Id == _sessions.SelectedSessionId;
          HarnessRpcClient sc = _pool.TryGet(s.Id);
          string stateLabel = (sc != null && sc.Busy) ? "BUSY" : ((sc != null && sc.Connected) ? "LIVE" : "IDLE");
          Brush stateBrush = (sc != null && sc.Busy) ? BgAmber : ((sc != null && sc.Connected) ? BgGreen : BgCard);

          DockPanel header = new DockPanel();
          if (s.Source == "ade" && _sessions.Sessions.Count > 1)
          {
            string delId = s.Id;
            Button closeBtn = MkBtn("x", BgCard, delegate { _pool.Close(delId); _sessions.DeleteSession(delId); RefreshAll(); });
            closeBtn.Padding = new Thickness(6, 1, 6, 1);
            closeBtn.Margin = new Thickness(4, 0, 0, 0);
            DockPanel.SetDock(closeBtn, Dock.Right);
            header.Children.Add(closeBtn);
          }
          Border stPill = new Border
          {
            Background = stateBrush, CornerRadius = new CornerRadius(4), Padding = new Thickness(5, 1, 5, 1),
            Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = stateLabel, FontSize = 9, FontWeight = FontWeights.Bold, Foreground = FgPrimary }
          };
          DockPanel.SetDock(stPill, Dock.Right);
          header.Children.Add(stPill);

          Border srcPill = new Border
          {
            Background = SourceBrush(s.Source), CornerRadius = new CornerRadius(4), Padding = new Thickness(5, 1, 5, 1),
            Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = SessionImporter.SourceBadge(s.Source), FontSize = 9, FontWeight = FontWeights.Bold, Foreground = FgPrimary }
          };
          DockPanel.SetDock(srcPill, Dock.Right);
          header.Children.Add(srcPill);

          header.Children.Add(new TextBlock { Text = s.Title, FontWeight = FontWeights.SemiBold, Foreground = FgPrimary, FontSize = 12, TextWrapping = TextWrapping.Wrap });

          StackPanel card = new StackPanel();
          card.Children.Add(header);
          int tCount = sc != null ? sc.TotalToolCallCount() : 0;
          string meta = s.Id + " | " + s.MessageCount + " msgs";
          if (tCount > 0) meta += " | " + tCount + " tools";
          if (!string.IsNullOrEmpty(s.ParentSessionId)) meta += " | forked from " + s.ParentSessionId;
          card.Children.Add(new TextBlock { Text = meta, Foreground = FgMuted, FontSize = 10, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });

          Border bd = MkCard(card, active ? BgAccent : BorderBrushSubtle);
          string capturedId = s.Id;
          bd.MouseLeftButtonUp += delegate { OpenSessionById(capturedId); };
          _leftContent.Children.Add(bd);
        }
      }
      else if (_leftTab == "Schedule")
      {
        _leftContent.Children.Add(BuildScheduleCreatorCard());
        if (!string.IsNullOrEmpty(_automation.Notice))
        {
          _leftContent.Children.Add(new TextBlock { Text = _automation.Notice, Foreground = FgMuted, FontSize = 11, Margin = new Thickness(2, 0, 2, 8), TextWrapping = TextWrapping.Wrap });
        }
        for (int i = 0; i < _automation.Tasks.Count; i++)
        {
          ADEScheduleTask t = _automation.Tasks[i];
          StackPanel sp = new StackPanel();
          sp.Children.Add(new TextBlock { Text = t.Title, FontWeight = FontWeights.SemiBold, Foreground = FgPrimary, FontSize = 12, TextWrapping = TextWrapping.Wrap });
          sp.Children.Add(new TextBlock { Text = "cron: " + t.Cron + " | mode: " + t.SessionMode + " | " + (t.Enabled ? "ON" : "PAUSED"), Foreground = FgMuted, FontSize = 10, Margin = new Thickness(0, 2, 0, 6) });
          WrapPanel row = new WrapPanel();
          string tid = t.Id;
          row.Children.Add(MkBtn("Run Now", BgAccent, delegate { _automation.RunNow(tid); }));
          row.Children.Add(MkBtn(t.Enabled ? "Pause" : "Enable", BgCard, delegate { _automation.ToggleTask(tid); }));
          sp.Children.Add(row);
          _leftContent.Children.Add(MkCard(sp, t.Enabled ? BgGreen : BorderBrushSubtle));
        }
      }
      else if (_leftTab == "Files")
      {
        _leftContent.Children.Add(new TextBlock { Text = "Workspace: " + _workspace, Foreground = FgMuted, FontSize = 10, Margin = new Thickness(0, 0, 0, 6), TextWrapping = TextWrapping.Wrap });
        try
        {
          string[] dirs = Directory.GetDirectories(_workspace);
          Array.Sort(dirs);
          for (int i = 0; i < dirs.Length; i++)
          {
            string nm = Path.GetFileName(dirs[i]);
            if (nm.StartsWith(".git") || nm == "build") continue;
            _leftContent.Children.Add(new TextBlock { Text = "[dir] " + nm, Foreground = FgPrimary, FontSize = 12, Margin = new Thickness(2, 2, 2, 2) });
          }
          string[] files = Directory.GetFiles(_workspace);
          Array.Sort(files);
          for (int i = 0; i < files.Length; i++)
          {
            _leftContent.Children.Add(new TextBlock { Text = Path.GetFileName(files[i]), Foreground = FgMuted, FontSize = 12, Margin = new Thickness(2, 2, 2, 2) });
          }
        }
        catch { }
      }
      else
      {
        string[][] plugins = new string[][] {
          new string[] { "repo-maintainer", "right | write | DEFAULT ON" },
          new string[] { "dev_gate", "kernel | complexity + memory budgets" },
          new string[] { "files", "left | core" },
          new string[] { "sessions", "left | multi-session pool" },
          new string[] { "chat", "center | core + tool cards" },
          new string[] { "action-cards", "right | core" },
          new string[] { "codegraph", "right | read" },
          new string[] { "goal", "right | write" },
          new string[] { "grailguard", "modal | fail-closed" }
        };
        for (int i = 0; i < plugins.Length; i++)
        {
          StackPanel sp = new StackPanel();
          sp.Children.Add(new TextBlock { Text = plugins[i][0], FontWeight = FontWeights.SemiBold, Foreground = FgPrimary, FontSize = 12 });
          sp.Children.Add(new TextBlock { Text = plugins[i][1], Foreground = FgMuted, FontSize = 10 });
          _leftContent.Children.Add(MkCard(sp, plugins[i][0] == "repo-maintainer" ? BgGreen : BorderBrushSubtle));
        }
      }
    }

    private Border BuildScheduleCreatorCard()
    {
      StackPanel sp = new StackPanel();
      sp.Children.Add(new TextBlock { Text = "New Scheduled Automation", FontWeight = FontWeights.Bold, Foreground = FgPrimary, FontSize = 12, Margin = new Thickness(0, 0, 0, 6) });
      TextBox titleBox = new TextBox { Text = "Hourly Vitals Check", Background = BgInput, Foreground = FgPrimary, CaretBrush = FgPrimary, BorderBrush = BorderBrushSubtle, Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(0, 0, 0, 4) };
      TextBox cronBox = new TextBox { Text = "0 * * * *", Background = BgInput, Foreground = FgPrimary, CaretBrush = FgPrimary, BorderBrush = BorderBrushSubtle, Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(0, 0, 0, 4) };
      TextBox promptBox = new TextBox { Text = "Run /verify and report Vitals delta.", Background = BgInput, Foreground = FgPrimary, CaretBrush = FgPrimary, BorderBrush = BorderBrushSubtle, Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(0, 0, 0, 4) };
      ComboBox modeBox = new ComboBox { Margin = new Thickness(0, 0, 0, 6) };
      modeBox.Items.Add("fork-from-thread");
      modeBox.Items.Add("new-session");
      modeBox.Items.Add("current-thread");
      modeBox.SelectedIndex = 0;
      sp.Children.Add(titleBox);
      sp.Children.Add(cronBox);
      sp.Children.Add(promptBox);
      sp.Children.Add(modeBox);
      sp.Children.Add(MkBtn("Add Schedule (AGUL Verified)", BgGreen, delegate
      {
        string reason;
        string m = modeBox.SelectedItem != null ? modeBox.SelectedItem.ToString() : "fork-from-thread";
        _automation.CreateTask(titleBox.Text, cronBox.Text, promptBox.Text, 3600, m, true, out reason);
      }));
      return MkCard(sp, BorderBrushSubtle);
    }

    private void RefreshChat()
    {
      HarnessRpcClient c = ActiveClient;
      _chatStack.Children.Clear();
      if (c.Messages.Count == 0)
      {
        StackPanel emptySp = new StackPanel();
        emptySp.Children.Add(new TextBlock
        {
          Text = "Ready in mode: " + _activeMode.ToUpperInvariant() + " (" + _catalog.Active.Label + ")",
          FontSize = 14, FontWeight = FontWeights.Bold, Foreground = FgPrimary, Margin = new Thickness(0, 0, 0, 4)
        });
        emptySp.Children.Add(new TextBlock
        {
          Text = "Write & bash tools are enabled by default in Act mode. Send a prompt below, or click any saved/imported session (ADE / AGY / Codex) to load its full message history.",
          FontSize = 12, Foreground = FgMuted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8)
        });
        WrapPanel quickHist = new WrapPanel();
        int shown = 0;
        for (int i = 0; i < _sessions.Sessions.Count && shown < 4; i++)
        {
          ADESessionItem cand = _sessions.Sessions[i];
          if (cand.Id == _sessions.SelectedSessionId || cand.MessageCount <= 0) continue;
          string cid = cand.Id;
          string lbl = "[" + SessionImporter.SourceBadge(cand.Source) + "] " + (cand.Title.Length > 34 ? cand.Title.Substring(0, 31) + "..." : cand.Title);
          quickHist.Children.Add(MkBtn(lbl, SourceBrush(cand.Source), delegate { OpenSessionById(cid); }));
          shown++;
        }
        if (shown > 0) emptySp.Children.Add(quickHist);
        _chatStack.Children.Add(MkCard(emptySp, BorderBrushSubtle));
      }
      for (int i = 0; i < c.Messages.Count; i++)
      {
        ADEChatMsg m = c.Messages[i];
        StackPanel body = new StackPanel();
        string hdr = m.Role.ToUpperInvariant();
        if (!string.IsNullOrEmpty(m.ModelLabel)) hdr += " | " + m.ModelLabel;
        if (m.ToolCalls.Count > 0) hdr += " | " + m.ToolCalls.Count + " tool call(s)";
        if (m.TurnCachePct > 0) hdr += " | cache " + m.TurnCachePct + "%";
        DockPanel hdrRow = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        string copyPayload = m.Content;
        if (string.IsNullOrEmpty(copyPayload) && m.ToolCalls.Count > 0)
        {
          copyPayload = m.ToolCalls[0].Description + "\n" + m.ToolCalls[0].Output;
        }
        Button copyMsgBtn = MkBtn("Copy", BgSidebar, delegate { SafeCopy(copyPayload); });
        copyMsgBtn.Padding = new Thickness(6, 1, 6, 1);
        copyMsgBtn.Margin = new Thickness(6, 0, 0, 0);
        copyMsgBtn.FontSize = 10;
        DockPanel.SetDock(copyMsgBtn, Dock.Right);
        hdrRow.Children.Add(copyMsgBtn);
        hdrRow.Children.Add(new TextBlock { Text = hdr, FontSize = 10, FontWeight = FontWeights.Bold, Foreground = FgMuted, VerticalAlignment = VerticalAlignment.Center });
        body.Children.Add(hdrRow);
        if (!string.IsNullOrEmpty(m.Reasoning))
        {
          TextBox rBox = MkSelectableText("Thinking: " + m.Reasoning, FgMuted, 11, null, FontStyles.Italic);
          rBox.Margin = new Thickness(0, 0, 0, 6);
          body.Children.Add(rBox);
        }
        if (m.ToolCalls.Count > 0)
        {
          for (int j = 0; j < m.ToolCalls.Count; j++)
          {
            body.Children.Add(BuildToolCallCard(m.ToolCalls[j]));
          }
        }
        if (!string.IsNullOrEmpty(m.Content))
        {
          if (m.Role == "assistant")
          {
            InlineUiExtraction ext = DynamicUiEngine.ExtractInlineBlocks(m.Content);
            if (!string.IsNullOrEmpty(ext.CleanText))
            {
              body.Children.Add(MkSelectableText(ext.CleanText, FgPrimary, 13, null, FontStyles.Normal));
            }
            for (int u = 0; u < ext.UiBlocks.Count; u++)
            {
              string blk = ext.UiBlocks[u];
              string cacheKey = c.ClientKey + ":" + i + ":" + u;
              DynamicUiSurface existingSurf;
              DynamicUiSurface surf;
              if (_inlineSurfaces.TryGetValue(cacheKey, out existingSurf) && existingSurf.RawJson == blk)
              {
                surf = existingSurf;
              }
              else
              {
                Dictionary<string, object> prevSt = existingSurf != null ? existingSurf.State : null;
                surf = DynamicUiEngine.ParseAndValidateSurface(blk, "inline:" + cacheKey, _kernel, prevSt);
                _inlineSurfaces[cacheKey] = surf;
                if (surf.Valid && (surf.Slot == "right-dock" || surf.Slot == "both"))
                {
                  _dynamicUi.UpsertFromJson(blk, "inline:" + cacheKey, false);
                }
              }
              body.Children.Add(DynamicUiRenderer.BuildSurfaceVisual(
                surf, _kernel,
                delegate(string outbound) { ActiveClient.SendPrompt(outbound); },
                delegate { RefreshChat(); }));
            }
          }
          else
          {
            body.Children.Add(MkSelectableText(m.Content, FgPrimary, 13, null, FontStyles.Normal));
          }
        }
        Border bubble = new Border
        {
          Background = m.Role == "user" ? BgUserBubble : (m.Role == "system" ? BgSidebar : BgCard),
          BorderBrush = BorderBrushSubtle,
          BorderThickness = new Thickness(1),
          CornerRadius = new CornerRadius(10),
          Padding = new Thickness(12, 10, 12, 10),
          Margin = new Thickness(0, 0, 0, 10),
          Child = body
        };
        _chatStack.Children.Add(bubble);
      }

      if (c.PendingApproval != null)
      {
        StackPanel ap = new StackPanel();
        ap.Children.Add(new TextBlock { Text = "Approval Guard: " + c.PendingApproval.Tool + " - " + c.PendingApproval.Summary, FontWeight = FontWeights.Bold, Foreground = FgPrimary, TextWrapping = TextWrapping.Wrap });
        WrapPanel btns = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        btns.Children.Add(MkBtn("Approve", BgGreen, delegate { c.DecideApproval(true); }));
        btns.Children.Add(MkBtn("Deny", BgRed, delegate { c.DecideApproval(false); }));
        ap.Children.Add(btns);
        _approvalBanner.Child = ap;
        _approvalBanner.Visibility = Visibility.Visible;
      }
      else
      {
        _approvalBanner.Visibility = Visibility.Collapsed;
      }
      _chatScroll.ScrollToEnd();
    }

    private Border BuildToolCallCard(ADEToolCallStep tc)
    {
      Brush stBg = tc.Status == "ok" ? BgGreen : (tc.Status == "error" ? BgRed : BgAmber);
      string stTxt = tc.Status.ToUpperInvariant();

      StackPanel sp = new StackPanel();
      DockPanel top = new DockPanel();
      Button toggleBtn = MkBtn(tc.Expanded ? "Hide" : "Details", BgCard, delegate
      {
        tc.Expanded = !tc.Expanded;
        RefreshChat();
      });
      toggleBtn.Padding = new Thickness(7, 2, 7, 2);
      toggleBtn.Margin = new Thickness(4, 0, 0, 0);
      DockPanel.SetDock(toggleBtn, Dock.Right);
      top.Children.Add(toggleBtn);

      Button copyTcBtn = MkBtn("Copy", BgCard, delegate
      {
        string dump = tc.Name + " - " + tc.Description + "\nargs: " + tc.ArgsJson +
          (string.IsNullOrEmpty(tc.Output) ? "" : ("\noutput:\n" + tc.Output));
        SafeCopy(dump);
      });
      copyTcBtn.Padding = new Thickness(7, 2, 7, 2);
      copyTcBtn.Margin = new Thickness(6, 0, 0, 0);
      DockPanel.SetDock(copyTcBtn, Dock.Right);
      top.Children.Add(copyTcBtn);

      StackPanel titleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
      titleRow.Children.Add(new Border
      {
        Background = stBg, CornerRadius = new CornerRadius(4), Padding = new Thickness(5, 1, 5, 1),
        Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = stTxt, FontSize = 9, FontWeight = FontWeights.Bold, Foreground = FgPrimary }
      });
      titleRow.Children.Add(new TextBlock
      {
        Text = tc.Name, FontSize = 11, FontWeight = FontWeights.Bold, Foreground = BgAccent,
        VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0)
      });
      top.Children.Add(titleRow);
      sp.Children.Add(top);

      TextBox descBox = MkSelectableText(tc.Description, FgPrimary, 11, null, FontStyles.Normal);
      descBox.Margin = new Thickness(0, 4, 0, 0);
      sp.Children.Add(descBox);

      if (tc.Expanded)
      {
        TextBox argsBox = MkSelectableText("args: " + tc.ArgsJson, FgMuted, 10, new FontFamily("Consolas"), FontStyles.Normal);
        argsBox.Margin = new Thickness(0, 4, 0, 2);
        sp.Children.Add(argsBox);
        if (!string.IsNullOrEmpty(tc.Output))
        {
          TextBox outBox = MkSelectableText("output:\n" + tc.Output, FgPrimary, 10, new FontFamily("Consolas"), FontStyles.Normal);
          outBox.Margin = new Thickness(0, 2, 0, 0);
          sp.Children.Add(outBox);
        }
      }

      return new Border
      {
        Background = BgToolCard,
        BorderBrush = stBg,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(6),
        Padding = new Thickness(8, 6, 8, 6),
        Margin = new Thickness(0, 0, 0, 6),
        Child = sp
      };
    }

    private void RefreshRightPane()
    {
      _rightTabsBar.Children.Clear();
      string[] rNames = new string[] { "Canvas", "Tools", "Maintainer", "AlienTouch", "Diff", "RPC" };
      for (int i = 0; i < rNames.Length; i++)
      {
        string tabName = rNames[i];
        string label = (tabName == "Canvas" && _dynamicUi.Surfaces.Count > 0)
          ? ("Canvas (" + _dynamicUi.Surfaces.Count + ")")
          : tabName;
        _rightTabsBar.Children.Add(MkBtn(label, _rightTab == tabName ? BgAccent : BgCard, delegate { _rightTab = tabName; RefreshRightPane(); }));
      }
      _rightContent.Children.Clear();

      if (_rightTab == "Canvas")
      {
        StackPanel intro = new StackPanel();
        intro.Children.Add(new TextBlock { Text = "AGUL Dynamic UI Canvas (Zero-Rebuild)", FontSize = 12, FontWeight = FontWeights.Bold, Foreground = FgPrimary });
        intro.Children.Add(new TextBlock
        {
          Text = "LLM can render deep interactive native WPF UIs via ```agul-ui``` blocks in chat or by writing .alien-harness/ui/<id>.json (see docs/LLM_UI_AUTHORING.md).",
          FontSize = 10, Foreground = FgMuted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 6)
        });
        WrapPanel bar = new WrapPanel();
        bar.Children.Add(MkBtn("Load Demo UI", BgAccent, delegate { _dynamicUi.LoadDemoSurface(); RefreshRightPane(); }));
        bar.Children.Add(MkBtn("Reload UI Dir", BgCard, delegate { _dynamicUi.ReloadWorkspaceDir(); RefreshRightPane(); }));
        bar.Children.Add(MkBtn("Ask LLM for UI", BgGreen, delegate
        {
          _promptBox.Text = "Create an interactive AGUL UI panel (read docs/LLM_UI_AUTHORING.md) with KPIs, a filterable table of src/plugins/*.aln, a config form, and action buttons.";
          _promptBox.Focus();
          _promptBox.CaretIndex = _promptBox.Text.Length;
        }));
        intro.Children.Add(bar);
        _rightContent.Children.Add(MkCard(intro, BorderBrushSubtle));

        if (_dynamicUi.Surfaces.Count == 0)
        {
          _rightContent.Children.Add(new TextBlock
          {
            Text = "No active dynamic surfaces yet. Click 'Load Demo UI' to preview all 11 interactive widgets, or ask Muse Ember 1.1 to build a custom UI!",
            FontSize = 11, Foreground = FgMuted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 4, 4, 4)
          });
        }
        else
        {
          for (int i = 0; i < _dynamicUi.Surfaces.Count; i++)
          {
            DynamicUiSurface ds = _dynamicUi.Surfaces[i];
            string capId = ds.Id;
            StackPanel wrap = new StackPanel();
            DockPanel rmBar = new DockPanel { Margin = new Thickness(0, 0, 0, 2) };
            Button rmBtn = MkBtn("Close Panel", BgCard, delegate { _dynamicUi.RemoveSurface(capId); RefreshRightPane(); });
            rmBtn.Padding = new Thickness(6, 1, 6, 1);
            rmBtn.FontSize = 9;
            DockPanel.SetDock(rmBtn, Dock.Right);
            rmBar.Children.Add(rmBtn);
            rmBar.Children.Add(new TextBlock
            {
              Text = "id=" + ds.Id + " | slot=" + ds.Slot + " | " + ds.ValidationCode,
              FontSize = 9, Foreground = FgMuted, VerticalAlignment = VerticalAlignment.Center
            });
            wrap.Children.Add(rmBar);
            wrap.Children.Add(DynamicUiRenderer.BuildSurfaceVisual(
              ds, _kernel,
              delegate(string outbound) { ActiveClient.SendPrompt(outbound); },
              delegate { RefreshRightPane(); }));
            _rightContent.Children.Add(wrap);
          }
        }
      }
      else if (_rightTab == "Tools")
      {
        HarnessRpcClient c = ActiveClient;
        StackPanel pol = new StackPanel();
        pol.Children.Add(new TextBlock { Text = "Tool-First Execution Policy", FontSize = 12, FontWeight = FontWeights.Bold, Foreground = FgPrimary });
        pol.Children.Add(new TextBlock
        {
          Text = _pool.PreferToolCalls
            ? "ON: Muse Ember 1.1 prefers calling real workspace tools (read, grep, find, bash, edit) and describes every tool call before running it."
            : "OFF: Standard chat mode (tools still available when requested).",
          FontSize = 11, Foreground = FgMuted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0)
        });
        _rightContent.Children.Add(MkCard(pol, _pool.PreferToolCalls ? BgGreen : BorderBrushSubtle));

        StackPanel timeline = new StackPanel();
        timeline.Children.Add(new TextBlock { Text = "Active Session Tool Calls (" + c.TotalToolCallCount() + ")", FontSize = 12, FontWeight = FontWeights.Bold, Foreground = FgPrimary, Margin = new Thickness(0, 0, 0, 6) });
        bool anyCalls = false;
        for (int i = 0; i < c.Messages.Count; i++)
        {
          for (int j = 0; j < c.Messages[i].ToolCalls.Count; j++)
          {
            anyCalls = true;
            ADEToolCallStep tc = c.Messages[i].ToolCalls[j];
            timeline.Children.Add(new TextBlock
            {
              Text = "[" + tc.Status.ToUpperInvariant() + "] " + tc.Name + " - " + tc.Description,
              FontSize = 10, Foreground = FgPrimary, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4)
            });
          }
        }
        if (!anyCalls)
        {
          timeline.Children.Add(new TextBlock { Text = "No tool calls yet in this session.", FontSize = 10, Foreground = FgMuted });
        }
        _rightContent.Children.Add(MkCard(timeline, BorderBrushSubtle));

        StackPanel cat = new StackPanel();
        cat.Children.Add(new TextBlock { Text = "Available Harness Tools (" + HarnessRpcClient.BuiltinToolsCatalog.Length + ")", FontSize = 12, FontWeight = FontWeights.Bold, Foreground = FgPrimary, Margin = new Thickness(0, 0, 0, 6) });
        for (int i = 0; i < HarnessRpcClient.BuiltinToolsCatalog.Length; i++)
        {
          string[] row = HarnessRpcClient.BuiltinToolsCatalog[i];
          cat.Children.Add(new TextBlock { Text = row[0] + "(" + row[2] + ")", FontFamily = new FontFamily("Consolas"), FontSize = 10, FontWeight = FontWeights.Bold, Foreground = BgAccent });
          cat.Children.Add(new TextBlock { Text = row[1], FontSize = 10, Foreground = FgMuted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 5) });
        }
        _rightContent.Children.Add(MkCard(cat, BorderBrushSubtle));
      }
      else if (_rightTab == "Maintainer")
      {
        _maintainer.Refresh();
        StackPanel mCard = new StackPanel();
        mCard.Children.Add(new TextBlock { Text = "Built-in Repo Maintainer", FontSize = 13, FontWeight = FontWeights.Bold, Foreground = FgPrimary });
        mCard.Children.Add(new TextBlock { Text = "Vitals: " + _maintainer.VitalsScore + " | Verdict: " + _maintainer.VerdictStatus, FontSize = 12, Foreground = FgPrimary, Margin = new Thickness(0, 4, 0, 2) });
        mCard.Children.Add(new TextBlock { Text = "Upstream Read-Only Guard: " + (_maintainer.UpstreamReadOnlyEnforced ? "ARMED (fail-closed)" : "CHECK"), FontSize = 11, Foreground = FgMuted });
        if (!string.IsNullOrEmpty(_maintainer.VerdictHash))
          mCard.Children.Add(new TextBlock { Text = "SHA-256: " + _maintainer.VerdictHash + "...", FontSize = 10, Foreground = FgMuted, Margin = new Thickness(0, 2, 0, 8) });
        mCard.Children.Add(MkBtn("Run Dry-Run Self-Audit", BgAccent, delegate { _maintainer.RunDryRunSelfAudit(); RefreshRightPane(); RefreshTopBadges(); }));
        if (!string.IsNullOrEmpty(_maintainer.LastAuditOutput))
        {
          TextBox audBox = MkSelectableText(_maintainer.LastAuditOutput, FgPrimary, 10, new FontFamily("Consolas"), FontStyles.Normal);
          audBox.Margin = new Thickness(0, 8, 0, 0);
          mCard.Children.Add(audBox);
        }
        _rightContent.Children.Add(MkCard(mCard, BgGreen));

        StackPanel surf = new StackPanel();
        surf.Children.Add(new TextBlock { Text = "AGUL Surface Spec (" + AgulSurfaceCatalog.AppTarget + ")", FontSize = 12, FontWeight = FontWeights.Bold, Foreground = FgPrimary, Margin = new Thickness(0, 0, 0, 4) });
        surf.Children.Add(new TextBlock { Text = "Panes: " + AgulSurfaceCatalog.Panes.Length + " | Keybinds: " + AgulSurfaceCatalog.KeyBindings.Length + " | 28 AGUL Ops", FontSize = 11, Foreground = FgMuted });
        for (int i = 0; i < AgulSurfaceCatalog.Panes.Length; i++)
        {
          AgulPaneSpec p = AgulSurfaceCatalog.Panes[i];
          surf.Children.Add(new TextBlock { Text = "- [" + p.Region + "] " + p.Title + " (" + p.Kind + ")", FontSize = 10, Foreground = FgMuted });
        }
        _rightContent.Children.Add(MkCard(surf, BorderBrushSubtle));
      }
      else if (_rightTab == "AlienTouch")
      {
        _rightContent.Children.Add(new AlienHarnessADETouchView(_touchStore));
      }
      else if (_rightTab == "Diff")
      {
        string diffText = RunGitDiff();
        AgulDiffStats ds = _kernel.DiffStats(diffText);
        StackPanel sp = new StackPanel();
        DockPanel diffHdr = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        string diffBody = string.IsNullOrEmpty(diffText) ? "(working tree clean)" : (diffText.Length > 4000 ? diffText.Substring(0, 4000) + "\n..." : diffText);
        Button cpDiff = MkBtn("Copy", BgSidebar, delegate { SafeCopy(diffBody); });
        cpDiff.Padding = new Thickness(6, 1, 6, 1);
        DockPanel.SetDock(cpDiff, Dock.Right);
        diffHdr.Children.Add(cpDiff);
        diffHdr.Children.Add(new TextBlock { Text = "Git Diff (AGUL diff_stats): files=" + ds.Files + " +" + ds.Added + " -" + ds.Removed, FontWeight = FontWeights.Bold, Foreground = FgPrimary, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(diffHdr);
        sp.Children.Add(MkSelectableText(diffBody, FgMuted, 10, new FontFamily("Consolas"), FontStyles.Normal));
        _rightContent.Children.Add(MkCard(sp, BorderBrushSubtle));
      }
      else
      {
        HarnessRpcClient c = ActiveClient;
        StackPanel sp = new StackPanel();
        string allLogs = string.Join("\n", c.RpcLog.ToArray());
        DockPanel logHdr = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        Button cpLog = MkBtn("Copy Log", BgSidebar, delegate { SafeCopy(allLogs); });
        cpLog.Padding = new Thickness(6, 1, 6, 1);
        DockPanel.SetDock(cpLog, Dock.Right);
        logHdr.Children.Add(cpLog);
        logHdr.Children.Add(new TextBlock { Text = "Live RPC Trace (" + c.ClientKey + ")", FontWeight = FontWeights.Bold, Foreground = FgPrimary, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(logHdr);
        sp.Children.Add(MkSelectableText(string.IsNullOrEmpty(allLogs) ? "(no RPC logs yet)" : allLogs, FgMuted, 10, new FontFamily("Consolas"), FontStyles.Normal));
        _rightContent.Children.Add(MkCard(sp, BorderBrushSubtle));
      }
    }

    private string RunGitDiff()
    {
      try
      {
        ProcessStartInfo psi = new ProcessStartInfo("git", "-C \"" + _workspace + "\" diff --stat");
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        using (Process p = Process.Start(psi))
        {
          string s = p.StandardOutput.ReadToEnd();
          p.WaitForExit(5000);
          return s;
        }
      }
      catch { return ""; }
    }

    public void SelectTabs(string leftTab, string rightTab)
    {
      if (!string.IsNullOrEmpty(leftTab)) _leftTab = leftTab;
      if (!string.IsNullOrEmpty(rightTab)) _rightTab = rightTab;
      RefreshAll();
    }

    public void RenderSnapshotPng(string outputPath)
    {
      FrameworkElement target = Content as FrameworkElement;
      if (target == null) target = this;
      int w = (int)Width;
      int h = (int)Height;
      target.Measure(new Size(w, h));
      target.Arrange(new Rect(0, 0, w, h));
      target.UpdateLayout();
      RenderTargetBitmap rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
      rtb.Render(target);
      PngBitmapEncoder enc = new PngBitmapEncoder();
      enc.Frames.Add(BitmapFrame.Create(rtb));
      string dir = Path.GetDirectoryName(outputPath);
      if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
      using (FileStream fs = new FileStream(outputPath, FileMode.Create, FileAccess.Write))
      {
        enc.Save(fs);
      }
    }

    private static TextBox MkSelectableText(string text, Brush fg, double fontSize, FontFamily font, FontStyle style)
    {
      TextBox tb = new TextBox();
      tb.Text = text ?? "";
      tb.Foreground = fg;
      tb.Background = Brushes.Transparent;
      tb.BorderThickness = new Thickness(0);
      tb.Padding = new Thickness(0);
      tb.FontSize = fontSize;
      tb.FontStyle = style;
      if (font != null) tb.FontFamily = font;
      tb.TextWrapping = TextWrapping.Wrap;
      tb.IsReadOnly = true;
      tb.IsReadOnlyCaretVisible = false;
      tb.AcceptsReturn = true;
      tb.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
      tb.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
      tb.Cursor = Cursors.IBeam;
      return tb;
    }

    private static void SafeCopy(string text)
    {
      if (string.IsNullOrEmpty(text)) return;
      try { Clipboard.SetText(text); } catch { }
    }

    private static SolidColorBrush MkBrush(byte r, byte g, byte b)
    {
      SolidColorBrush br = new SolidColorBrush(Color.FromRgb(r, g, b));
      br.Freeze();
      return br;
    }

    private static Border MkCard(UIElement body, Brush border)
    {
      return new Border
      {
        Background = BgCard, BorderBrush = border, BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(8), Padding = new Thickness(10),
        Margin = new Thickness(0, 0, 0, 8), Child = body
      };
    }

    private static Button MkBtn(string label, Brush bg, Action onClick)
    {
      Button b = new Button
      {
        Content = label, Background = bg, Foreground = FgPrimary,
        BorderThickness = new Thickness(0), Padding = new Thickness(9, 5, 9, 5),
        Margin = new Thickness(0, 0, 5, 4), FontSize = 11, FontWeight = FontWeights.SemiBold, Cursor = Cursors.Hand
      };
      b.Click += delegate { if (onClick != null) onClick(); };
      return b;
    }
  }
}
