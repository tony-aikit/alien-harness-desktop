// windows/AlienHarnessADE/Stores.cs -- Multi-session persistence (with full messages & tool calls),
// Model Catalog (user config.json + repo config), Automation Scheduler, and Repo Maintainer stores (C# 5).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Text;

namespace AlienHarnessADE
{
  public sealed class ADESessionItem
  {
    public string Id;
    public string Title;
    public string Workspace;
    public string Model;
    public string ParentSessionId;
    public string SessionMode;
    public string Source;
    public string OriginPath;
    public bool HasLocalContinuation;
    public int MessageCount;
    public bool Archived;
    public long LastActiveEpoch;
    public List<ADEChatMsg> Messages;
    public ADESessionItem()
    {
      Source = "ade";
      OriginPath = "";
      Messages = new List<ADEChatMsg>();
    }
  }

  public sealed class SessionStore
  {
    public readonly List<ADESessionItem> Sessions;
    public string SelectedSessionId;
    private readonly string _configRoot;
    private readonly string _filePath;
    private readonly string _transcriptsDir;
    public event Action Changed;

    public SessionStore(string workspacePath, string defaultModel, string configRootOverride)
    {
      Sessions = new List<ADESessionItem>();
      _configRoot = string.IsNullOrEmpty(configRootOverride)
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "alien-harness-desktop")
        : configRootOverride;
      _transcriptsDir = Path.Combine(_configRoot, "transcripts");
      try { Directory.CreateDirectory(_configRoot); Directory.CreateDirectory(_transcriptsDir); } catch { }
      _filePath = Path.Combine(_configRoot, "sessions_win.json");
      Load();
      if (Sessions.Count == 0)
      {
        CreateNewSession("Main Workspace Thread", workspacePath, defaultModel, "", "current-thread");
      }
      else
      {
        SelectedSessionId = Sessions[0].Id;
      }
    }

    public ADESessionItem Current
    {
      get { return FindById(SelectedSessionId) ?? (Sessions.Count > 0 ? Sessions[0] : null); }
    }

    public ADESessionItem FindById(string id)
    {
      for (int i = 0; i < Sessions.Count; i++)
      {
        if (Sessions[i].Id == id) return Sessions[i];
      }
      return null;
    }

    public ADESessionItem CreateNewSession(string title, string workspace, string model, string parentId, string mode)
    {
      ADESessionItem s = new ADESessionItem();
      s.Id = "sess-" + Guid.NewGuid().ToString("N").Substring(0, 6);
      s.Title = string.IsNullOrEmpty(title) ? "New Session" : title;
      s.Workspace = workspace ?? "";
      s.Model = model ?? "alien-candle/muse-ember-1.1";
      s.ParentSessionId = parentId ?? "";
      s.SessionMode = mode ?? "new-session";
      s.Source = "ade";
      s.OriginPath = LocalTranscriptPath(s.Id);
      s.LastActiveEpoch = NowEpoch();
      Sessions.Insert(0, s);
      SelectedSessionId = s.Id;
      Save();
      Notify();
      return s;
    }

    public ADESessionItem ForkSession(string sourceId, string customId, string titleOverride)
    {
      ADESessionItem src = FindById(sourceId) ?? Current;
      if (src == null) return CreateNewSession(titleOverride ?? "Forked Session", "", "alien-candle/muse-ember-1.1", "", "new-session");
      ADESessionItem forked = new ADESessionItem();
      forked.Id = string.IsNullOrEmpty(customId) ? ("fork-" + Guid.NewGuid().ToString("N").Substring(0, 6)) : customId;
      forked.Title = string.IsNullOrEmpty(titleOverride) ? (src.Title + " (Fork)") : titleOverride;
      forked.Workspace = src.Workspace;
      forked.Model = src.Model;
      forked.ParentSessionId = src.Id;
      forked.SessionMode = "fork-from-thread";
      forked.Source = "ade";
      forked.OriginPath = LocalTranscriptPath(forked.Id);
      forked.LastActiveEpoch = NowEpoch();
      for (int i = 0; i < src.Messages.Count; i++)
      {
        ADEChatMsg m = src.Messages[i];
        ADEChatMsg copy = new ADEChatMsg(m.Role, m.Content);
        copy.Reasoning = m.Reasoning;
        copy.ModelLabel = m.ModelLabel;
        copy.ToolSummary = m.ToolSummary;
        copy.TurnCachePct = m.TurnCachePct;
        for (int j = 0; j < m.ToolCalls.Count; j++)
        {
          ADEToolCallStep tc = m.ToolCalls[j];
          ADEToolCallStep tcCopy = new ADEToolCallStep(tc.Id, tc.Name, tc.Description, tc.ArgsJson);
          tcCopy.Status = tc.Status;
          tcCopy.Output = tc.Output;
          copy.ToolCalls.Add(tcCopy);
        }
        forked.Messages.Add(copy);
      }
      forked.MessageCount = forked.Messages.Count;
      if (forked.Messages.Count > 0) SessionImporter.SaveAdeTranscript(forked.OriginPath, forked.Messages);
      Sessions.Insert(0, forked);
      SelectedSessionId = forked.Id;
      Save();
      Notify();
      return forked;
    }

