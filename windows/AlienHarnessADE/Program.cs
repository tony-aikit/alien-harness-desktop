// windows/AlienHarnessADE/Program.cs -- Entrypoint & headless verification smokes for Windows WPF ADE (C# 5).
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows;
using AlienHarnessADE.Generated;

namespace AlienHarnessADE
{
  public static class Program
  {
    private static string FlagValue(string[] args, string flag, string fallback)
    {
      for (int i = 0; i < args.Length - 1; i++)
      {
        if (args[i] == flag) return args[i + 1];
      }
      return fallback;
    }

    private static bool HasFlag(string[] args, string flag)
    {
      for (int i = 0; i < args.Length; i++)
      {
        if (args[i] == flag) return true;
      }
      return false;
    }

    private static int SmokeKernel(string workspace, string kernelPath)
    {
      using (AgulDesktopKernel kernel = new AgulDesktopKernel(workspace, kernelPath))
      {
        if (!kernel.IsPureAlienActive)
        {
          Console.Error.WriteLine("[FAIL] smoke-kernel: Pure-Alien AGUL kernel inactive");
          return 1;
        }
        AgulLayoutResult lay = kernel.SolveLayout(1400, 276, 356, true, true);
        AgulSessionPlan sp = kernel.SchedPlanSession("audit", "fork-from-thread", "sess-main", 1700);
        AgulMaintVerdict mv = kernel.MaintVerdict(2500, 10000, 9397, 0);
        Dictionary<string, object> surf = kernel.SurfaceSpec("alien-touch-windows");
        Dictionary<string, object> devMem = kernel.DevMemVerdict(4194304, 8388608, 0);
        Dictionary<string, object> devCx = kernel.DevComplexityVerdict(4, 6, 1, 1, 40, 55, false);
        AgulUiSurfaceVerdict uiV = kernel.UiValidateSurface("vitals-dash", "Vitals Dashboard", "both", 4, 2, false);
        AgulUiActionCheck uiBlocked = kernel.UiFormatEvent("vitals-dash", "run_cmd", "exec_command", false, "make test");
        bool ok = lay.Valid && lay.CenterWidth >= 360
          && sp.Mode == "fork-from-thread" && sp.RpcPrelude == "/fork fork-audit-1700"
          && mv.Verdict == "pass"
          && surf != null && JsonLite.GetBool(surf, "targetValid", false) && JsonLite.GetInt(surf, "paneCount", 0) == 13
          && devMem != null && JsonLite.GetBool(devMem, "pass", false)
          && devCx != null && JsonLite.GetBool(devCx, "pass", false)
          && uiV.Valid && !uiBlocked.Allowed && uiBlocked.Code == "confirmation-required";
        if (!ok)
        {
          Console.Error.WriteLine("[FAIL] smoke-kernel: invariant check failed prelude=" + sp.RpcPrelude);
          return 1;
        }
        Console.WriteLine("[PASS] win-smoke-kernel: engine=agul-desktop-pure-alien layout=" +
          lay.LeftWidth + "/" + lay.CenterWidth + "/" + lay.RightWidth +
          " sched_fork=" + sp.RpcPrelude + " verdict=" + mv.Verdict);
        return 0;
      }
    }

    private static int SmokeTouch()
    {
      AlienHarnessADETouchStore st = new AlienHarnessADETouchStore();
      if (!st.IsDark || st.GoalPct != 67 || st.CardStatusText != "PENDING")
      {
        Console.Error.WriteLine("[FAIL] win-smoke-touch: bad initial state");
        return 1;
      }
      st.Update(1, null);
      st.Update(3, null);
      st.Update(15, null);
      st.Update(19, null);
      st.Update(18, "audit vitals");
      bool ok = !st.IsDark && st.ModeName == "Act" && st.CardStatusText == "APPROVED" &&
                st.GoalPct == 77 && st.Prompt == "audit vitals" &&
                AgulSurfaceCatalog.AppTarget == "alien-touch-windows" &&
                AgulSurfaceCatalog.Panes.Length == 13 &&
                AgulSurfaceCatalog.ResolveKeybindAction("mod+k") == "palette.toggle";
      if (!ok)
      {
        Console.Error.WriteLine("[FAIL] win-smoke-touch: reducer parity check failed");
        return 1;
      }
      Console.WriteLine("[PASS] win-smoke-touch: target=" + AgulSurfaceCatalog.AppTarget +
        " panes=" + AgulSurfaceCatalog.Panes.Length + " reducer=ok");
      return 0;
    }

