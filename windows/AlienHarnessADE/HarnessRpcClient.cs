// windows/AlienHarnessADE/HarnessRpcClient.cs -- Live alien-harness --mode rpc stdio JSONL client (C# 5).
// Mirrors macos/AlienHarnessADE/Sources/AlienHarnessADE/HarnessRpcClient.swift on Windows x64.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace AlienHarnessADE
{
  public sealed class ADEChatMsg
  {
    public string Role;
    public string Content;
    public string Reasoning;
    public string ModelLabel;
    public string ToolSummary;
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
    private readonly AgulDesktopKernel _kernel;
    private readonly Action<Action> _dispatchUi;
    private readonly object _writeLock = new object();
    private Process _proc;
    private StreamWriter _stdin;
    private int _reqCounter;
    private bool _expectingNewBubble;

    public bool Connected;
    public bool LiveLlmEnabled;
    public bool Busy;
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
      WorkspacePath = workspacePath;
      _kernel = kernel;
      _dispatchUi = dispatchUi ?? delegate(Action a) { a(); };
      SessionId = "disconnected";
      Provider = "alien-candle";
      ModelId = "muse-ember-1.1";
      ApiBase = "http://127.0.0.1:18461/v1";
      ApiDialect = "openai";
      ApiKeyEnv = "ALIEN_CANDLE_API_KEY";
      ActiveMode = "plan";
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

    public bool Connect(string harnessPath, string apiKeyOverride)
    {
      Disconnect();
      if (string.IsNullOrEmpty(harnessPath) || !File.Exists(harnessPath))
      {
        LastError = "Harness binary not found (set HARNESS_BIN or place alien-harness.exe on PATH).";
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
              LogLine("[rpc] exited status=" + code);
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
        LogLine("[rpc] connected pid=" + p.Id + " model=" + Provider + "/" + ModelId + " live=" + LiveLlmEnabled);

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
          Dictionary<string, object> ex = new Dictionary<string, object>();
          ex["message"] = route.Message;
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
      else if (type == "tool_execution_start" || type == "tool_execution_end")
      {
        string tn = JsonLite.GetStr(obj, "toolName", "tool");
        LogLine("[" + type + "] " + tn);
        if (Messages.Count > 0 && Messages[Messages.Count - 1].Role == "assistant")
        {
          Messages[Messages.Count - 1].ToolSummary += (Messages[Messages.Count - 1].ToolSummary.Length > 0 ? " | " : "") + tn;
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
          if (Messages.Count > 0 && Messages[Messages.Count - 1].Role == "assistant")
          {
            ADEChatMsg last = Messages[Messages.Count - 1];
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

    private void AppendAssistantDelta(string delta, bool isThinking)
    {
      if (!_expectingNewBubble && Messages.Count > 0 && Messages[Messages.Count - 1].Role == "assistant")
      {
        ADEChatMsg last = Messages[Messages.Count - 1];
        if (isThinking) last.Reasoning += delta;
        else last.Content += delta;
        last.IsStreaming = true;
      }
      else
      {
        _expectingNewBubble = false;
        ADEChatMsg m = new ADEChatMsg("assistant", isThinking ? "" : delta);
        if (isThinking) m.Reasoning = delta;
        m.ModelLabel = Provider + "/" + ModelId;
        m.IsStreaming = true;
        Messages.Add(m);
      }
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
        LogLine("[rpc:state] session=" + SessionId + " model=" + Provider + "/" + ModelId);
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
          LogLine("[rpc:commands] loaded " + Commands.Count + " commands");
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
}