    public bool DeleteSession(string id)
    {
      if (Sessions.Count <= 1) return false;
      int idx = -1;
      for (int i = 0; i < Sessions.Count; i++) { if (Sessions[i].Id == id) { idx = i; break; } }
      if (idx < 0) return false;
      Sessions.RemoveAt(idx);
      if (SelectedSessionId == id && Sessions.Count > 0) SelectedSessionId = Sessions[0].Id;
      Save();
      Notify();
      return true;
    }

    public void SyncMessagesForSession(string sessionId, List<ADEChatMsg> msgs)
    {
      ADESessionItem item = FindById(sessionId);
      if (item == null || msgs == null) return;
      // Never wipe saved or on-disk transcript history with an unhydrated empty client buffer.
      if (msgs.Count == 0 && (item.Messages.Count > 0 || (!string.IsNullOrEmpty(item.OriginPath) && File.Exists(item.OriginPath))))
      {
        return;
      }
      if (msgs.Count == 0) return;
      item.Messages.Clear();
      for (int i = 0; i < msgs.Count; i++) item.Messages.Add(msgs[i]);
      item.MessageCount = item.Messages.Count;
      item.LastActiveEpoch = NowEpoch();
      item.HasLocalContinuation = true;
      string localPath = LocalTranscriptPath(item.Id);
      if (item.Source == "ade") item.OriginPath = localPath;
      SessionImporter.SaveAdeTranscript(localPath, item.Messages);
      Save();
    }

    public bool EnsureMessagesLoaded(ADESessionItem item, AgulDesktopKernel kernel, int maxMessages)
    {
      if (item == null) return false;
      if (item.Messages.Count > 0) return true;
      string localPath = LocalTranscriptPath(item.Id);
      List<ADEChatMsg> loaded = null;
      if (File.Exists(localPath))
      {
        loaded = SessionImporter.LoadTranscript(localPath, "ade", kernel, maxMessages);
      }
      if ((loaded == null || loaded.Count == 0) && !string.IsNullOrEmpty(item.OriginPath) && File.Exists(item.OriginPath))
      {
        loaded = SessionImporter.LoadTranscript(item.OriginPath, item.Source, kernel, maxMessages);
      }
      if (loaded != null && loaded.Count > 0)
      {
        item.Messages.Clear();
        for (int i = 0; i < loaded.Count; i++) item.Messages.Add(loaded[i]);
        item.MessageCount = item.Messages.Count;
        return true;
      }
      return false;
    }

    public int ImportExternalSessions(string workspacePath, int maxPerSource)
    {
      List<ADESessionItem> scanned = SessionImporter.ScanAll(workspacePath, _configRoot, maxPerSource);
      HashSet<string> existingIds = new HashSet<string>(StringComparer.Ordinal);
      HashSet<string> existingPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
      for (int i = 0; i < Sessions.Count; i++)
      {
        existingIds.Add(Sessions[i].Id);
        if (!string.IsNullOrEmpty(Sessions[i].OriginPath)) existingPaths.Add(Sessions[i].OriginPath);
      }
      int added = 0;
      for (int i = 0; i < scanned.Count; i++)
      {
        ADESessionItem s = scanned[i];
        if (existingIds.Contains(s.Id)) continue;
        if (!string.IsNullOrEmpty(s.OriginPath) && existingPaths.Contains(s.OriginPath)) continue;
        Sessions.Add(s);
        existingIds.Add(s.Id);
        if (!string.IsNullOrEmpty(s.OriginPath)) existingPaths.Add(s.OriginPath);
        added++;
      }
      if (added > 0) Notify();
      return added;
    }