    private static int SmokeSchedule(string workspace, string kernelPath)
    {
      string tmpCfg = Path.Combine(Path.GetTempPath(), "ade_win_sched_" + Guid.NewGuid().ToString("N").Substring(0, 6));
      Directory.CreateDirectory(tmpCfg);
      try
      {
        using (AgulDesktopKernel kernel = new AgulDesktopKernel(workspace, kernelPath))
        {
          SessionStore sessions = new SessionStore(workspace, "alien-candle/muse-ember-1.1", tmpCfg);
          string mainId = sessions.Current.Id;
          AutomationStore auto = new AutomationStore(kernel, tmpCfg);
          auto.GetCurrentSessionId = delegate { return sessions.Current.Id; };
          AgulSessionPlan captured = null;
          auto.OnTriggerTask = delegate(ADEScheduleTask task, AgulSessionPlan plan)
          {
            captured = plan;
            if (plan.Mode == "fork-from-thread")
              sessions.ForkSession(plan.ParentId, plan.SessionId, "[Sched] " + task.Title);
            else if (plan.Mode == "new-session")
              sessions.CreateNewSession("[Sched] " + task.Title, workspace, "alien-candle/muse-ember-1.1", "", "new-session");
          };
          AgulSessionPlan p1 = auto.RunNow("repo-maintainer-self-audit");
          bool ok = p1 != null && captured != null && p1.Mode == "fork-from-thread" &&
                    p1.ParentId == mainId && p1.RpcPrelude == ("/fork " + p1.SessionId) &&
                    sessions.Sessions.Count == 2 && sessions.Current.ParentSessionId == mainId;
          if (!ok)
          {
            Console.Error.WriteLine("[FAIL] win-smoke-schedule: fork-from-thread failed");
            return 1;
          }
          string reason;
          bool created = auto.CreateTask("Fresh Check", "0 * * * *", "Run /cost", 3600, "new-session", true, out reason);
          if (!created)
          {
            Console.Error.WriteLine("[FAIL] win-smoke-schedule: create new-session failed: " + reason);
            return 1;
          }
          AgulSessionPlan p2 = auto.RunNow(auto.Tasks[0].Id);
          if (p2 == null || p2.Mode != "new-session" || p2.RpcPrelude != "/reset" || sessions.Sessions.Count != 3)
          {
            Console.Error.WriteLine("[FAIL] win-smoke-schedule: new-session trigger failed");
            return 1;
          }
          Console.WriteLine("[PASS] win-smoke-schedule: fork_from=" + mainId + " -> " + p1.SessionId +
            " (prelude=" + p1.RpcPrelude + "), new_session=" + p2.SessionId + ", total_sessions=" + sessions.Sessions.Count);
          return 0;
        }
      }
      finally
      {
        try { Directory.Delete(tmpCfg, true); } catch { }
      }
    }

