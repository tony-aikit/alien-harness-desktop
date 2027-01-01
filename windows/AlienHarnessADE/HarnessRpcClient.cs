// windows/AlienHarnessADE/HarnessRpcClient.cs -- Multi-session live alien-harness --mode rpc JSONL client & pool (C# 5).
// Supports per-session isolated RPC processes, rich tool-call descriptions/outputs, and Tool-First steering.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace AlienHarnessADE
{
  public sealed class ADEToolCallStep
  {
    public string Id;
    public string Name;
    public string Description;
    public string ArgsJson;
    public string Status; // "running", "ok", "error"
    public string Output;
    public bool Expanded;

    public ADEToolCallStep(string id, string name, string description, string argsJson)
    {
      Id = id ?? "";
      Name = name ?? "tool";
      Description = description ?? "";
      ArgsJson = argsJson ?? "{}";
      Status = "running";
      Output = "";
      Expanded = false;
    }
  }

  public sealed class ADEChatMsg
  {
    public string Role;
    public string Content;
    public string Reasoning;
    public string ModelLabel;
    public string ToolSummary;
    public List<ADEToolCallStep> ToolCalls;
    public double TurnCostUsd;
    public int TurnCachePct;
    public bool IsStreaming;
    public DateTime Timestamp;

    public ADEChatMsg(string role, string content)
    {
      Role = role;
      Content = content ?? "";
      Reasoning = "";
      ModelLabel = "";
      ToolSummary = "";
      ToolCalls = new List<ADEToolCallStep>();
      Timestamp = DateTime.Now;
    }
  }

  public sealed class ADEApprovalItem
  {
    public string Id;
    public string Tool;
    public string Summary;
    public string Status;
  }

  public sealed class HarnessRpcClient : IDisposable
  {
    public static readonly string[][] BuiltinToolsCatalog = new string[][] {
      new string[] { "read", "Read workspace text file with 1-based line numbers", "path, offset?, limit?" },
      new string[] { "grep", "Search workspace files for substring matches", "pattern, path?, ignore_case?, limit?" },
      new string[] { "find", "Find workspace files by glob (* / **) or substring", "pattern, path?, limit?" },
      new string[] { "bash", "Run bounded shell command in workspace allowlist env", "command, timeout?" },
      new string[] { "edit", "Replace one unique substring atomically in a file (act/architect)", "path, old_text, new_text" },
      new string[] { "write", "Create/overwrite workspace file (use .alien-harness/ui/<id>.json to hot-load live AGUL Dynamic UI)", "path, content" },
      new string[] { "recall_memory", "Hybrid BM25 + vector search over embedded AlienDB memory", "query, limit?" },
      new string[] { "spawn_subagent", "Spawn supervised child worker actor/process in local fleet", "name, role?, command?" },
      new string[] { "send_message", "Send durable blackboard message to another worker", "to, body, from?" },
      new string[] { "list_subagents", "List supervised workers and lifecycle states", "(none)" },
      new string[] { "stop_subagent", "Stop a running supervised child worker by name", "name" }
    };

    private readonly AgulDesktopKernel _kernel;
    private readonly Action<Action> _dispatchUi;
    private readonly object _writeLock = new object();
    private Process _proc;
    private StreamWriter _stdin;
    private int _reqCounter;
    private bool _expectingNewBubble;

    public string ClientKey;
    public bool Connected;
    public bool LiveLlmEnabled;
    public bool Busy;
    public bool PreferToolCalls;
    public bool NeedsHistoryHydration;
    public string SessionId;
    public string WorkspacePath;
    public string Provider;
    public string ModelId;
    public string ApiBase;
    public string ApiDialect;
    public string ApiKeyEnv;
    public string ActiveMode;
    public string LastError;
    public int TotalInputTokens;
    public int TotalOutputTokens;
    public int TotalCacheReadTokens;
    public int CacheHitPct;
    public double TotalCostUsd;
    public ADEApprovalItem PendingApproval;
    public readonly List<ADEChatMsg> Messages;
    public readonly List<string> RpcLog;
    public readonly List<string> Commands;
    public event Action StateChanged;

    public HarnessRpcClient(string workspacePath, AgulDesktopKernel kernel, Action<Action> dispatchUi)
    {
      ClientKey = "default";
      WorkspacePath = workspacePath;
      _kernel = kernel;
      _dispatchUi = dispatchUi ?? delegate(Action a) { a(); };
      PreferToolCalls = true;
      SessionId = "disconnected";
      Provider = "alien-candle";
      ModelId = "muse-ember-1.1";
      ApiBase = "http://127.0.0.1:18461/v1";
      ApiDialect = "openai";
      ApiKeyEnv = "ALIEN_CANDLE_API_KEY";
      ActiveMode = "act";
      LastError = "";
      Messages = new List<ADEChatMsg>();
      RpcLog = new List<string>();
      Commands = new List<string>();
    }

    public static string LocateHarnessBinary(string workspacePath, string explicitPath)
    {
      List<string> cands = new List<string>();
      if (!string.IsNullOrEmpty(explicitPath)) cands.Add(explicitPath);
      string envBin = Environment.GetEnvironmentVariable("HARNESS_BIN");
      if (!string.IsNullOrEmpty(envBin)) cands.Add(envBin);
      try
      {
        string userCfg = Path.Combine(
          Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
          ".config", "alien-harness-desktop", "config.json");
        if (File.Exists(userCfg))
        {
          Dictionary<string, object> obj = JsonLite.ParseObject(File.ReadAllText(userCfg, Encoding.UTF8));
          string cfgHarness = JsonLite.GetStr(obj, "harnessPath", "");
          if (!string.IsNullOrEmpty(cfgHarness)) cands.Add(cfgHarness);
        }
      }
      catch { }
      string exeDir = AppDomain.CurrentDomain.BaseDirectory;
      if (!string.IsNullOrEmpty(exeDir))
      {
        cands.Add(Path.Combine(exeDir, "alien-harness.exe"));
        cands.Add(Path.Combine(exeDir, "harness-rpc.exe"));
      }
      if (!string.IsNullOrEmpty(workspacePath))
      {
        cands.Add(Path.Combine(workspacePath, "build", "alien-harness.exe"));
        cands.Add(Path.Combine(workspacePath, "build", "harness-rpc.exe"));
      }
      string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
      string[] dirs = pathEnv.Split(';');
      for (int i = 0; i < dirs.Length; i++)
      {
        string d = dirs[i].Trim();
        if (string.IsNullOrEmpty(d)) continue;
        cands.Add(Path.Combine(d, "alien-harness.exe"));
        cands.Add(Path.Combine(d, "harness-rpc.exe"));
      }
      for (int i = 0; i < cands.Count; i++)
      {
        if (!string.IsNullOrEmpty(cands[i]) && File.Exists(cands[i])) return cands[i];
      }
      return null;
    }

    public static string DescribeToolCall(string toolName, Dictionary<string, object> args)
    {
      string tn = (toolName ?? "tool").Trim();
      if (args == null) return "Invoke tool " + tn;
      if (tn == "read")
      {
        string p = JsonLite.GetStr(args, "path", "");
        int off = JsonLite.GetInt(args, "offset", 0);
        int lim = JsonLite.GetInt(args, "limit", 0);
        string range = (off > 0 || lim > 0) ? (" (offset=" + off + ", limit=" + lim + ")") : "";
        return "Read file `" + p + "`" + range;
      }
      if (tn == "grep")
      {
        string pat = JsonLite.GetStr(args, "pattern", "");
        string p = JsonLite.GetStr(args, "path", ".");
        return "Search `" + pat + "` in `" + (string.IsNullOrEmpty(p) ? "." : p) + "`";
      }
      if (tn == "find")
      {
        string pat = JsonLite.GetStr(args, "pattern", "*");
        string p = JsonLite.GetStr(args, "path", ".");
        return "Find files matching `" + pat + "` in `" + (string.IsNullOrEmpty(p) ? "." : p) + "`";
      }
      if (tn == "bash")
      {
        string cmd = JsonLite.GetStr(args, "command", "");
        if (cmd.Length > 100) cmd = cmd.Substring(0, 100) + "...";
        return "Run command: `" + cmd + "`";
      }
      if (tn == "edit")
      {
        return "Edit file `" + JsonLite.GetStr(args, "path", "") + "`";
      }
      if (tn == "write")
      {
        return "Write file `" + JsonLite.GetStr(args, "path", "") + "`";
      }
      if (tn == "recall_memory")
      {
        return "Recall AlienDB memory: `" + JsonLite.GetStr(args, "query", "") + "`";
      }
      if (tn == "spawn_subagent")
      {
        return "Spawn worker `" + JsonLite.GetStr(args, "name", "") + "` (" + JsonLite.GetStr(args, "role", "worker") + ")";
      }
      if (tn == "send_message")
      {
        return "Message worker `" + JsonLite.GetStr(args, "to", "") + "`";
      }
      if (tn == "stop_subagent")
      {
        return "Stop worker `" + JsonLite.GetStr(args, "name", "") + "`";
      }
      string json = JsonLite.Stringify(args);
      if (json.Length > 110) json = json.Substring(0, 110) + "...";
      return "Call " + tn + " " + json;
    }

    public bool Connect(string harnessPath, string apiKeyOverride)
    {
      Disconnect();
      if (string.IsNullOrEmpty(harnessPath) || !File.Exists(harnessPath))
      {
        LastError = "Harness binary not found (set HARNESS_BIN or configure harnessPath in config.json).";
        LogLine("[rpc] " + LastError);
        Notify();
        return false;
      }

      string resolvedKey = ResolveKey(apiKeyOverride);
      AgulConnectPlan plan = _kernel.PlanConnect(
        Provider, ModelId, ApiBase, ApiDialect, ApiKeyEnv,
        !string.IsNullOrEmpty(resolvedKey), ActiveMode, WorkspacePath,
        true, "auto", false, "", true);

      LiveLlmEnabled = plan.LiveLlmEnabled;
      try
      {
        try { Console.InputEncoding = new UTF8Encoding(false); } catch { }
        ProcessStartInfo psi = new ProcessStartInfo();
        psi.FileName = harnessPath;
        psi.Arguments = JoinArgs(plan.Args);
        psi.WorkingDirectory = WorkspacePath;
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        psi.RedirectStandardInput = true;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.StandardOutputEncoding = Encoding.UTF8;
        psi.StandardErrorEncoding = Encoding.UTF8;
        if (LiveLlmEnabled && !string.IsNullOrEmpty(ApiKeyEnv))
        {
          psi.EnvironmentVariables[ApiKeyEnv] = string.IsNullOrEmpty(resolvedKey) ? "alien-candle-local" : resolvedKey;
        }
        if (Provider == "alien-candle" && string.IsNullOrEmpty(psi.EnvironmentVariables["OPENAI_API_KEY"]))
        {
          psi.EnvironmentVariables["OPENAI_API_KEY"] = "alien-candle-local";
        }
        Process p = new Process();
        p.StartInfo = psi;
        p.EnableRaisingEvents = true;
        p.Exited += delegate
        {
          int code = 0;
          try { code = p.ExitCode; } catch { }
          _dispatchUi(delegate
          {
            if (_proc == p)
            {
              Connected = false;
              Busy = false;
              LogLine("[rpc:" + ClientKey + "] exited status=" + code);
              Notify();
            }
          });
        };
        p.Start();
        _proc = p;
        _stdin = new StreamWriter(p.StandardInput.BaseStream, new UTF8Encoding(false));
        _stdin.AutoFlush = true;
        Connected = true;
        LastError = "";
        LogLine("[rpc:" + ClientKey + "] connected pid=" + p.Id + " model=" + Provider + "/" + ModelId + " mode=" + ActiveMode);

        Thread outThread = new Thread(delegate() { ReadStreamLoop(p, p.StandardOutput, false); });
        outThread.IsBackground = true;
        outThread.Start();

        Thread errThread = new Thread(delegate() { ReadStreamLoop(p, p.StandardError, true); });
        errThread.IsBackground = true;
        errThread.Start();

        SendCommand("get_state", null);
        SendCommand("get_commands", null);
        Notify();
        return true;
      }
      catch (Exception ex)
      {
        LastError = "Failed to launch harness: " + ex.Message;
        Connected = false;
        LiveLlmEnabled = false;
        LogLine("[rpc:error] " + LastError);
        Notify();
        return false;
      }
    }

    public void Disconnect()
    {
      Process oldProc = _proc;
      StreamWriter oldIn = _stdin;
      _proc = null;
      _stdin = null;
      Connected = false;
      Busy = false;
      try { if (oldIn != null) oldIn.Close(); } catch { }
      try { if (oldProc != null && !oldProc.HasExited) oldProc.Kill(); } catch { }
      try { if (oldProc != null) oldProc.Dispose(); } catch { }
    }

    public void Dispose() { Disconnect(); }

    public void SendCommand(string type, Dictionary<string, object> extra)
    {
      Dictionary<string, object> payload = new Dictionary<string, object>();
      lock (_writeLock)
      {
        _reqCounter++;
        payload["id"] = _reqCounter.ToString();
        payload["type"] = type;
        if (extra != null)
        {
          foreach (KeyValuePair<string, object> kv in extra) payload[kv.Key] = kv.Value;
        }
        if (_stdin == null) return;
        try
        {
          _stdin.Write(JsonLite.Stringify(payload) + "\n");
          _stdin.Flush();
        }
        catch (Exception ex)
        {
          LastError = "RPC write failed: " + ex.Message;
        }
      }
    }

    public void LoadPriorMessages(List<ADEChatMsg> prior)
    {
      if (prior == null || prior.Count == 0 || Messages.Count > 0) return;
      for (int i = 0; i < prior.Count; i++) Messages.Add(prior[i]);
      NeedsHistoryHydration = true;
      LogLine("[history:" + ClientKey + "] loaded " + Messages.Count + " message(s) into thread");
    }

    private string BuildHistoryHydrationPrefix()
    {
      int priorCount = Messages.Count - 1; // exclude just-appended user turn
      if (priorCount <= 0) return "";
      int start = Math.Max(0, priorCount - 8);
      StringBuilder sb = new StringBuilder();
      sb.Append("<prior_conversation_history>\n");
      int budget = 2200;
      for (int i = start; i < priorCount; i++)
      {
        ADEChatMsg m = Messages[i];
        string txt = (m.Content ?? "").Replace('\r', ' ').Trim();
        if (string.IsNullOrEmpty(txt) && m.ToolCalls.Count > 0)
        {
          txt = "[tool calls: " + m.ToolCalls.Count + "]";
        }
        if (string.IsNullOrEmpty(txt)) continue;
        if (txt.Length > 300) txt = txt.Substring(0, 300) + "...";
        string entry = "[" + m.Role + "]: " + txt + "\n";
        if (sb.Length + entry.Length > budget) break;
        sb.Append(entry);
      }
      sb.Append("</prior_conversation_history>\n\n");
      return sb.ToString();
    }

    public void SendPrompt(string text)
    {
      string trimmed = (text ?? "").Trim();
      if (string.IsNullOrEmpty(trimmed)) return;
      string masked = _kernel.MaskSecrets(trimmed);
      Messages.Add(new ADEChatMsg("user", masked));
      _expectingNewBubble = true;
      AgulPromptRoute route = _kernel.RoutePrompt(trimmed, LiveLlmEnabled, WorkspacePath, 1, 8);
      if (route.Action == "cmd-compact")
      {
        if (Connected) SendCommand("compact", null);
      }
      else if (route.Action == "send-live-prompt" || route.Action == "send-local-slash" || route.Action == "send-live-goal")
      {
        if (!Connected)
        {
          Messages.Add(new ADEChatMsg("assistant", "[offline] Connect alien-harness --mode rpc to execute: " + masked));
        }
        else
        {
          string wireMsg = route.Message;
          if (NeedsHistoryHydration && route.Action != "send-local-slash" && !trimmed.StartsWith("/"))
          {
            string histPrefix = BuildHistoryHydrationPrefix();
            if (!string.IsNullOrEmpty(histPrefix)) wireMsg = histPrefix + wireMsg;
            NeedsHistoryHydration = false;
          }
          if (PreferToolCalls && route.Action != "send-local-slash" && !trimmed.StartsWith("/"))
          {
            wireMsg = "[Tool-First] Prefer calling workspace tools (read, grep, find, bash) to verify real files instead of only chatting, and briefly describe each tool call before running it. Always pass workspace-relative paths (e.g. '.', 'AGENTS.md', 'src/plugins'), never absolute Windows drive paths. Once tool results answer the request, stop calling tools and give your final answer.\n\n" + wireMsg;
          }
          Dictionary<string, object> ex = new Dictionary<string, object>();
          ex["message"] = wireMsg;
          SendCommand("prompt", ex);
        }
      }
      else
      {
        Messages.Add(new ADEChatMsg("assistant", "Live LLM requires an API key or local alien-candle server (" + Provider + "/" + ModelId + ")."));
      }
      Notify();
    }

    public void SendScheduledPrompt(AgulSessionPlan plan, string taskTitle, string prompt)
    {
      string banner = "[schedule:" + plan.Mode + "] " + taskTitle + " -> session=" + plan.SessionId;
      if (!string.IsNullOrEmpty(plan.ParentId) && plan.Mode == "fork-from-thread")
        banner += " (forked from " + plan.ParentId + ")";
      Messages.Add(new ADEChatMsg("system", banner));
      LogLine(banner);
      if (Connected && !string.IsNullOrEmpty(plan.RpcPrelude))
      {
        Dictionary<string, object> pre = new Dictionary<string, object>();
        pre["message"] = plan.RpcPrelude;
        SendCommand("prompt", pre);
      }
      SendPrompt(prompt);
    }

    public void DecideApproval(bool approve)
    {
      if (PendingApproval == null) return;
      PendingApproval.Status = approve ? "approved" : "denied";
      LogLine("[approval] " + PendingApproval.Id + " -> " + PendingApproval.Status);
      PendingApproval = null;
      Notify();
    }

    public int TotalToolCallCount()
    {
      int total = 0;
      for (int i = 0; i < Messages.Count; i++) total += Messages[i].ToolCalls.Count;
      return total;
    }

    private string ResolveKey(string overrideKey)
    {
      if (!string.IsNullOrEmpty(overrideKey)) return overrideKey.Trim();
      if (!string.IsNullOrEmpty(ApiKeyEnv))
      {
        string v = Environment.GetEnvironmentVariable(ApiKeyEnv);
        if (!string.IsNullOrEmpty(v)) return v.Trim();
      }
      if (Provider == "alien-candle") return "alien-candle-local";
      if (Provider == "ollama") return "ollama-local";
      return "";
    }

    private void ReadStreamLoop(Process owner, StreamReader reader, bool isStderr)
    {
      try
      {
        string line;
        while ((line = reader.ReadLine()) != null)
        {
          string captured = line;
          _dispatchUi(delegate
          {
            if (_proc != owner) return;
            if (isStderr)
            {
              string m = _kernel.MaskSecrets(captured).Trim();
              if (!string.IsNullOrEmpty(m)) { LastError = m; LogLine("[rpc:stderr] " + m); Notify(); }
            }
            else
            {
              HandleStdoutLine(captured);
            }
          });
        }
      }
      catch { }
    }

    private void HandleStdoutLine(string line)
    {
      string trimmed = (line ?? "").Trim();
      if (string.IsNullOrEmpty(trimmed)) return;
      Dictionary<string, object> obj = JsonLite.ParseObject(trimmed);
      if (obj == null) { LogLine("[rpc:invalid] non-JSON line ignored"); Notify(); return; }
      string type = JsonLite.GetStr(obj, "type", "");
      if (type == "response")
      {
        HandleResponse(obj);
      }
      else if (type == "agent_start" || type == "turn_start")
      {
        Busy = true;
      }
      else if (type == "agent_settled")
      {
        Busy = false;
      }
      else if (type == "message_start")
      {
        Dictionary<string, object> msg = JsonLite.GetDict(obj, "message");
        if (msg != null && JsonLite.GetStr(msg, "role", "") == "assistant") _expectingNewBubble = true;
      }
      else if (type == "message_update")
      {
        Dictionary<string, object> ame = JsonLite.GetDict(obj, "assistantMessageEvent");
        if (ame != null)
        {
          string kind = JsonLite.GetStr(ame, "type", "");
          string delta = _kernel.MaskSecrets(JsonLite.GetStr(ame, "delta", ""));
          if (kind == "text_delta") AppendAssistantDelta(delta, false);
          else if (kind == "thinking_delta") AppendAssistantDelta(delta, true);
        }
      }
      else if (type == "tool_execution_start")
      {
        string tn = JsonLite.GetStr(obj, "toolName", "tool");
        string cid = JsonLite.GetStr(obj, "toolCallId", tn + "-" + RpcLog.Count);
        Dictionary<string, object> argsObj = JsonLite.GetDict(obj, "args");
        string argsJson = argsObj != null ? _kernel.MaskSecrets(JsonLite.Stringify(argsObj)) : "{}";
        string desc = _kernel.MaskSecrets(DescribeToolCall(tn, argsObj));
        LogLine("[tool_start] " + tn + " :: " + desc);
        ADEToolCallStep step = new ADEToolCallStep(cid, tn, desc, argsJson);
        ADEChatMsg target = EnsureAssistantBubble();
        target.ToolCalls.Add(step);
        target.ToolSummary += (target.ToolSummary.Length > 0 ? " | " : "") + tn;
        target.IsStreaming = true;
      }
      else if (type == "tool_execution_end")
      {
        string tn = JsonLite.GetStr(obj, "toolName", "tool");
        string cid = JsonLite.GetStr(obj, "toolCallId", "");
        bool isErr = JsonLite.GetBool(obj, "isError", false);
        string outText = ExtractToolResultText(obj);
        LogLine("[tool_end] " + tn + " status=" + (isErr ? "error" : "ok") + " bytes=" + outText.Length);
        ADEChatMsg target = LastAssistantBubble();
        if (target != null)
        {
          ADEToolCallStep match = null;
          for (int i = target.ToolCalls.Count - 1; i >= 0; i--)
          {
            ADEToolCallStep s = target.ToolCalls[i];
            if ((!string.IsNullOrEmpty(cid) && s.Id == cid) || (match == null && s.Name == tn && s.Status == "running"))
            {
              match = s;
              if (!string.IsNullOrEmpty(cid) && s.Id == cid) break;
            }
          }
          if (match != null)
          {
            match.Status = isErr ? "error" : "ok";
            match.Output = outText;
          }
        }
      }
      else if (type == "approval_request")
      {
        ADEApprovalItem item = new ADEApprovalItem();
        item.Id = JsonLite.GetStr(obj, "id", Guid.NewGuid().ToString("N"));
        item.Tool = JsonLite.GetStr(obj, "toolName", "exec");
        item.Summary = _kernel.MaskSecrets(JsonLite.GetStr(obj, "summary", "Tool execution requires approval"));
        item.Status = "pending";
        PendingApproval = item;
      }
      else if (type == "turn_end" || type == "agent_end")
      {
        Busy = false;
        Dictionary<string, object> msg = JsonLite.GetDict(obj, "message");
        Dictionary<string, object> usage = JsonLite.GetDict(msg, "usage");
        if (usage != null)
        {
          int inTok = JsonLite.GetInt(usage, "input", 0);
          int outTok = JsonLite.GetInt(usage, "output", 0);
          int cacheR = JsonLite.GetInt(usage, "cacheRead", 0);
          Dictionary<string, object> costObj = JsonLite.GetDict(usage, "cost");
          double turnCost = JsonLite.GetDouble(costObj, "total", 0.0);
          TotalInputTokens += inTok;
          TotalOutputTokens += outTok;
          TotalCacheReadTokens += cacheR;
          TotalCostUsd += turnCost;
          int turnCache = _kernel.ComputeCacheHitPct(inTok, cacheR);
          CacheHitPct = _kernel.ComputeCacheHitPct(TotalInputTokens, TotalCacheReadTokens);
          ADEChatMsg last = LastAssistantBubble();
          if (last != null)
          {
            last.IsStreaming = false;
            last.TurnCostUsd = turnCost;
            last.TurnCachePct = turnCache;
            if (string.IsNullOrEmpty(last.ModelLabel)) last.ModelLabel = Provider + "/" + ModelId;
          }
          LogLine("[turn_end] in=" + inTok + " out=" + outTok + " cache=" + turnCache + "%");
        }
      }
      Notify();
    }

    private string ExtractToolResultText(Dictionary<string, object> obj)
    {
      Dictionary<string, object> resObj = JsonLite.GetDict(obj, "result");
      if (resObj == null) return "";
      List<object> arr = JsonLite.GetList(resObj, "content");
      if (arr != null)
      {
        StringBuilder sb = new StringBuilder();
        for (int i = 0; i < arr.Count; i++)
        {
          Dictionary<string, object> part = arr[i] as Dictionary<string, object>;
          if (part != null)
          {
            string txt = JsonLite.GetStr(part, "text", "");
            if (!string.IsNullOrEmpty(txt))
            {
              if (sb.Length > 0) sb.Append('\n');
              sb.Append(txt);
            }
          }
        }
        string raw = _kernel.MaskSecrets(sb.ToString());
        return raw.Length > 2400 ? (raw.Substring(0, 2400) + "\n...[truncated]") : raw;
      }
      string fallback = _kernel.MaskSecrets(JsonLite.Stringify(resObj));
      return fallback.Length > 2400 ? (fallback.Substring(0, 2400) + "\n...[truncated]") : fallback;
    }

    private ADEChatMsg LastAssistantBubble()
    {
      if (Messages.Count > 0 && Messages[Messages.Count - 1].Role == "assistant")
        return Messages[Messages.Count - 1];
      return null;
    }

    private ADEChatMsg EnsureAssistantBubble()
    {
      if (!_expectingNewBubble && Messages.Count > 0 && Messages[Messages.Count - 1].Role == "assistant")
        return Messages[Messages.Count - 1];
      _expectingNewBubble = false;
      ADEChatMsg m = new ADEChatMsg("assistant", "");
      m.ModelLabel = Provider + "/" + ModelId;
      m.IsStreaming = true;
      Messages.Add(m);
      return m;
    }

    private void AppendAssistantDelta(string delta, bool isThinking)
    {
      ADEChatMsg target = EnsureAssistantBubble();
      if (isThinking) target.Reasoning += delta;
      else target.Content += delta;
      target.IsStreaming = true;
    }

    private void HandleResponse(Dictionary<string, object> obj)
    {
      string cmd = JsonLite.GetStr(obj, "command", "");
      if (!JsonLite.GetBool(obj, "success", true))
      {
        LastError = _kernel.MaskSecrets(JsonLite.GetStr(obj, "error", "RPC command failed"));
        Busy = false;
        LogLine("[rpc:error] " + cmd + ": " + LastError);
        return;
      }
      Dictionary<string, object> data = JsonLite.GetDict(obj, "data");
      if (data == null) return;
      if (cmd == "get_state")
      {
        SessionId = JsonLite.GetStr(data, "sessionId", SessionId);
        LogLine("[rpc:state:" + ClientKey + "] session=" + SessionId + " model=" + Provider + "/" + ModelId);
      }
      else if (cmd == "get_commands")
      {
        List<object> arr = JsonLite.GetList(data, "commands");
        Commands.Clear();
        if (arr != null)
        {
          for (int i = 0; i < arr.Count; i++)
          {
            Dictionary<string, object> item = arr[i] as Dictionary<string, object>;
            if (item != null)
            {
              string nm = JsonLite.GetStr(item, "name", "");
              if (!string.IsNullOrEmpty(nm)) Commands.Add("/" + nm);
            }
          }
          LogLine("[rpc:commands:" + ClientKey + "] loaded " + Commands.Count + " commands");
        }
      }
    }

    private void LogLine(string s)
    {
      RpcLog.Add(s);
      if (RpcLog.Count > 250) RpcLog.RemoveRange(0, RpcLog.Count - 250);
    }

    private void Notify()
    {
      Action cb = StateChanged;
      if (cb != null) cb();
    }

    private static string JoinArgs(List<string> args)
    {
      StringBuilder sb = new StringBuilder();
      for (int i = 0; i < args.Count; i++)
      {
        if (i > 0) sb.Append(' ');
        string a = args[i] ?? "";
        if (a.Length == 0 || a.IndexOf(' ') >= 0 || a.IndexOf('"') >= 0)
          sb.Append('"').Append(a.Replace("\"", "\\\"")).Append('"');
        else
          sb.Append(a);
      }
      return sb.ToString();
    }
  }

  /// Manages one independent HarnessRpcClient per UI session for true concurrent multi-session isolation.
  public sealed class SessionRpcPool : IDisposable
  {
    private readonly string _workspace;
    private readonly string _harnessPath;
    private readonly AgulDesktopKernel _kernel;
    private readonly Action<Action> _dispatchUi;
    private readonly Dictionary<string, HarnessRpcClient> _clients;
    public bool PreferToolCalls;
    public event Action<string> AnyClientChanged;

    public SessionRpcPool(string workspace, string harnessPath, AgulDesktopKernel kernel, Action<Action> dispatchUi)
    {
      _workspace = workspace;
      _harnessPath = harnessPath;
      _kernel = kernel;
      _dispatchUi = dispatchUi;
      _clients = new Dictionary<string, HarnessRpcClient>(StringComparer.Ordinal);
      PreferToolCalls = true;
    }

    public int ActiveCount { get { return _clients.Count; } }

    public int BusyCount
    {
      get
      {
        int n = 0;
        foreach (HarnessRpcClient c in _clients.Values) { if (c.Busy) n++; }
        return n;
      }
    }

    public HarnessRpcClient TryGet(string sessionId)
    {
      if (string.IsNullOrEmpty(sessionId)) return null;
      HarnessRpcClient c;
      return _clients.TryGetValue(sessionId, out c) ? c : null;
    }

    public HarnessRpcClient GetOrCreate(ADESessionItem sess, ADEProviderPreset preset, string mode, bool autoConnect)
    {
      HarnessRpcClient existing;
      if (_clients.TryGetValue(sess.Id, out existing))
      {
        if (existing.Messages.Count == 0 && sess.Messages.Count > 0)
        {
          existing.LoadPriorMessages(sess.Messages);
        }
        return existing;
      }

      HarnessRpcClient c = new HarnessRpcClient(_workspace, _kernel, _dispatchUi);
      c.ClientKey = sess.Id;
      c.Provider = preset.Provider;
      c.ModelId = preset.Model;
      c.ApiBase = preset.ApiBase;
      c.ApiDialect = preset.ApiDialect;
      c.ApiKeyEnv = preset.ApiKeyEnv;
      c.ActiveMode = string.IsNullOrEmpty(mode) ? "act" : mode;
      c.PreferToolCalls = PreferToolCalls;
      if (sess.Messages.Count > 0) c.LoadPriorMessages(sess.Messages);

      string sid = sess.Id;
      c.StateChanged += delegate
      {
        Action<string> cb = AnyClientChanged;
        if (cb != null) cb(sid);
      };
      _clients[sess.Id] = c;
      if (autoConnect && !string.IsNullOrEmpty(_harnessPath) && File.Exists(_harnessPath))
      {
        c.Connect(_harnessPath, null);
      }
      return c;
    }

    public void SetPreferToolCallsAll(bool prefer)
    {
      PreferToolCalls = prefer;
      foreach (HarnessRpcClient c in _clients.Values) c.PreferToolCalls = prefer;
    }

    public void Close(string sessionId)
    {
      HarnessRpcClient c;
      if (_clients.TryGetValue(sessionId, out c))
      {
        _clients.Remove(sessionId);
        c.Dispose();
      }
    }

    public void Dispose()
    {
      foreach (HarnessRpcClient c in _clients.Values) c.Dispose();
      _clients.Clear();
    }
  }
}