    public string LocalTranscriptPath(string sessionId)
    {
      string safe = (sessionId ?? "session").Replace('\\', '_').Replace('/', '_').Replace(':', '_');
      return Path.Combine(_transcriptsDir, safe + ".jsonl");
    }

    public void SelectSession(string id)
    {
      if (FindById(id) == null) return;
      SelectedSessionId = id;
      Notify();
    }

    public void Save()
    {
      try
      {
        List<object> arr = new List<object>();
        for (int i = 0; i < Sessions.Count; i++)
        {
          ADESessionItem s = Sessions[i];
          if (s.Source != "ade" && !s.HasLocalContinuation) continue;
          Dictionary<string, object> d = new Dictionary<string, object>();
          d["id"] = s.Id;
          d["title"] = s.Title;
          d["workspace"] = s.Workspace;
          d["model"] = s.Model;
          d["parentSessionId"] = s.ParentSessionId;
          d["sessionMode"] = s.SessionMode;
          d["source"] = s.Source;
          d["originPath"] = s.OriginPath;
          d["hasLocalContinuation"] = s.HasLocalContinuation;
          d["messageCount"] = s.MessageCount;
          d["archived"] = s.Archived;
          d["lastActiveEpoch"] = s.LastActiveEpoch;
          List<object> mArr = new List<object>();
          int start = Math.Max(0, s.Messages.Count - 60);
          for (int k = start; k < s.Messages.Count; k++)
          {
            ADEChatMsg m = s.Messages[k];
            Dictionary<string, object> md = new Dictionary<string, object>();
            md["role"] = m.Role;
            md["content"] = m.Content;
            md["reasoning"] = m.Reasoning;
            md["modelLabel"] = m.ModelLabel;
            md["toolSummary"] = m.ToolSummary;
            md["turnCachePct"] = m.TurnCachePct;
            List<object> tArr = new List<object>();
            for (int j = 0; j < m.ToolCalls.Count; j++)
            {
              ADEToolCallStep tc = m.ToolCalls[j];
              Dictionary<string, object> td = new Dictionary<string, object>();
              td["id"] = tc.Id;
              td["name"] = tc.Name;
              td["description"] = tc.Description;
              td["argsJson"] = tc.ArgsJson;
              td["status"] = tc.Status;
              td["output"] = tc.Output.Length > 1000 ? tc.Output.Substring(0, 1000) : tc.Output;
              tArr.Add(td);
            }
            md["toolCalls"] = tArr;
            mArr.Add(md);
          }
          d["messages"] = mArr;
          arr.Add(d);
        }
        File.WriteAllText(_filePath, JsonLite.Stringify(arr), new UTF8Encoding(false));
      }
      catch { }
    }