    private static int SmokeRpc(string workspace, string kernelPath, string harnessPath)
    {
      string bin = HarnessRpcClient.LocateHarnessBinary(workspace, harnessPath);
      if (string.IsNullOrEmpty(bin))
      {
        Console.Error.WriteLine("[FAIL] win-smoke-rpc: harness binary not found");
        return 1;
      }
      using (AgulDesktopKernel kernel = new AgulDesktopKernel(workspace, kernelPath))
      using (HarnessRpcClient client = new HarnessRpcClient(workspace, kernel, null))
      {
        client.Provider = "alien-candle";
        client.ModelId = "muse-ember-1.1";
        if (!client.Connect(bin, null))
        {
          Console.Error.WriteLine("[FAIL] win-smoke-rpc: connect failed: " + client.LastError);
          return 1;
        }
        int waited = 0;
        while (waited < 5000 && (client.SessionId == "disconnected" || client.Commands.Count == 0))
        {
          Thread.Sleep(50);
          waited += 50;
        }
        if (client.SessionId == "disconnected" || client.Commands.Count == 0)
        {
          Console.Error.WriteLine("[FAIL] win-smoke-rpc: handshake timeout session=" + client.SessionId + " cmds=" + client.Commands.Count);
          return 1;
        }
        Console.WriteLine("[PASS] win-smoke-rpc: session=" + client.SessionId + " cmds=" + client.Commands.Count + " model=" + client.Provider + "/" + client.ModelId);
        return 0;
      }
    }

    private static int SmokeMultiSession(string workspace, string kernelPath, string harnessPath)
    {
      string bin = HarnessRpcClient.LocateHarnessBinary(workspace, harnessPath);
      if (string.IsNullOrEmpty(bin))
      {
        Console.Error.WriteLine("[FAIL] win-smoke-multisession: harness binary not found");
        return 1;
      }
      string tmpCfg = Path.Combine(Path.GetTempPath(), "ade_win_ms_" + Guid.NewGuid().ToString("N").Substring(0, 6));
      Directory.CreateDirectory(tmpCfg);
      try
      {
        using (AgulDesktopKernel kernel = new AgulDesktopKernel(workspace, kernelPath))
        using (SessionRpcPool pool = new SessionRpcPool(workspace, bin, kernel, null))
        {
          ModelCatalogStore catalog = new ModelCatalogStore(workspace);
          SessionStore sessions = new SessionStore(workspace, catalog.Active.Label, tmpCfg);
          ADESessionItem s1 = sessions.Current;
          ADESessionItem s2 = sessions.CreateNewSession("Parallel Session B", workspace, catalog.Active.Label, "", "new-session");
          HarnessRpcClient c1 = pool.GetOrCreate(s1, catalog.Active, catalog.DefaultMode, true);
          HarnessRpcClient c2 = pool.GetOrCreate(s2, catalog.Active, catalog.DefaultMode, true);
          int waited = 0;
          while (waited < 5000 && (c1.SessionId == "disconnected" || c2.SessionId == "disconnected"))
          {
            Thread.Sleep(50);
            waited += 50;
          }
          bool ok = pool.ActiveCount == 2 && c1.Connected && c2.Connected &&
                    c1.ActiveMode == "act" && c2.ActiveMode == "act" &&
                    c1.SessionId != "disconnected" && c2.SessionId != "disconnected" &&
                    c1.SessionId != c2.SessionId;
          if (!ok)
          {
            Console.Error.WriteLine("[FAIL] win-smoke-multisession: s1=" + c1.SessionId + " (" + c1.ActiveMode + ") s2=" + c2.SessionId);
            return 1;
          }
          // Verify tool description helper & persistence round-trip.
          Dictionary<string, object> readArgs = new Dictionary<string, object>();
          readArgs["path"] = "README.md";
          string desc = HarnessRpcClient.DescribeToolCall("read", readArgs);
          if (desc.IndexOf("README.md", StringComparison.Ordinal) < 0)
          {
            Console.Error.WriteLine("[FAIL] win-smoke-multisession: bad tool desc: " + desc);
            return 1;
          }
          Console.WriteLine("[PASS] win-smoke-multisession: pool=2 live distinct sessions (" + c1.SessionId + " != " + c2.SessionId + "), mode=" + c1.ActiveMode + ", tool_desc=\"" + desc + "\"");
          return 0;
        }
      }
      finally
      {
        try { Directory.Delete(tmpCfg, true); } catch { }
      }
    }

