// windows/AlienHarnessADE/AgulDesktopKernel.cs -- Persistent Pure-Alien AGUL JSONL bridge (C# 5).
// Mirrors macos/AlienHarnessADE/Sources/AlienHarnessADE/AgulDesktopBridge.swift on Windows x64.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace AlienHarnessADE
{
  public sealed class AgulConnectPlan
  {
    public bool LiveLlmEnabled;
    public bool Writable;
    public List<string> Args;
    public AgulConnectPlan() { Args = new List<string>(); }
  }

  public sealed class AgulPromptRoute
  {
    public string Action;
    public string Message;
    public string Objective;
  }

  public sealed class AgulLayoutResult
  {
    public bool Valid;
    public int LeftWidth;
    public int CenterWidth;
    public int RightWidth;
  }

  public sealed class AgulGuardVerdict
  {
    public string Decision;
    public string Risk;
    public string RuleId;
    public string Reason;
  }

  public sealed class AgulSessionPlan
  {
    public string Mode;
    public string ParentId;
    public string SessionId;
    public string RpcPrelude;
  }

  public sealed class AgulMaintVerdict
  {
    public string Verdict;
    public string Code;
    public int DeltaBps;
    public bool RatchetOk;
  }

  public sealed class AgulDiffStats
  {
    public int Files;
    public int Added;
    public int Removed;
  }

  public sealed class AgulUiSurfaceVerdict
  {
    public bool Valid;
    public string Code;
    public string MaxRisk;
    public bool RequiresConfirm;
  }

  public sealed class AgulUiActionCheck
  {
    public bool Allowed;
    public string Code;
    public string Risk;
    public string Envelope;
  }

  public sealed class AgulDesktopKernel : IDisposable
  {
    private readonly object _sync = new object();
    private readonly string _binaryPath;
    private Process _proc;
    private StreamWriter _stdin;
    private StreamReader _stdout;
    private int _reqCounter;
    private bool _active;

    public AgulDesktopKernel(string workspacePath, string explicitPath)
    {
      _binaryPath = LocateBinary(workspacePath, explicitPath);
      if (!string.IsNullOrEmpty(_binaryPath))
      {
        lock (_sync)
        {
          StartLockedIfNeeded();
        }
      }
    }

    public bool IsPureAlienActive
    {
      get { lock (_sync) { return _active; } }
    }

    public string BinaryPath
    {
      get { return _binaryPath ?? ""; }
    }

    public static string LocateBinary(string workspacePath, string explicitPath)
    {
      List<string> cands = new List<string>();
      if (!string.IsNullOrEmpty(explicitPath)) cands.Add(explicitPath);
      string envBin = Environment.GetEnvironmentVariable("AGUL_KERNEL_BIN");
      if (!string.IsNullOrEmpty(envBin)) cands.Add(envBin);
      string exeDir = AppDomain.CurrentDomain.BaseDirectory;
      if (!string.IsNullOrEmpty(exeDir))
      {
        cands.Add(Path.Combine(exeDir, "alien-harness-desktop.exe"));
        cands.Add(Path.Combine(exeDir, "build", "alien-harness-desktop.exe"));
      }
      if (!string.IsNullOrEmpty(workspacePath))
      {
        cands.Add(Path.Combine(workspacePath, "build", "alien-harness-desktop.exe"));
      }
      cands.Add(Path.Combine(Environment.CurrentDirectory, "build", "alien-harness-desktop.exe"));
      for (int i = 0; i < cands.Count; i++)
      {
        if (!string.IsNullOrEmpty(cands[i]) && File.Exists(cands[i])) return cands[i];
      }
      return null;
    }

    public void Dispose()
    {
      lock (_sync) { ShutdownLocked(); }
    }

    private void ShutdownLocked()
    {
      _active = false;
      try { if (_stdin != null) _stdin.Close(); } catch { }
      try { if (_stdout != null) _stdout.Close(); } catch { }
      try
      {
        if (_proc != null && !_proc.HasExited) _proc.Kill();
      }
      catch { }
      try { if (_proc != null) _proc.Dispose(); } catch { }
      _stdin = null;
      _stdout = null;
      _proc = null;
    }

    private void StartLockedIfNeeded()
    {
      if (_proc != null && !_proc.HasExited && _active) return;
      if (string.IsNullOrEmpty(_binaryPath) || !File.Exists(_binaryPath))
      {
        _active = false;
        return;
      }
      ShutdownLocked();
      try
      {
        try { Console.InputEncoding = new UTF8Encoding(false); } catch { }
        ProcessStartInfo psi = new ProcessStartInfo();
        psi.FileName = _binaryPath;
        psi.Arguments = "--serve-kernel";
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        psi.RedirectStandardInput = true;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.StandardOutputEncoding = Encoding.UTF8;
        psi.StandardErrorEncoding = Encoding.UTF8;
        Process p = new Process();
        p.StartInfo = psi;
        p.Start();
        _proc = p;
        _stdin = new StreamWriter(p.StandardInput.BaseStream, new UTF8Encoding(false));
        _stdin.AutoFlush = true;
        _stdout = p.StandardOutput;
        Dictionary<string, object> req = new Dictionary<string, object>();
        req["op"] = "ping";
        Dictionary<string, object> pong = CallRawLocked(req);
        if (pong != null && JsonLite.GetBool(pong, "ok", false) &&
            JsonLite.GetStr(pong, "engine", "") == "agul-desktop-pure-alien")
        {
          _active = true;
        }
        else
        {
          ShutdownLocked();
        }
      }
      catch
      {
        ShutdownLocked();
      }
    }

    private Dictionary<string, object> CallRawLocked(Dictionary<string, object> payload)
    {
      if (_stdin == null || _stdout == null || _proc == null || _proc.HasExited) return null;
      _reqCounter++;
      payload["id"] = _reqCounter.ToString();
      string line = JsonLite.Stringify(payload);
      try
      {
        _stdin.Write(line + "\n");
        _stdin.Flush();
        string resp = _stdout.ReadLine();
        if (string.IsNullOrEmpty(resp)) return null;
        return JsonLite.ParseObject(resp);
      }
      catch
      {
        return null;
      }
    }

    public Dictionary<string, object> Call(Dictionary<string, object> payload)
    {
      lock (_sync)
      {
        StartLockedIfNeeded();
        if (!_active) return null;
        Dictionary<string, object> r = CallRawLocked(payload);
        if (r != null) return r;
        ShutdownLocked();
        StartLockedIfNeeded();
        if (!_active) return null;
        return CallRawLocked(payload);
      }
    }

    public AgulLayoutResult SolveLayout(int width, int leftWidth, int rightWidth, bool showLeft, bool showRight)
    {
      Dictionary<string, object> req = new Dictionary<string, object>();
      req["op"] = "solve_layout";
      req["width"] = width;
      req["leftWidth"] = leftWidth;
      req["rightWidth"] = rightWidth;
      req["showLeft"] = showLeft;
      req["showRight"] = showRight;
      Dictionary<string, object> r = Call(req);
      if (r != null && JsonLite.GetBool(r, "ok", false))
      {
        AgulLayoutResult res = new AgulLayoutResult();
        res.Valid = JsonLite.GetBool(r, "valid", true);
        res.LeftWidth = JsonLite.GetInt(r, "leftWidth", leftWidth);
        res.CenterWidth = JsonLite.GetInt(r, "centerWidth", 500);
        res.RightWidth = JsonLite.GetInt(r, "rightWidth", rightWidth);
        return res;
      }
      int tw = Math.Max(960, width);
      int lw = showLeft ? Math.Min(360, Math.Max(220, leftWidth)) : 0;
      int rw = showRight ? Math.Min(440, Math.Max(260, rightWidth)) : 0;
      int divs = ((showLeft ? 1 : 0) + (showRight ? 1 : 0)) * 5;
      int rawC = tw - lw - rw - divs;
      AgulLayoutResult fb = new AgulLayoutResult();
      fb.Valid = rawC >= 360;
      fb.LeftWidth = lw;
      fb.CenterWidth = Math.Max(360, rawC);
      fb.RightWidth = rw;
      return fb;
    }

    public AgulConnectPlan PlanConnect(
      string provider, string model, string apiBase, string apiDialect,
      string apiKeyEnv, bool hasKey, string mode, string workspace,
      bool allowBash, string sandboxMode, bool sandboxNetAllow, string skillsDir, bool allowWebFetch)
    {
      Dictionary<string, object> req = new Dictionary<string, object>();
      req["op"] = "plan_connect";
      req["provider"] = provider;
      req["model"] = model;
      req["apiBase"] = apiBase;
      req["apiDialect"] = apiDialect;
      req["apiKeyEnv"] = apiKeyEnv;
      req["hasKey"] = hasKey;
      req["mode"] = mode;
      req["workspace"] = workspace;
      req["allowBash"] = allowBash;
      req["sandboxMode"] = sandboxMode;
      req["sandboxNetAllow"] = sandboxNetAllow;
      req["skillsDir"] = skillsDir;
      req["allowWebFetch"] = allowWebFetch;
      Dictionary<string, object> r = Call(req);
      AgulConnectPlan plan = new AgulConnectPlan();
      if (r != null && JsonLite.GetBool(r, "ok", false))
      {
        plan.LiveLlmEnabled = JsonLite.GetBool(r, "liveLlmEnabled", false);
        plan.Writable = JsonLite.GetBool(r, "writable", false);
        List<object> arr = JsonLite.GetList(r, "args");
        if (arr != null)
        {
          for (int i = 0; i < arr.Count; i++) plan.Args.Add(Convert.ToString(arr[i]));
        }
        return plan;
      }
      bool isLocal = provider == "alien-candle" || provider == "ollama";
      string wireProv = provider == "alien-candle" ? "openai" : provider;
      plan.LiveLlmEnabled = hasKey || isLocal;
      plan.Writable = mode == "act" || mode == "architect";
      plan.Args.Add("--mode"); plan.Args.Add("rpc");
      plan.Args.Add("--no-session");
      plan.Args.Add("--provider"); plan.Args.Add(wireProv);
      plan.Args.Add("--model"); plan.Args.Add(model);
      plan.Args.Add("--workspace"); plan.Args.Add(workspace);
      if (plan.LiveLlmEnabled)
      {
        plan.Args.Add("--live-llm");
        if (!string.IsNullOrEmpty(apiBase)) { plan.Args.Add("--api-base"); plan.Args.Add(apiBase); }
      }
      if (plan.Writable) plan.Args.Add("--allow-write");
      return plan;
    }

    public AgulPromptRoute RoutePrompt(string prompt, bool liveLlmEnabled, string workspace, int goalRound, int goalMaxRounds)
    {
      Dictionary<string, object> req = new Dictionary<string, object>();
      req["op"] = "route_prompt";
      req["prompt"] = prompt;
      req["liveLlmEnabled"] = liveLlmEnabled;
      req["workspace"] = workspace;
      req["goalRound"] = goalRound;
      req["goalMaxRounds"] = goalMaxRounds;
      Dictionary<string, object> r = Call(req);
      AgulPromptRoute rt = new AgulPromptRoute();
      if (r != null && JsonLite.GetBool(r, "ok", false))
      {
        rt.Action = JsonLite.GetStr(r, "action", "send-live-prompt");
        rt.Message = JsonLite.GetStr(r, "message", prompt);
        rt.Objective = JsonLite.GetStr(r, "objective", "");
        return rt;
      }
      rt.Action = liveLlmEnabled ? "send-live-prompt" : "missing-key";
      rt.Message = prompt;
      rt.Objective = "";
      return rt;
    }

    public string MaskSecrets(string text)
    {
      Dictionary<string, object> req = new Dictionary<string, object>();
      req["op"] = "mask_secrets";
      req["text"] = text ?? "";
      Dictionary<string, object> r = Call(req);
      if (r != null && JsonLite.GetBool(r, "ok", false))
        return JsonLite.GetStr(r, "text", text ?? "");
      return text ?? "";
    }

    public int ComputeCacheHitPct(int inputTokens, int cacheReadTokens)
    {
      Dictionary<string, object> req = new Dictionary<string, object>();
      req["op"] = "usage_calc";
      req["inputTokens"] = inputTokens;
      req["cacheReadTokens"] = cacheReadTokens;
      Dictionary<string, object> r = Call(req);
      if (r != null && JsonLite.GetBool(r, "ok", false))
        return JsonLite.GetInt(r, "cacheHitPct", 0);
      int tot = inputTokens + cacheReadTokens;
      return tot > 0 ? (cacheReadTokens * 100) / tot : 0;
    }

    public bool SchedValidate(string id, string title, string cron, string prompt, bool enabled, int intervalSec, string sessionMode, out string reason)
    {
      Dictionary<string, object> req = new Dictionary<string, object>();
      req["op"] = "sched_validate";
      req["schedId"] = id;
      req["title"] = title;
      req["cron"] = cron;
      req["prompt"] = prompt;
      req["enabled"] = enabled;
      req["intervalSec"] = intervalSec;
      req["sessionMode"] = string.IsNullOrEmpty(sessionMode) ? "fork-from-thread" : sessionMode;
      Dictionary<string, object> r = Call(req);
      if (r != null && JsonLite.GetBool(r, "ok", false))
      {
        reason = JsonLite.GetStr(r, "reason", "");
        return JsonLite.GetBool(r, "valid", false);
      }
      reason = "fallback validation";
      return !string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(title) && !string.IsNullOrEmpty(prompt);
    }

    public bool SchedDue(bool enabled, int lastRun, int intervalSec, int nowSec)
    {
      Dictionary<string, object> req = new Dictionary<string, object>();
      req["op"] = "sched_due";
      req["enabled"] = enabled;
      req["lastRun"] = lastRun;
      req["intervalSec"] = intervalSec;
      req["nowSec"] = nowSec;
      Dictionary<string, object> r = Call(req);
      if (r != null && JsonLite.GetBool(r, "ok", false))
        return JsonLite.GetBool(r, "due", false);
      return enabled && intervalSec > 0 && (nowSec - lastRun) >= intervalSec;
    }

    public AgulSessionPlan SchedPlanSession(string schedId, string sessionMode, string currentSessionId, int nowSec)
    {
      Dictionary<string, object> req = new Dictionary<string, object>();
      req["op"] = "sched_plan_session";
      req["schedId"] = schedId ?? "sched";
      req["sessionMode"] = sessionMode ?? "fork-from-thread";
      req["currentSessionId"] = currentSessionId ?? "";
      req["nowSec"] = nowSec;
      Dictionary<string, object> r = Call(req);
      AgulSessionPlan pl = new AgulSessionPlan();
      if (r != null && JsonLite.GetBool(r, "ok", false))
      {
        pl.Mode = JsonLite.GetStr(r, "mode", "new-session");
        pl.ParentId = JsonLite.GetStr(r, "parentId", "");
        pl.SessionId = JsonLite.GetStr(r, "sessionId", "sess-" + nowSec);
        pl.RpcPrelude = JsonLite.GetStr(r, "rpcPrelude", "");
        return pl;
      }
      if (sessionMode == "fork-from-thread" && !string.IsNullOrEmpty(currentSessionId))
      {
        pl.Mode = "fork-from-thread";
        pl.ParentId = currentSessionId;
        pl.SessionId = "fork-" + schedId + "-" + nowSec;
        pl.RpcPrelude = "/fork " + pl.SessionId;
      }
      else if (sessionMode == "current-thread")
      {
        pl.Mode = "current-thread";
        pl.ParentId = currentSessionId ?? "";
        pl.SessionId = currentSessionId ?? "";
        pl.RpcPrelude = "";
      }
      else
      {
        pl.Mode = "new-session";
        pl.ParentId = "";
        pl.SessionId = "sess-" + schedId + "-" + nowSec;
        pl.RpcPrelude = "/reset";
      }
      return pl;
    }

    public AgulDiffStats DiffStats(string diffText)
    {
      Dictionary<string, object> req = new Dictionary<string, object>();
      req["op"] = "diff_stats";
      req["diff"] = diffText ?? "";
      Dictionary<string, object> r = Call(req);
      AgulDiffStats ds = new AgulDiffStats();
      if (r != null && JsonLite.GetBool(r, "ok", false))
      {
        ds.Files = JsonLite.GetInt(r, "files", 0);
        ds.Added = JsonLite.GetInt(r, "added", 0);
        ds.Removed = JsonLite.GetInt(r, "removed", 0);
      }
      return ds;
    }

    public bool MaintPolicyAllowed(string forkRepo, string upstreamRepo, string targetRepo, bool isWrite, bool dryRun)
    {
      Dictionary<string, object> req = new Dictionary<string, object>();
      req["op"] = "maint_policy";
      req["forkRepo"] = forkRepo;
      req["upstreamRepo"] = upstreamRepo;
      req["targetRepo"] = targetRepo;
      req["isWrite"] = isWrite;
      req["dryRun"] = dryRun;
      Dictionary<string, object> r = Call(req);
      if (r != null && JsonLite.GetBool(r, "ok", false))
        return JsonLite.GetBool(r, "allowed", false);
      return !(isWrite && targetRepo == upstreamRepo);
    }

    public AgulMaintVerdict MaintVerdict(int prevBps, int currBps, int pitBps, int unviable)
    {
      Dictionary<string, object> req = new Dictionary<string, object>();
      req["op"] = "maint_verdict";
      req["prevBps"] = prevBps;
      req["currBps"] = currBps;
      req["pitBps"] = pitBps;
      req["unviable"] = unviable;
      Dictionary<string, object> r = Call(req);
      AgulMaintVerdict mv = new AgulMaintVerdict();
      if (r != null && JsonLite.GetBool(r, "ok", false))
      {
        mv.Verdict = JsonLite.GetStr(r, "verdict", "warn");
        mv.Code = JsonLite.GetStr(r, "code", "");
        mv.DeltaBps = JsonLite.GetInt(r, "deltaBps", 0);
        mv.RatchetOk = JsonLite.GetBool(r, "ratchetOk", false);
        return mv;
      }
      mv.Verdict = (currBps >= prevBps && pitBps >= 9000 && unviable == 0) ? "pass" : "block";
      mv.DeltaBps = currBps - prevBps;
      mv.RatchetOk = currBps >= prevBps;
      return mv;
    }

    public Dictionary<string, object> SurfaceSpec(string target)
    {
      Dictionary<string, object> req = new Dictionary<string, object>();
      req["op"] = "surface_spec";
      req["target"] = target;
      return Call(req);
    }

    public Dictionary<string, object> DevMemVerdict(int peakBytes, int limitBytes, int rc)
    {
      Dictionary<string, object> req = new Dictionary<string, object>();
      req["op"] = "dev_mem_verdict";
      req["peak"] = peakBytes;
      req["limit"] = limitBytes;
      req["rc"] = rc;
      return Call(req);
    }

    public Dictionary<string, object> DevComplexityVerdict(int cyc0, int cyc1, int loop0, int loop1, int loc0, int loc1, bool isTest)
    {
      Dictionary<string, object> req = new Dictionary<string, object>();
      req["op"] = "dev_complexity_verdict";
      req["cyc0"] = cyc0; req["cyc1"] = cyc1;
      req["loop0"] = loop0; req["loop1"] = loop1;
      req["loc0"] = loc0; req["loc1"] = loc1;
      req["test"] = isTest ? 1 : 0;
      return Call(req);
    }

    public AgulUiSurfaceVerdict UiValidateSurface(string surfaceId, string title, string slot, int componentCount, int maxDepth, bool hasExecAction)
    {
      Dictionary<string, object> req = new Dictionary<string, object>();
      req["op"] = "ui_validate_surface";
      req["surfaceId"] = surfaceId ?? "";
      req["title"] = title ?? "";
      req["slot"] = string.IsNullOrEmpty(slot) ? "inline" : slot;
      req["componentCount"] = componentCount;
      req["maxDepth"] = maxDepth;
      req["hasExecAction"] = hasExecAction;
      Dictionary<string, object> r = Call(req);
      AgulUiSurfaceVerdict v = new AgulUiSurfaceVerdict();
      if (r != null && JsonLite.GetBool(r, "ok", false))
      {
        v.Valid = JsonLite.GetBool(r, "valid", false);
        v.Code = JsonLite.GetStr(r, "code", "unknown");
        v.MaxRisk = JsonLite.GetStr(r, "maxRisk", "high");
        v.RequiresConfirm = JsonLite.GetBool(r, "requiresConfirm", true);
        return v;
      }
      bool ok = !string.IsNullOrEmpty(surfaceId) && !string.IsNullOrEmpty(title) &&
                componentCount >= 1 && componentCount <= 64 && maxDepth >= 1 && maxDepth <= 6 &&
                (slot == "inline" || slot == "right-dock" || slot == "both");
      v.Valid = ok;
      v.Code = ok ? (hasExecAction ? "surface-ok-confirm-exec" : "surface-ok") : "fallback-invalid";
      v.MaxRisk = hasExecAction ? "high" : "low";
      v.RequiresConfirm = hasExecAction || !ok;
      return v;
    }

    public bool UiValidateKind(string kind, string fieldType)
    {
      Dictionary<string, object> req = new Dictionary<string, object>();
      req["op"] = "ui_validate_kind";
      req["kind"] = kind ?? "";
      req["fieldType"] = fieldType ?? "";
      Dictionary<string, object> r = Call(req);
      if (r != null && JsonLite.GetBool(r, "ok", false))
      {
        return JsonLite.GetBool(r, "kindValid", false) && JsonLite.GetBool(r, "fieldValid", false);
      }
      return kind == "card" || kind == "markdown" || kind == "kpi_row" || kind == "table" ||
             kind == "form" || kind == "field" || kind == "tabs" || kind == "progress" ||
             kind == "code" || kind == "checklist" || kind == "action_bar";
    }

    public AgulUiActionCheck UiFormatEvent(string surfaceId, string actionId, string actionKind, bool confirmed, string payload)
    {
      Dictionary<string, object> req = new Dictionary<string, object>();
      req["op"] = "ui_format_event";
      req["surfaceId"] = surfaceId ?? "";
      req["actionId"] = actionId ?? "";
      req["actionKind"] = string.IsNullOrEmpty(actionKind) ? "emit_event" : actionKind;
      req["confirmed"] = confirmed;
      req["payload"] = payload ?? "{}";
      Dictionary<string, object> r = Call(req);
      AgulUiActionCheck ac = new AgulUiActionCheck();
      if (r != null && JsonLite.GetBool(r, "ok", false))
      {
        ac.Allowed = JsonLite.GetBool(r, "allowed", false);
        ac.Code = JsonLite.GetStr(r, "code", "denied");
        ac.Risk = JsonLite.GetStr(r, "risk", "high");
        ac.Envelope = JsonLite.GetStr(r, "envelope", "");
        return ac;
      }
      bool high = actionKind == "exec_command";
      ac.Allowed = !(high && !confirmed);
      ac.Code = ac.Allowed ? "action-allowed" : "confirmation-required";
      ac.Risk = high ? "high" : "low";
      ac.Envelope = ac.Allowed ? ("[UI_EVENT surface=\"" + surfaceId + "\" action=\"" + actionId + "\" kind=\"" + actionKind + "\"] " + (payload ?? "{}")) : "";
      return ac;
    }
  }
}