    private void Load()
    {
      try
      {
        if (!File.Exists(_filePath)) return;
        List<object> arr = JsonLite.Parse(File.ReadAllText(_filePath, Encoding.UTF8)) as List<object>;
        if (arr == null) return;
        for (int i = 0; i < arr.Count; i++)
        {
          Dictionary<string, object> d = arr[i] as Dictionary<string, object>;
          if (d == null) continue;
          ADESessionItem s = new ADESessionItem();
          s.Id = JsonLite.GetStr(d, "id", "sess-" + i);
          s.Title = JsonLite.GetStr(d, "title", "Session");
          s.Workspace = JsonLite.GetStr(d, "workspace", "");
          s.Model = JsonLite.GetStr(d, "model", "alien-candle/muse-ember-1.1");
          s.ParentSessionId = JsonLite.GetStr(d, "parentSessionId", "");
          s.SessionMode = JsonLite.GetStr(d, "sessionMode", "current-thread");
          s.Source = JsonLite.GetStr(d, "source", "ade");
          s.OriginPath = JsonLite.GetStr(d, "originPath", LocalTranscriptPath(s.Id));
          s.HasLocalContinuation = JsonLite.GetBool(d, "hasLocalContinuation", false);
          s.MessageCount = JsonLite.GetInt(d, "messageCount", 0);
          s.Archived = JsonLite.GetBool(d, "archived", false);
          s.LastActiveEpoch = JsonLite.GetInt(d, "lastActiveEpoch", 0);
          List<object> mArr = JsonLite.GetList(d, "messages");
          if (mArr != null)
          {
            for (int k = 0; k < mArr.Count; k++)
            {
              Dictionary<string, object> md = mArr[k] as Dictionary<string, object>;
              if (md == null) continue;
              ADEChatMsg m = new ADEChatMsg(JsonLite.GetStr(md, "role", "assistant"), JsonLite.GetStr(md, "content", ""));
              m.Reasoning = JsonLite.GetStr(md, "reasoning", "");
              m.ModelLabel = JsonLite.GetStr(md, "modelLabel", "");
              m.ToolSummary = JsonLite.GetStr(md, "toolSummary", "");
              m.TurnCachePct = JsonLite.GetInt(md, "turnCachePct", 0);
              List<object> tArr = JsonLite.GetList(md, "toolCalls");
              if (tArr != null)
              {
                for (int j = 0; j < tArr.Count; j++)
                {
                  Dictionary<string, object> td = tArr[j] as Dictionary<string, object>;
                  if (td == null) continue;
                  ADEToolCallStep tc = new ADEToolCallStep(
                    JsonLite.GetStr(td, "id", ""),
                    JsonLite.GetStr(td, "name", "tool"),
                    JsonLite.GetStr(td, "description", ""),
                    JsonLite.GetStr(td, "argsJson", "{}"));
                  tc.Status = JsonLite.GetStr(td, "status", "ok");
                  tc.Output = JsonLite.GetStr(td, "output", "");
                  m.ToolCalls.Add(tc);
                }
              }
              s.Messages.Add(m);
            }
            if (s.Messages.Count > 0) s.MessageCount = s.Messages.Count;
          }
          if (s.Messages.Count == 0)
          {
            string localTp = LocalTranscriptPath(s.Id);
            if (File.Exists(localTp))
            {
              List<ADEChatMsg> diskMsgs = SessionImporter.LoadTranscript(localTp, "ade", null, 80);
              for (int k = 0; k < diskMsgs.Count; k++) s.Messages.Add(diskMsgs[k]);
              if (s.Messages.Count > 0) s.MessageCount = s.Messages.Count;
            }
          }
          Sessions.Add(s);
        }
      }
      catch { }
    }

    public static int NowEpoch()
    {
      DateTime epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
      return (int)(DateTime.UtcNow - epoch).TotalSeconds;
    }