    private static int SmokeHistory(string workspace, string kernelPath)
    {
      string tmpCfg = Path.Combine(Path.GetTempPath(), "ade_win_hist_" + Guid.NewGuid().ToString("N").Substring(0, 6));
      Directory.CreateDirectory(tmpCfg);
      try
      {
        using (AgulDesktopKernel kernel = new AgulDesktopKernel(workspace, kernelPath))
        {
          // 1. Default mode must be "act" and AGUL plan_connect must grant --allow-write.
          ModelCatalogStore catalog = new ModelCatalogStore(workspace);
          AgulConnectPlan actPlan = kernel.PlanConnect(
            catalog.Active.Provider, catalog.Active.Model, catalog.Active.ApiBase,
            catalog.Active.ApiDialect, catalog.Active.ApiKeyEnv, true,
            catalog.DefaultMode, workspace, true, "auto", false, "", true);
          bool hasWrite = actPlan.Writable && actPlan.Args.IndexOf("--allow-write") >= 0;
          if (catalog.DefaultMode != "act" || !hasWrite)
          {
            Console.Error.WriteLine("[FAIL] win-smoke-history: expected default mode=act with --allow-write, got " + catalog.DefaultMode);
            return 1;
          }

          // 2. Durable ADE transcript save, empty-overwrite guard, and fresh-store reload.
          SessionStore s1 = new SessionStore(workspace, catalog.Active.Label, tmpCfg);
          string sid = s1.Current.Id;
          List<ADEChatMsg> seed = new List<ADEChatMsg>();
          seed.Add(new ADEChatMsg("user", "Audit src/agul/agul_kernel.aln"));
          ADEChatMsg reply = new ADEChatMsg("assistant", "All 28 AGUL kernel ops passed.");
          ADEToolCallStep tc = new ADEToolCallStep("tc-h1", "read", "Read file `src/agul/agul_kernel.aln`", "{\"path\":\"src/agul/agul_kernel.aln\"}");
          tc.Status = "ok";
          tc.Output = "28 ops";
          reply.ToolCalls.Add(tc);
          seed.Add(reply);
          s1.SyncMessagesForSession(sid, seed);
          // Attempt empty overwrite (regression guard):
          s1.SyncMessagesForSession(sid, new List<ADEChatMsg>());

          SessionStore s2 = new SessionStore(workspace, catalog.Active.Label, tmpCfg);
          ADESessionItem reloaded = s2.FindById(sid);
          if (reloaded == null || reloaded.Messages.Count != 2 || reloaded.Messages[1].ToolCalls.Count != 1)
          {
            Console.Error.WriteLine("[FAIL] win-smoke-history: ADE reload failed count=" + (reloaded != null ? reloaded.Messages.Count : -1));
            return 1;
          }

          // 3. Antigravity transcript.jsonl fixture parsing.
          string agyFixture = Path.Combine(tmpCfg, "agy_transcript.jsonl");
          File.WriteAllText(agyFixture,
            "{\"step_index\":0,\"source\":\"USER_EXPLICIT\",\"type\":\"USER_INPUT\",\"status\":\"DONE\",\"content\":\"<USER_REQUEST>\\nCheck AGUL desktop status\\n</USER_REQUEST><ADDITIONAL_METADATA>ignored\"}\n" +
            "{\"step_index\":1,\"source\":\"MODEL\",\"type\":\"GENERIC\",\"status\":\"DONE\",\"content\":\"raw tool noise\"}\n" +
            "{\"step_index\":2,\"source\":\"MODEL\",\"type\":\"PLANNER_RESPONSE\",\"status\":\"DONE\",\"model\":\"gemini-test\",\"thinking\":\"Inspect kernel\",\"content\":\"Pure-Alien AGUL Desktop is active.\",\"tool_calls\":[{\"name\":\"read\",\"args\":{\"path\":\"Makefile\"}}]}\n",
            new System.Text.UTF8Encoding(false));
          List<ADEChatMsg> agyMsgs = SessionImporter.LoadTranscript(agyFixture, "antigravity", kernel, 40);
          if (agyMsgs.Count != 2 || agyMsgs[0].Content != "Check AGUL desktop status" || agyMsgs[1].ToolCalls.Count != 1)
          {
            Console.Error.WriteLine("[FAIL] win-smoke-history: AGY fixture failed count=" + agyMsgs.Count);
            return 1;
          }

          // 4. Codex rollout JSONL fixture parsing.
          string codexFixture = Path.Combine(tmpCfg, "codex_rollout.jsonl");
          File.WriteAllText(codexFixture,
            "{\"type\":\"session_meta\",\"payload\":{\"session_id\":\"cx-1\",\"cwd\":\".\"}}\n" +
            "{\"type\":\"response_item\",\"payload\":{\"type\":\"message\",\"role\":\"developer\",\"content\":[{\"type\":\"input_text\",\"text\":\"sys prompt\"}]}}\n" +
            "{\"type\":\"response_item\",\"payload\":{\"type\":\"message\",\"role\":\"user\",\"content\":[{\"type\":\"input_text\",\"text\":\"<environment_context><cwd>.</cwd></environment_context>\"}]}}\n" +
            "{\"type\":\"response_item\",\"payload\":{\"type\":\"message\",\"role\":\"user\",\"content\":[{\"type\":\"input_text\",\"text\":\"Run vitals check\"}]}}\n" +
            "{\"type\":\"response_item\",\"payload\":{\"type\":\"message\",\"role\":\"assistant\",\"content\":[{\"type\":\"output_text\",\"text\":\"Vitals scored 10.00 / 10 PASS.\"}]}}\n",
            new System.Text.UTF8Encoding(false));
          List<ADEChatMsg> cxMsgs = SessionImporter.LoadTranscript(codexFixture, "codex", kernel, 40);
          if (cxMsgs.Count != 2 || cxMsgs[0].Content != "Run vitals check" || cxMsgs[1].Role != "assistant")
          {
            Console.Error.WriteLine("[FAIL] win-smoke-history: Codex fixture failed count=" + cxMsgs.Count);
            return 1;
          }

          Console.WriteLine("[PASS] win-smoke-history: default_mode=act (--allow-write), ade_reload=2/2 (empty-wipe guarded), agy_parse=2, codex_parse=2");
          return 0;
        }
      }
      finally
      {
        try { Directory.Delete(tmpCfg, true); } catch { }
      }
    }

