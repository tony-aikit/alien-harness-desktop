// windows/AlienHarnessADE/MainWindow.cs -- Native Windows WPF 3-column AGUL ADE shell (C# 5).
// Mirrors macos/AlienHarnessADE/Sources/AlienHarnessADE/ADEDesktopView.swift with Pure-Alien
// AGUL solve_layout, AlienTouch generated canvas, live RPC chat, fork-on-schedule, and Repo Maintainer.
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
    private static readonly SolidColorBrush BgInput = MkBrush(0x1B, 0x1D, 0x22);
    private static readonly SolidColorBrush BgUserBubble = MkBrush(0x2B, 0x32, 0x42);
    private static readonly SolidColorBrush BgAccent = MkBrush(0x0A, 0x84, 0xFF);
    private static readonly SolidColorBrush BgGreen = MkBrush(0x1F, 0x8B, 0x4C);
    private static readonly SolidColorBrush BgAmber = MkBrush(0xB4, 0x69, 0x0E);
    private static readonly SolidColorBrush BgRed = MkBrush(0xC0, 0x39, 0x2B);
    private static readonly SolidColorBrush FgPrimary = MkBrush(0xF3, 0xF5, 0xF8);
    private static readonly SolidColorBrush FgMuted = MkBrush(0x9A, 0xA4, 0xB2);
    private static readonly SolidColorBrush BorderBrushSubtle = MkBrush(0x32, 0x36, 0x42);

    private readonly string _workspace;
    private readonly string _harnessPath;
    private readonly AgulDesktopKernel _kernel;
    private readonly HarnessRpcClient _client;
    private readonly SessionStore _sessions;
    private readonly ModelCatalogStore _catalog;
    private readonly AutomationStore _automation;
    private readonly RepoMaintainerStore _maintainer;
    private readonly AlienHarnessADETouchStore _touchStore;

    private bool _showLeft = true;
    private bool _showRight = true;
    private int _leftWidthPref = 276;
    private int _rightWidthPref = 340;
    private string _leftTab = "Sessions";
    private string _rightTab = "Maintainer";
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
    private WrapPanel _leftTabsBar;
    private WrapPanel _rightTabsBar;
    private Border _paletteOverlay;
    private TextBox _paletteSearch;
    private StackPanel _paletteList;
    private DispatcherTimer _schedTimer;

    public AgulLayoutResult LastLayout { get; private set; }

    public MainWindow(
      string workspace, string harnessPath, AgulDesktopKernel kernel,
      HarnessRpcClient client, SessionStore sessions, ModelCatalogStore catalog,
      AutomationStore automation, RepoMaintainerStore maintainer, bool demoChat)
    {
      _workspace = workspace;
      _harnessPath = harnessPath;
      _kernel = kernel;
      _client = client;
      _sessions = sessions;
      _catalog = catalog;
      _automation = automation;
      _maintainer = maintainer;
      _touchStore = new AlienHarnessADETouchStore();

      Title = AgulSurfaceCatalog.AppTitle + " (Windows AGUL | " + AgulSurfaceCatalog.AppTarget + ")";
      Width = 1380;
      Height = 860;
      MinWidth = 980;
      MinHeight = 640;
      Background = BgCanvas;
      Foreground = FgPrimary;
      FontFamily = new FontFamily("Segoe UI");

      WireStores();
      BuildChrome();
      if (demoChat) SeedDemoConversation();
      ApplyAgulLayout(1380);
      RefreshAll();

      SizeChanged += delegate { ApplyAgulLayout((int)ActualWidth); };
      PreviewKeyDown += HandleKeyDown;
      Closed += delegate
      {
        if (_schedTimer != null) _schedTimer.Stop();
        _client.Dispose();
        _kernel.Dispose();
      };

      _schedTimer = new DispatcherTimer();
      _schedTimer.Interval = TimeSpan.FromSeconds(30);
      _schedTimer.Tick += delegate { _automation.CheckDueAndRun(SessionStore.NowEpoch()); };
      _schedTimer.Start();
    }

    private void WireStores()
    {
      _client.StateChanged += delegate
      {
        _sessions.SyncMessagesFromClient(_client.Messages);
        RefreshChat();
        RefreshTopBadges();
        if (_rightTab == "RPC") RefreshRightPane();
      };
      _sessions.Changed += delegate { RefreshLeftPane(); };
      _automation.Changed += delegate { RefreshLeftPane(); };
      _automation.GetCurrentSessionId = delegate
      {
        ADESessionItem cur = _sessions.Current;
        return cur != null ? cur.Id : "";
      };
      _automation.OnTriggerTask = delegate(ADEScheduleTask task, AgulSessionPlan plan)
      {
        if (plan.Mode == "fork-from-thread")
        {
          ADESessionItem forked = _sessions.ForkSession(plan.ParentId, plan.SessionId, "[Sched] " + task.Title);
          LoadSessionMessagesIntoClient(forked);
        }
        else if (plan.Mode == "new-session")
        {
          ADESessionItem fresh = _sessions.CreateNewSession("[Sched] " + task.Title, _workspace, _catalog.Active.Label, "", "new-session");
          LoadSessionMessagesIntoClient(fresh);
        }
        _client.SendScheduledPrompt(plan, task.Title, task.Prompt);
        RefreshAll();
      };
    }

    private void SeedDemoConversation()
    {
      ADEChatMsg u = new ADEChatMsg("user", "Run /verify and dry-run Repo Maintainer vitals audit on this fork.");
      ADEChatMsg a = new ADEChatMsg("assistant",
        "Pure-Alien AGUL Desktop Windows Shell is online (" + AgulSurfaceCatalog.AppTarget + ").\n" +
        "- Kernel: agul-desktop-pure-alien (28/28 ops incl. dev_gate, --strict-types --caps none)\n" +
        "- Inference: " + _catalog.Active.Provider + " / " + _catalog.Active.Model + " (" + _catalog.Active.ApiBase + ")\n" +
        "- Repo Maintainer: enabled by default, upstream tuannx/alien-harness-desktop locked read-only\n" +
        "- Scheduler: default fork-from-thread isolation creates a new forked session per scheduled run.");
      a.Reasoning = "Verified 13 Pure-Alien leaf plugins, AGUL solve_layout 3-column frame, and AlienTouch generated WPF view.";
      a.ModelLabel = _catalog.Active.Provider + "/" + _catalog.Active.Model;
      a.ToolSummary = "agul_kernel | verify_parity | maintain_self";
      a.TurnCachePct = 88;
      _client.Messages.Add(u);
      _client.Messages.Add(a);
      _sessions.SyncMessagesFromClient(_client.Messages);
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
      TextBlock brand = new TextBlock
      {
        Text = "Alien Harness ADE",
        FontSize = 14,
        FontWeight = FontWeights.Bold,
        Foreground = FgPrimary,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(8, 0, 8, 0)
      };
      leftGroup.Children.Add(brand);

      _statusBadge = new TextBlock
      {
        FontSize = 11,
        FontWeight = FontWeights.SemiBold,
        Foreground = FgPrimary,
        VerticalAlignment = VerticalAlignment.Center
      };
      Border pill = new Border
      {
        Background = _kernel.IsPureAlienActive ? BgGreen : BgAmber,
        CornerRadius = new CornerRadius(10),
        Padding = new Thickness(8, 3, 8, 3),
        Margin = new Thickness(0, 0, 10, 0),
        Child = _statusBadge
      };
      leftGroup.Children.Add(pill);

      _modelBtn = MkBtn(_catalog.Active.Label + " v", BgCard, delegate { ShowModelMenu(); });
      _modelBtn.Margin = new Thickness(0, 0, 8, 0);
      leftGroup.Children.Add(_modelBtn);

      _modeBtn = MkBtn("mode: " + _client.ActiveMode + " v", BgCard, delegate { ShowModeMenu(); });
      _modeBtn.Margin = new Thickness(0, 0, 8, 0);
      leftGroup.Children.Add(_modeBtn);

      DockPanel.SetDock(leftGroup, Dock.Left);
      bar.Children.Add(leftGroup);

      StackPanel rightGroup = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
      rightGroup.Children.Add(MkBtn("Connect RPC", BgAccent, delegate { _client.Connect(_harnessPath, null); RefreshTopBadges(); }));
      rightGroup.Children.Add(MkBtn("AlienTouch UI", BgCard, delegate { _showRight = true; _rightTab = "AlienTouch"; ApplyAgulLayout((int)ActualWidth); RefreshRightPane(); }));
      rightGroup.Children.Add(MkBtn("Palette (Ctrl+K)", BgCard, delegate { TogglePalette(); }));
      rightGroup.Children.Add(MkBtn("Right", BgCard, delegate { _showRight = !_showRight; ApplyAgulLayout((int)ActualWidth); }));
      DockPanel.SetDock(rightGroup, Dock.Right);
      bar.Children.Add(rightGroup);

      return new Border
      {
        Background = BgSidebar,
        BorderBrush = BorderBrushSubtle,
        BorderThickness = new Thickness(0, 0, 0, 1),
        Child = bar
      };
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
      string[] slashes = new string[] { "/verify", "/goal", "/fork", "/cost", "/graph" };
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
      Border compCard = new Border
      {
        Background = BgSidebar,
        BorderBrush = BorderBrushSubtle,
        BorderThickness = new Thickness(0, 1, 0, 0),
        Child = composerWrap
      };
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
        Background = BgSidebar,
        BorderBrush = BgAccent,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(10),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Top,
        Margin = new Thickness(0, 72, 0, 0),
        Child = box
      };
      return new Border
      {
        Background = new SolidColorBrush(Color.FromArgb(170, 8, 10, 14)),
        Visibility = Visibility.Collapsed,
        Child = card
      };
    }

    private void PopulatePalette()
    {
      _paletteList.Children.Clear();
      string q = (_paletteSearch.Text ?? "").Trim().ToLowerInvariant();
      string[][] items = new string[][] {
        new string[] { "New Session (Ctrl+N)", "new_session" },
        new string[] { "Fork Current Thread", "fork_session" },
        new string[] { "Run Repo Maintainer Dry-Run Self-Audit", "maint_audit" },
        new string[] { "Open AlienTouch Generated WPF Canvas", "touch_ui" },
        new string[] { "Toggle Left Sidebar (Ctrl+B)", "toggle_left" },
        new string[] { "Toggle Right Dock (Ctrl+J)", "toggle_right" },
        new string[] { "Connect / Reconnect alien-harness RPC", "connect_rpc" }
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
          else if (act == "maint_audit") { _showRight = true; _rightTab = "Maintainer"; _maintainer.RunDryRunSelfAudit(); RefreshAll(); }
          else if (act == "touch_ui") { _showRight = true; _rightTab = "AlienTouch"; ApplyAgulLayout((int)ActualWidth); RefreshRightPane(); }
          else if (act == "toggle_left") { _showLeft = !_showLeft; ApplyAgulLayout((int)ActualWidth); }
          else if (act == "toggle_right") { _showRight = !_showRight; ApplyAgulLayout((int)ActualWidth); }
          else if (act == "connect_rpc") { _client.Connect(_harnessPath, null); RefreshTopBadges(); }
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
      int w = totalWidth > 100 ? totalWidth : 1380;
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

    private void SendCurrentPrompt()
    {
      string txt = _promptBox.Text;
      if (string.IsNullOrWhiteSpace(txt)) return;
      _promptBox.Text = "";
      _client.SendPrompt(txt);
    }

    private void StartNewSession()
    {
      ADESessionItem s = _sessions.CreateNewSession("Session " + (_sessions.Sessions.Count + 1), _workspace, _catalog.Active.Label, "", "new-session");
      LoadSessionMessagesIntoClient(s);
      RefreshAll();
    }

    private void ForkActiveSession()
    {
      ADESessionItem cur = _sessions.Current;
      ADESessionItem forked = _sessions.ForkSession(cur != null ? cur.Id : "", null, null);
      LoadSessionMessagesIntoClient(forked);
      RefreshAll();
    }

    private void LoadSessionMessagesIntoClient(ADESessionItem sess)
    {
      _client.Messages.Clear();
      if (sess != null)
      {
        for (int i = 0; i < sess.Messages.Count; i++) _client.Messages.Add(sess.Messages[i]);
      }
      RefreshChat();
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
      bool candleLive = ModelCatalogStore.IsLoopbackPortListening("127.0.0.1", 18461);
      _statusBadge.Text = (_kernel.IsPureAlienActive ? "AGUL Pure-Alien (28 ops)" : "AGUL Fallback") +
        " | RPC: " + (_client.Connected ? "Connected" : "Standby") +
        " | Candle: " + (candleLive ? "Online" : "Idle");
      if (LastLayout != null)
      {
        _layoutBadge.Text = "AGUL solve_layout: L=" + LastLayout.LeftWidth + " C=" + LastLayout.CenterWidth +
          " R=" + LastLayout.RightWidth + " | Panes=" + AgulSurfaceCatalog.Panes.Length +
          " | Target=" + AgulSurfaceCatalog.AppTarget;
      }
      _usageBadge.Text = "Tokens in=" + _client.TotalInputTokens + " out=" + _client.TotalOutputTokens +
        " | Cache=" + _client.CacheHitPct + "% | Vitals=" + _maintainer.VitalsScore + " (" + _maintainer.VerdictStatus + ")";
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
          _client.Provider = p.Provider;
          _client.ModelId = p.Model;
          _client.ApiBase = p.ApiBase;
          _client.ApiDialect = p.ApiDialect;
          _client.ApiKeyEnv = p.ApiKeyEnv;
          _modelBtn.Content = p.Label + " v";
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
      string[] modes = new string[] { "plan", "act", "architect", "review" };
      for (int i = 0; i < modes.Length; i++)
      {
        string m = modes[i];
        MenuItem mi = new MenuItem { Header = m };
        mi.Click += delegate
        {
          _client.ActiveMode = m;
          _modeBtn.Content = "mode: " + m + " v";
          RefreshTopBadges();
        };
        menu.Items.Add(mi);
      }
      menu.PlacementTarget = _modeBtn;
      menu.IsOpen = true;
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
        WrapPanel actions = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        actions.Children.Add(MkBtn("+ New Session", BgAccent, delegate { StartNewSession(); }));
        actions.Children.Add(MkBtn("Fork Thread", BgCard, delegate { ForkActiveSession(); }));
        _leftContent.Children.Add(actions);
        for (int i = 0; i < _sessions.Sessions.Count; i++)
        {
          ADESessionItem s = _sessions.Sessions[i];
          bool active = s.Id == _sessions.SelectedSessionId;
          StackPanel card = new StackPanel();
          card.Children.Add(new TextBlock { Text = s.Title, FontWeight = FontWeights.SemiBold, Foreground = FgPrimary, FontSize = 12, TextWrapping = TextWrapping.Wrap });
          string meta = s.Id + " | " + s.MessageCount + " msgs";
          if (!string.IsNullOrEmpty(s.ParentSessionId)) meta += " | forked from " + s.ParentSessionId;
          card.Children.Add(new TextBlock { Text = meta, Foreground = FgMuted, FontSize = 10, TextWrapping = TextWrapping.Wrap });
          Border bd = MkCard(card, active ? BgAccent : BorderBrushSubtle);
          string capturedId = s.Id;
          bd.MouseLeftButtonUp += delegate
          {
            _sessions.SelectSession(capturedId);
            LoadSessionMessagesIntoClient(_sessions.Current);
          };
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
          new string[] { "files", "left | core" },
          new string[] { "sessions", "left | core" },
          new string[] { "chat", "center | core" },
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
      _chatStack.Children.Clear();
      for (int i = 0; i < _client.Messages.Count; i++)
      {
        ADEChatMsg m = _client.Messages[i];
        StackPanel body = new StackPanel();
        string hdr = m.Role.ToUpperInvariant();
        if (!string.IsNullOrEmpty(m.ModelLabel)) hdr += " | " + m.ModelLabel;
        if (m.TurnCachePct > 0) hdr += " | cache " + m.TurnCachePct + "%";
        body.Children.Add(new TextBlock { Text = hdr, FontSize = 10, FontWeight = FontWeights.Bold, Foreground = FgMuted, Margin = new Thickness(0, 0, 0, 4) });
        if (!string.IsNullOrEmpty(m.Reasoning))
        {
          body.Children.Add(new TextBlock { Text = "Thinking: " + m.Reasoning, FontSize = 11, FontStyle = FontStyles.Italic, Foreground = FgMuted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) });
        }
        body.Children.Add(new TextBlock { Text = m.Content, FontSize = 13, Foreground = FgPrimary, TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrEmpty(m.ToolSummary))
        {
          body.Children.Add(new TextBlock { Text = "Tools: " + m.ToolSummary, FontSize = 10, Foreground = FgMuted, Margin = new Thickness(0, 6, 0, 0) });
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

      if (_client.PendingApproval != null)
      {
        StackPanel ap = new StackPanel();
        ap.Children.Add(new TextBlock { Text = "Approval Guard: " + _client.PendingApproval.Tool + " - " + _client.PendingApproval.Summary, FontWeight = FontWeights.Bold, Foreground = FgPrimary, TextWrapping = TextWrapping.Wrap });
        WrapPanel btns = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        btns.Children.Add(MkBtn("Approve", BgGreen, delegate { _client.DecideApproval(true); }));
        btns.Children.Add(MkBtn("Deny", BgRed, delegate { _client.DecideApproval(false); }));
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

    private void RefreshRightPane()
    {
      _rightTabsBar.Children.Clear();
      string[] rNames = new string[] { "Maintainer", "AlienTouch", "Diff", "RPC" };
      for (int i = 0; i < rNames.Length; i++)
      {
        string tabName = rNames[i];
        _rightTabsBar.Children.Add(MkBtn(tabName, _rightTab == tabName ? BgAccent : BgCard, delegate { _rightTab = tabName; RefreshRightPane(); }));
      }
      _rightContent.Children.Clear();
      if (_rightTab == "Maintainer")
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
          mCard.Children.Add(new TextBlock { Text = _maintainer.LastAuditOutput, FontFamily = new FontFamily("Consolas"), FontSize = 10, Foreground = FgPrimary, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) });
        }
        _rightContent.Children.Add(MkCard(mCard, BgGreen));

        StackPanel surf = new StackPanel();
        surf.Children.Add(new TextBlock { Text = "AGUL Surface Spec (" + AgulSurfaceCatalog.AppTarget + ")", FontSize = 12, FontWeight = FontWeights.Bold, Foreground = FgPrimary, Margin = new Thickness(0, 0, 0, 4) });
        surf.Children.Add(new TextBlock { Text = "Panes: " + AgulSurfaceCatalog.Panes.Length + " | Keybinds: " + AgulSurfaceCatalog.KeyBindings.Length + " | Zero Node/TS", FontSize = 11, Foreground = FgMuted });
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
        sp.Children.Add(new TextBlock { Text = "Git Diff (AGUL diff_stats): files=" + ds.Files + " +" + ds.Added + " -" + ds.Removed, FontWeight = FontWeights.Bold, Foreground = FgPrimary, FontSize = 12, Margin = new Thickness(0, 0, 0, 6) });
        sp.Children.Add(new TextBlock { Text = string.IsNullOrEmpty(diffText) ? "(working tree clean)" : (diffText.Length > 4000 ? diffText.Substring(0, 4000) + "\n..." : diffText), FontFamily = new FontFamily("Consolas"), FontSize = 10, Foreground = FgMuted, TextWrapping = TextWrapping.Wrap });
        _rightContent.Children.Add(MkCard(sp, BorderBrushSubtle));
      }
      else
      {
        StackPanel sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = "Live RPC & Kernel Trace", FontWeight = FontWeights.Bold, Foreground = FgPrimary, FontSize = 12, Margin = new Thickness(0, 0, 0, 6) });
        for (int i = 0; i < _client.RpcLog.Count; i++)
        {
          sp.Children.Add(new TextBlock { Text = _client.RpcLog[i], FontFamily = new FontFamily("Consolas"), FontSize = 10, Foreground = FgMuted, TextWrapping = TextWrapping.Wrap });
        }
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
        Background = BgCard,
        BorderBrush = border,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(10),
        Margin = new Thickness(0, 0, 0, 8),
        Child = body
      };
    }

    private static Button MkBtn(string label, Brush bg, Action onClick)
    {
      Button b = new Button
      {
        Content = label,
        Background = bg,
        Foreground = FgPrimary,
        BorderThickness = new Thickness(0),
        Padding = new Thickness(10, 5, 10, 5),
        Margin = new Thickness(0, 0, 6, 4),
        FontSize = 11,
        FontWeight = FontWeights.SemiBold,
        Cursor = Cursors.Hand
      };
      b.Click += delegate { if (onClick != null) onClick(); };
      return b;
    }
  }
}