    private void Notify() { Action cb = Changed; if (cb != null) cb(); }
  }

  public sealed class ADEProviderPreset
  {
    public string Provider;
    public string Model;
    public string ApiBase;
    public string ApiDialect;
    public string ApiKeyEnv;
    public string Label { get { return Provider + " / " + Model; } }
  }

  public sealed class ModelCatalogStore
  {
    public readonly List<ADEProviderPreset> Presets;
    public ADEProviderPreset Active;
    public string DefaultMode;
    public string Disclosure;

    public ModelCatalogStore(string workspacePath)
    {
      Presets = new List<ADEProviderPreset>();
      DefaultMode = "act";
      Disclosure = "";
      AddPreset("alien-candle", "muse-ember-1.1", "http://127.0.0.1:18461/v1", "openai", "ALIEN_CANDLE_API_KEY");
      AddPreset("deepseek", "deepseek-flash", "https://api.deepseek.com", "openai", "DEEPSEEK_API_KEY");
      AddPreset("meta", "muse-ember-1.1", "https://api.meta.ai/v1", "openai", "META_API_KEY");
      AddPreset("openai", "gpt-5.4", "https://api.openai.com/v1", "openai", "OPENAI_API_KEY");
      AddPreset("anthropic", "claude-sonnet-4-6", "https://api.anthropic.com", "anthropic", "ANTHROPIC_API_KEY");
      AddPreset("ollama", "qwen3-coder:latest", "http://127.0.0.1:11434/v1", "openai", "OLLAMA_API_KEY");
      Active = Presets[0];
      LoadMuseConfig(workspacePath);
      LoadUserConfig();
    }

    private void AddPreset(string p, string m, string b, string d, string k)
    {
      ADEProviderPreset item = new ADEProviderPreset();
      item.Provider = p; item.Model = m; item.ApiBase = b; item.ApiDialect = d; item.ApiKeyEnv = k;
      Presets.Add(item);
    }

    private void LoadUserConfig()
    {
      try
      {
        string userCfg = Path.Combine(
          Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
          ".config", "alien-harness-desktop", "config.json");
        if (!File.Exists(userCfg)) return;
        Dictionary<string, object> obj = JsonLite.ParseObject(File.ReadAllText(userCfg, Encoding.UTF8));
        if (obj == null) return;
        string p = JsonLite.GetStr(obj, "provider", "");
        string m = JsonLite.GetStr(obj, "model", "");
        if (!string.IsNullOrEmpty(p)) Active.Provider = p;
        if (!string.IsNullOrEmpty(m)) Active.Model = m;
        string b = JsonLite.GetStr(obj, "apiBase", "");
        if (!string.IsNullOrEmpty(b)) Active.ApiBase = b;
        string d = JsonLite.GetStr(obj, "apiDialect", "");
        if (!string.IsNullOrEmpty(d)) Active.ApiDialect = d;
        string k = JsonLite.GetStr(obj, "apiKeyEnv", "");
        if (!string.IsNullOrEmpty(k)) Active.ApiKeyEnv = k;
        string md = JsonLite.GetStr(obj, "mode", "");
        if (md == "plan" || md == "act" || md == "architect" || md == "review") DefaultMode = md;
      }
      catch { }
    }

    private void LoadMuseConfig(string workspacePath)
    {
      try
      {
        string cfgPath = Path.Combine(workspacePath, "config", "muse_ember_alien_candle.json");
        if (!File.Exists(cfgPath)) return;
        Dictionary<string, object> obj = JsonLite.ParseObject(File.ReadAllText(cfgPath, Encoding.UTF8));
        if (obj == null) return;
        Active.Provider = JsonLite.GetStr(obj, "provider", Active.Provider);
        Active.Model = JsonLite.GetStr(obj, "model", Active.Model);
        Active.ApiBase = JsonLite.GetStr(obj, "apiBase", Active.ApiBase);
        Active.ApiDialect = JsonLite.GetStr(obj, "apiDialect", Active.ApiDialect);
        Active.ApiKeyEnv = JsonLite.GetStr(obj, "apiKeyEnv", Active.ApiKeyEnv);
        Dictionary<string, object> lr = JsonLite.GetDict(obj, "localRuntime");
        if (lr != null) Disclosure = JsonLite.GetStr(lr, "ssotDisclosure", "");
      }
      catch { }
    }

    public static bool IsLoopbackPortListening(string host, int port)
    {
      try
      {
        using (TcpClient c = new TcpClient())
        {
          IAsyncResult ar = c.BeginConnect(host, port, null, null);
          bool ok = ar.AsyncWaitHandle.WaitOne(150);
          if (ok && c.Connected) { c.EndConnect(ar); return true; }
        }
      }
      catch { }
      return false;
    }
  }

  public sealed class ADEScheduleTask
  {
    public string Id;
    public string Title;
    public string Cron;
    public string Prompt;
    public bool Enabled;
    public int LastRunEpoch;
    public int IntervalSec;
    public string SessionMode;
  }

  public sealed class AutomationStore
  {
    public readonly List<ADEScheduleTask> Tasks;
    public string Notice;
    private readonly string _filePath;
    private readonly AgulDesktopKernel _kernel;
    public Action<ADEScheduleTask, AgulSessionPlan> OnTriggerTask;
    public Func<string> GetCurrentSessionId;
    public event Action Changed;

    public AutomationStore(AgulDesktopKernel kernel, string configRootOverride)
    {
      _kernel = kernel;
      Tasks = new List<ADEScheduleTask>();
      Notice = "";
      string root = string.IsNullOrEmpty(configRootOverride)
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "alien-harness-desktop")
        : configRootOverride;
      try { Directory.CreateDirectory(root); } catch { }
      _filePath = Path.Combine(root, "schedules.json");
      if (!Load())
      {
        ADEScheduleTask t1 = new ADEScheduleTask();
        t1.Id = "repo-maintainer-self-audit";
        t1.Title = "Repo Maintainer self-dogfood dry-run audit";
        t1.Cron = "0 9 * * 1";
        t1.Prompt = "Run /verify and dry-run Repo Maintainer vitals audit on this fork.";
        t1.Enabled = true;
        t1.LastRunEpoch = 0;
        t1.IntervalSec = 86400;
        t1.SessionMode = "fork-from-thread";
        Tasks.Add(t1);

        ADEScheduleTask t2 = new ADEScheduleTask();
        t2.Id = "weekly-audit";
        t2.Title = "Weekly repository audit";
        t2.Cron = "0 17 * * 5";
        t2.Prompt = "Summarize workspace status, open changes, and token cache hit rate.";
        t2.Enabled = false;
        t2.LastRunEpoch = 0;
        t2.IntervalSec = 604800;
        t2.SessionMode = "new-session";
        Tasks.Add(t2);
        Save();
      }
    }

    public bool CreateTask(string title, string cron, string prompt, int intervalSec, string sessionMode, bool enabled, out string reason)
    {
      string id = "sch-" + Guid.NewGuid().ToString("N").Substring(0, 6);
      string t = (title ?? "").Trim();
      string c = (cron ?? "").Trim();
      string p = (prompt ?? "").Trim();
      string m = string.IsNullOrEmpty(sessionMode) ? "fork-from-thread" : sessionMode.Trim();
      bool ok = _kernel.SchedValidate(id, t, c, p, enabled, intervalSec, m, out reason);
      if (!ok) { Notice = "Rejected: " + reason; Notify(); return false; }
      ADEScheduleTask item = new ADEScheduleTask();
      item.Id = id; item.Title = t; item.Cron = c; item.Prompt = p;
      item.Enabled = enabled; item.LastRunEpoch = 0; item.IntervalSec = intervalSec; item.SessionMode = m;
      Tasks.Insert(0, item);
      Save();
      Notice = "Created '" + t + "' (" + m + ")";
      Notify();
      return true;
    }

    public void ToggleTask(string id)
    {
      for (int i = 0; i < Tasks.Count; i++)
      {
        if (Tasks[i].Id == id)
        {
          Tasks[i].Enabled = !Tasks[i].Enabled;
          Notice = Tasks[i].Title + ": " + (Tasks[i].Enabled ? "enabled" : "paused");
          Save();
          Notify();
          return;
        }
      }
    }

    public AgulSessionPlan RunNow(string id)
    {
      int now = SessionStore.NowEpoch();
      for (int i = 0; i < Tasks.Count; i++)
      {
        if (Tasks[i].Id == id)
        {
          Tasks[i].LastRunEpoch = now;
          Save();
          string curId = GetCurrentSessionId != null ? GetCurrentSessionId() : "";
          AgulSessionPlan plan = _kernel.SchedPlanSession(Tasks[i].Id, Tasks[i].SessionMode, curId, now);
          Notice = "Triggered '" + Tasks[i].Title + "' -> " + plan.Mode + " (" + plan.SessionId + ")";
          Action<ADEScheduleTask, AgulSessionPlan> cb = OnTriggerTask;
          if (cb != null) cb(Tasks[i], plan);
          Notify();
          return plan;
        }
      }
      return null;
    }

    public int CheckDueAndRun(int nowEpoch)
    {
      int fired = 0;
      for (int i = 0; i < Tasks.Count; i++)
      {
        ADEScheduleTask t = Tasks[i];
        if (!t.Enabled) continue;
        if (_kernel.SchedDue(t.Enabled, t.LastRunEpoch, t.IntervalSec, nowEpoch))
        {
          t.LastRunEpoch = nowEpoch;
          fired++;
          string curId = GetCurrentSessionId != null ? GetCurrentSessionId() : "";
          AgulSessionPlan plan = _kernel.SchedPlanSession(t.Id, t.SessionMode, curId, nowEpoch);
          Action<ADEScheduleTask, AgulSessionPlan> cb = OnTriggerTask;
          if (cb != null) cb(t, plan);
        }
      }
      if (fired > 0) { Save(); Notify(); }
      return fired;
    }

    public void Save()
    {
      try
      {
        List<object> arr = new List<object>();
        for (int i = 0; i < Tasks.Count; i++)
        {
          ADEScheduleTask t = Tasks[i];
          Dictionary<string, object> d = new Dictionary<string, object>();
          d["id"] = t.Id; d["title"] = t.Title; d["cron"] = t.Cron; d["prompt"] = t.Prompt;
          d["enabled"] = t.Enabled; d["lastRunEpoch"] = t.LastRunEpoch;
          d["intervalSec"] = t.IntervalSec; d["sessionMode"] = t.SessionMode;
          arr.Add(d);
        }
        File.WriteAllText(_filePath, JsonLite.Stringify(arr), new UTF8Encoding(false));
      }
      catch { }
    }

    private bool Load()
    {
      try
      {
        if (!File.Exists(_filePath)) return false;
        List<object> arr = JsonLite.Parse(File.ReadAllText(_filePath, Encoding.UTF8)) as List<object>;
        if (arr == null || arr.Count == 0) return false;
        for (int i = 0; i < arr.Count; i++)
        {
          Dictionary<string, object> d = arr[i] as Dictionary<string, object>;
          if (d == null) continue;
          ADEScheduleTask t = new ADEScheduleTask();
          t.Id = JsonLite.GetStr(d, "id", "sch-" + i);
          t.Title = JsonLite.GetStr(d, "title", "Scheduled Task");
          t.Cron = JsonLite.GetStr(d, "cron", "0 9 * * 1");
          t.Prompt = JsonLite.GetStr(d, "prompt", "");
          t.Enabled = JsonLite.GetBool(d, "enabled", false);
          t.LastRunEpoch = JsonLite.GetInt(d, "lastRunEpoch", 0);
          t.IntervalSec = JsonLite.GetInt(d, "intervalSec", 86400);
          t.SessionMode = JsonLite.GetStr(d, "sessionMode", "fork-from-thread");
          Tasks.Add(t);
        }
        return Tasks.Count > 0;
      }
      catch { return false; }
    }

    private void Notify() { Action cb = Changed; if (cb != null) cb(); }
  }

  public sealed class RepoMaintainerStore
  {
    private readonly string _workspace;
    private readonly AgulDesktopKernel _kernel;
    public string VitalsScore;
    public string VerdictStatus;
    public string VerdictHash;
    public bool UpstreamReadOnlyEnforced;
    public string LastAuditOutput;

    public RepoMaintainerStore(string workspace, AgulDesktopKernel kernel)
    {
      _workspace = workspace;
      _kernel = kernel;
      VitalsScore = "n/a";
      VerdictStatus = "unknown";
      VerdictHash = "";
      LastAuditOutput = "";
      Refresh();
    }

    public void Refresh()
    {
      UpstreamReadOnlyEnforced = !_kernel.MaintPolicyAllowed(
        "tony-aikit/alien-harness-desktop", "tuannx/alien-harness-desktop",
        "tuannx/alien-harness-desktop", true, false);
      try
      {
        string vp = Path.Combine(_workspace, "vitals", "verdict.json");
        if (File.Exists(vp))
        {
          Dictionary<string, object> v = JsonLite.ParseObject(File.ReadAllText(vp, Encoding.UTF8));
          if (v != null)
          {
            VerdictStatus = JsonLite.GetStr(v, "verdict", "unknown").ToUpperInvariant();
            VerdictHash = JsonLite.GetStr(v, "verdict_hash", "");
            if (VerdictHash.Length > 16) VerdictHash = VerdictHash.Substring(0, 16);
            double sc = JsonLite.GetDouble(v, "overall_score", -1.0);
            if (sc < 0) sc = JsonLite.GetDouble(v, "rubric_a_score", -1.0);
            if (sc >= 0) VitalsScore = sc.ToString("0.00") + " / 10";
          }
        }
      }
      catch { }
    }

    public string RunDryRunSelfAudit()
    {
      string bin = _kernel.BinaryPath;
      if (string.IsNullOrEmpty(bin) || !File.Exists(bin))
      {
        LastAuditOutput = "[WARN] alien-harness-desktop.exe not found in build/";
        return LastAuditOutput;
      }
      try
      {
        ProcessStartInfo psi = new ProcessStartInfo();
        psi.FileName = bin;
        string cfg = Path.Combine(_workspace, "config", "muse_ember_alien_candle.json");
        psi.Arguments = "--maintain-self --mode dry-run --config \"" + cfg + "\"";
        psi.WorkingDirectory = _workspace;
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        using (Process p = Process.Start(psi))
        {
          string stdout = p.StandardOutput.ReadToEnd();
          string stderr = p.StandardError.ReadToEnd();
          p.WaitForExit(15000);
          LastAuditOutput = (stdout + stderr).Trim();
          Refresh();
          return LastAuditOutput;
        }
      }
      catch (Exception ex)
      {
        LastAuditOutput = "[FAIL] " + ex.Message;
        return LastAuditOutput;
      }
    }
  }
}