    private static int SmokeDynamicUi(string workspace, string kernelPath)
    {
      string tmpWs = Path.Combine(Path.GetTempPath(), "ade_win_dui_" + Guid.NewGuid().ToString("N").Substring(0, 6));
      string uiDir = Path.Combine(Path.Combine(tmpWs, ".alien-harness"), "ui");
      Directory.CreateDirectory(uiDir);
      try
      {
        using (AgulDesktopKernel kernel = new AgulDesktopKernel(workspace, kernelPath))
        {
          // 1. Validate fail-closed kernel checks (bad id, unsupported webview, unconfirmed exec, secret masking).
          AgulUiSurfaceVerdict badId = kernel.UiValidateSurface("../escape", "Bad", "inline", 1, 1, false);
          bool badKind = kernel.UiValidateKind("webview", "");
          AgulUiActionCheck denyExec = kernel.UiFormatEvent("demo-1", "run_it", "exec_command", false, "make test");
          AgulUiActionCheck maskedEv = kernel.UiFormatEvent("demo-1", "send_it", "emit_event", false, "tok=sk-1234567890");
          if (badId.Valid || badKind || denyExec.Allowed || !maskedEv.Allowed || maskedEv.Envelope.IndexOf("[REDACTED]", StringComparison.Ordinal) < 0)
          {
            Console.Error.WriteLine("[FAIL] win-smoke-dynamic-ui: fail-closed kernel gate failed");
            return 1;
          }

          // 2. Inline ```agul-ui``` extraction + parsing.
          string sampleMsg = "Here is your dashboard:\n```agul-ui\n" + DynamicUiEngine.DemoSurfaceJson() + "\n```\nLet me know what to run.";
          InlineUiExtraction ext = DynamicUiEngine.ExtractInlineBlocks(sampleMsg);
          if (ext.UiBlocks.Count != 1 || ext.CleanText.IndexOf("Here is your dashboard", StringComparison.Ordinal) < 0)
          {
            Console.Error.WriteLine("[FAIL] win-smoke-dynamic-ui: inline block extraction failed count=" + ext.UiBlocks.Count);
            return 1;
          }

          // 3. Hot-reload workspace .alien-harness/ui/*.json via DynamicUiStore.
          File.WriteAllText(Path.Combine(uiDir, "repo-control-center.json"), DynamicUiEngine.DemoSurfaceJson(), new System.Text.UTF8Encoding(false));
          using (DynamicUiStore store = new DynamicUiStore(tmpWs, kernel, null))
          {
            if (store.Surfaces.Count != 1 || !store.Surfaces[0].Valid || store.Surfaces[0].Id != "repo-control-center")
            {
              Console.Error.WriteLine("[FAIL] win-smoke-dynamic-ui: workspace hot-reload failed count=" + store.Surfaces.Count);
              return 1;
            }

            // 4. Native WPF visual tree rendering + live state 2-way event dispatch.
            DynamicUiSurface surf = store.Surfaces[0];
            surf.State["target_module"] = "dynamic_ui";
            surf.State["pit_threshold"] = 9600;
            string dispatched = "";
            System.Windows.Controls.Border visual = DynamicUiRenderer.BuildSurfaceVisual(surf, kernel, delegate(string s) { dispatched = s; }, null);
            if (visual == null)
            {
              Console.Error.WriteLine("[FAIL] win-smoke-dynamic-ui: null WPF visual");
              return 1;
            }
            string payload = JsonLite.Stringify(DynamicUiEngine.PublicStateSnapshot(surf.State));
            DynamicUiRenderer.ExecuteAction(surf, "run_audit", "Send Config", "emit_event", "", "", payload, false, kernel, delegate(string s) { dispatched = s; }, null);
            if (dispatched.IndexOf("[UI_EVENT surface=\"repo-control-center\" action=\"run_audit\" kind=\"emit_event\"]", StringComparison.Ordinal) < 0 ||
                dispatched.IndexOf("9600", StringComparison.Ordinal) < 0)
            {
              Console.Error.WriteLine("[FAIL] win-smoke-dynamic-ui: bad dispatched event: " + dispatched);
              return 1;
            }
            Console.WriteLine("[PASS] win-smoke-dynamic-ui: kernel_gate=fail-closed inline_extract=1 hot_reload=1 wpf_render=ok event_2way=ok");
            return 0;
          }
        }
      }
      finally
      {
        try { Directory.Delete(tmpWs, true); } catch { }
      }
    }

    private static int VerifyWindow(string workspace, string kernelPath, string harnessPath, string snapshotPath, string leftTab, string rightTab)
    {
      string tmpCfg = Path.Combine(Path.GetTempPath(), "ade_win_ui_" + Guid.NewGuid().ToString("N").Substring(0, 6));
      Directory.CreateDirectory(tmpCfg);
      try
      {
        Application app = new Application();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        AgulDesktopKernel kernel = new AgulDesktopKernel(workspace, kernelPath);
        ModelCatalogStore catalog = new ModelCatalogStore(workspace);
        SessionStore sessions = new SessionStore(workspace, catalog.Active.Label, tmpCfg);
        AutomationStore auto = new AutomationStore(kernel, tmpCfg);
        RepoMaintainerStore maint = new RepoMaintainerStore(workspace, kernel);
        SessionRpcPool pool = new SessionRpcPool(workspace, harnessPath, kernel, delegate(Action a)
        {
          app.Dispatcher.BeginInvoke(a);
        });
        MainWindow win = new MainWindow(workspace, harnessPath, kernel, pool, sessions, catalog, auto, maint, true, false);
        win.WindowStartupLocation = WindowStartupLocation.Manual;
        win.Left = -3000;
        win.Top = -3000;
        win.ShowInTaskbar = false;
        win.Show();
        win.ApplyAgulLayout(1400);
        win.SelectTabs(leftTab, rightTab);
        if (!string.IsNullOrEmpty(snapshotPath))
        {
          win.RenderSnapshotPng(snapshotPath);
        }
        AgulLayoutResult lay = win.LastLayout;
        win.Close();
        pool.Dispose();
        kernel.Dispose();
        app.Shutdown();
        if (lay == null || !lay.Valid || lay.CenterWidth < 360)
        {
          Console.Error.WriteLine("[FAIL] win-verify-window: AGUL layout invalid");
          return 1;
        }
        Console.WriteLine("[PASS] win-verify-window: 1400x860 AGUL=" + lay.LeftWidth + "/" + lay.CenterWidth + "/" + lay.RightWidth +
          (string.IsNullOrEmpty(snapshotPath) ? "" : (" snapshot=" + snapshotPath)));
        return 0;
      }
      finally
      {
        try { Directory.Delete(tmpCfg, true); } catch { }
      }
    }

    private static string ResolveWorkspaceRoot(string rawPath)
    {
      string p = Path.GetFullPath(string.IsNullOrEmpty(rawPath) ? Environment.CurrentDirectory : rawPath);
      if (File.Exists(Path.Combine(p, "config", "muse_ember_alien_candle.json"))) return p;
      string parent = Path.GetDirectoryName(p);
      if (!string.IsNullOrEmpty(parent) && File.Exists(Path.Combine(parent, "config", "muse_ember_alien_candle.json")))
        return parent;
      string exeDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/');
      string exeParent = Path.GetDirectoryName(exeDir);
      if (!string.IsNullOrEmpty(exeParent) && File.Exists(Path.Combine(exeParent, "config", "muse_ember_alien_candle.json")))
        return exeParent;
      return p;
    }

    [STAThread]
    public static int Main(string[] args)
    {
      try { Console.InputEncoding = new System.Text.UTF8Encoding(false); } catch { }
      string workspace = ResolveWorkspaceRoot(FlagValue(args, "--workspace", ""));
      string kernelPath = FlagValue(args, "--kernel", "");
      string harnessPath = FlagValue(args, "--harness", "");
      string snapshotPath = FlagValue(args, "--snapshot", "");
      string leftTab = FlagValue(args, "--left-tab", "");
      string rightTab = FlagValue(args, "--right-tab", "");

      if (HasFlag(args, "--smoke-kernel")) return SmokeKernel(workspace, kernelPath);
      if (HasFlag(args, "--smoke-touch")) return SmokeTouch();
      if (HasFlag(args, "--smoke-schedule")) return SmokeSchedule(workspace, kernelPath);
      if (HasFlag(args, "--smoke-history")) return SmokeHistory(workspace, kernelPath);
      if (HasFlag(args, "--smoke-dynamic-ui")) return SmokeDynamicUi(workspace, kernelPath);
      if (HasFlag(args, "--smoke-rpc")) return SmokeRpc(workspace, kernelPath, harnessPath);
      if (HasFlag(args, "--smoke-multisession")) return SmokeMultiSession(workspace, kernelPath, harnessPath);
      if (HasFlag(args, "--verify-window")) return VerifyWindow(workspace, kernelPath, harnessPath, snapshotPath, leftTab, rightTab);

      Application app = new Application();
      AgulDesktopKernel kernel = new AgulDesktopKernel(workspace, kernelPath);
      ModelCatalogStore catalog = new ModelCatalogStore(workspace);
      SessionStore sessions = new SessionStore(workspace, catalog.Active.Label, null);
      AutomationStore auto = new AutomationStore(kernel, null);
      RepoMaintainerStore maint = new RepoMaintainerStore(workspace, kernel);
      string resolvedHarness = HarnessRpcClient.LocateHarnessBinary(workspace, harnessPath);
      SessionRpcPool pool = new SessionRpcPool(workspace, resolvedHarness, kernel, delegate(Action a)
      {
        app.Dispatcher.BeginInvoke(a);
      });

      bool demo = HasFlag(args, "--demo-chat");
      MainWindow win = new MainWindow(workspace, resolvedHarness, kernel, pool, sessions, catalog, auto, maint, demo, !string.IsNullOrEmpty(resolvedHarness));
      app.Run(win);
      return 0;
    }
  }
}
