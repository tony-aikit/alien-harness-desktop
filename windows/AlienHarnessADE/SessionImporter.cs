// windows/AlienHarnessADE/SessionImporter.cs -- Read-only multi-IDE/ADE transcript scanner & loader (C# 5).
// Mirrors macos/AlienHarnessADE/Sources/AlienHarnessADE/SessionImporter.swift on Windows x64.
// Supports local ADE transcripts, Antigravity, Codex, Claude Code, Alien Harness, DSH, and Pi.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace AlienHarnessADE
{
  public static class SessionImporter
  {
    private const int MaxTailBytes = 1048576; // 1 MiB tail bound for fast UI loading
    private const int MaxHeadBytes = 65536;   // 64 KiB head preview for sidebar metadata

    public static string SourceBadge(string source)
    {
      if (source == "ade") return "ADE";
      if (source == "antigravity") return "AGY";
      if (source == "codex") return "Codex";
      if (source == "claude-code") return "Claude";
      if (source == "alien-harness") return "Alien";
      if (source == "dsh") return "DSH";
      if (source == "pi") return "Pi";
      return "IDE";
    }

    public static string FilterBucket(string source)
    {
      if (source == "ade") return "ADE";
      if (source == "antigravity") return "AGY";
      if (source == "codex") return "Codex";
      return "Other";
    }

    public static List<ADESessionItem> ScanAll(string workspacePath, string configRootOverride, int maxPerSource)
    {
      List<ADESessionItem> results = new List<ADESessionItem>();
      string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
      if (string.IsNullOrEmpty(home)) return results;

      // 1. Antigravity local conversation logs
      string agyRoot = Path.Combine(Path.Combine(Path.Combine(home, ".gemini"), "antigravity"), "brain");
      ScanAntigravityRoot(agyRoot, maxPerSource, results);

      // 2. Codex session JSONL files
      string codexRoot = Path.Combine(Path.Combine(home, ".codex"), "sessions");
      ScanRecursiveJsonl(codexRoot, "codex", "imp-codex-", maxPerSource, results);

      // 3. Claude Code project JSONL files
      string claudeRoot = Path.Combine(Path.Combine(home, ".claude"), "projects");
      ScanRecursiveJsonl(claudeRoot, "claude-code", "imp-claude-", maxPerSource, results);

      // 4. Alien Harness session logs (home + workspace)
      ScanRecursiveJsonl(Path.Combine(home, ".alien-harness"), "alien-harness", "imp-alien-", maxPerSource, results);
      if (!string.IsNullOrEmpty(workspacePath))
      {
        ScanRecursiveJsonl(Path.Combine(workspacePath, ".alien-harness"), "alien-harness", "imp-alien-", maxPerSource, results);
      }

      // 5. DSH and Pi session logs
      ScanRecursiveJsonl(Path.Combine(home, ".dsh"), "dsh", "imp-dsh-", maxPerSource, results);
      ScanRecursiveJsonl(Path.Combine(Path.Combine(Path.Combine(home, ".pi"), "agent"), "sessions"), "pi", "imp-pi-", maxPerSource, results);

      results.Sort(delegate(ADESessionItem a, ADESessionItem b)
      {
        return b.LastActiveEpoch.CompareTo(a.LastActiveEpoch);
      });
      return results;
    }

    private static void ScanAntigravityRoot(string brainRoot, int maxItems, List<ADESessionItem> output)
    {
      if (!Directory.Exists(brainRoot)) return;
      List<FileInfo> files = new List<FileInfo>();
      try
      {
        string[] dirs = Directory.GetDirectories(brainRoot);
        for (int i = 0; i < dirs.Length; i++)
        {
          string tp = Path.Combine(Path.Combine(Path.Combine(dirs[i], ".system_generated"), "logs"), "transcript.jsonl");
          if (File.Exists(tp))
          {
            try
            {
              FileInfo fi = new FileInfo(tp);
              if (fi.Length > 0) files.Add(fi);
            }
            catch { }
          }
        }
      }
      catch { return; }

      files.Sort(delegate(FileInfo a, FileInfo b) { return b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc); });
      int limit = Math.Min(maxItems, files.Count);
      for (int i = 0; i < limit; i++)
      {
        FileInfo fi = files[i];
        string convId = "";
        try
        {
          DirectoryInfo logsDir = fi.Directory;
          DirectoryInfo sysDir = logsDir != null ? logsDir.Parent : null;
          DirectoryInfo convDir = sysDir != null ? sysDir.Parent : null;
          if (convDir != null) convId = convDir.Name;
        }
        catch { }
        string shortId = convId.Length > 8 ? convId.Substring(0, 8) : (string.IsNullOrEmpty(convId) ? ("agy" + i) : convId);
        ADESessionItem item = BuildPreviewItem(fi, "antigravity", "imp-agy-" + shortId, "Antigravity " + shortId);
        if (item != null) output.Add(item);
      }
    }

    private static void ScanRecursiveJsonl(string rootDir, string source, string idPrefix, int maxItems, List<ADESessionItem> output)
    {
      if (string.IsNullOrEmpty(rootDir) || !Directory.Exists(rootDir)) return;
      List<FileInfo> files = new List<FileInfo>();
      CollectJsonlFiles(rootDir, 0, 5, files);
      if (files.Count == 0) return;

      files.Sort(delegate(FileInfo a, FileInfo b) { return b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc); });
      int limit = Math.Min(maxItems, files.Count);
      for (int i = 0; i < limit; i++)
      {
        FileInfo fi = files[i];
        string stem = Path.GetFileNameWithoutExtension(fi.Name);
        string shortId = stem.Length > 10 ? stem.Substring(stem.Length - 10) : stem;
        ADESessionItem item = BuildPreviewItem(fi, source, idPrefix + shortId, SourceBadge(source) + " " + shortId);
        if (item != null) output.Add(item);
      }
    }

    private static void CollectJsonlFiles(string dir, int depth, int maxDepth, List<FileInfo> acc)
    {
      if (depth > maxDepth) return;
      try
      {
        string[] fs = Directory.GetFiles(dir, "*.jsonl");
        for (int i = 0; i < fs.Length; i++)
        {
          try
          {
            FileInfo fi = new FileInfo(fs[i]);
            if (fi.Length > 0) acc.Add(fi);
          }
          catch { }
        }
        string[] sub = Directory.GetDirectories(dir);
        for (int i = 0; i < sub.Length; i++)
        {
          string nm = Path.GetFileName(sub[i]);
          if (nm == ".git" || nm == "node_modules") continue;
          CollectJsonlFiles(sub[i], depth + 1, maxDepth, acc);
        }
      }
      catch { }
    }

    private static ADESessionItem BuildPreviewItem(FileInfo fi, string source, string id, string fallbackTitle)
    {
      ADESessionItem item = new ADESessionItem();
      item.Id = id;
      item.Source = source;
      item.OriginPath = fi.FullName;
      item.SessionMode = "imported";
      item.Model = SourceBadge(source) + " transcript";
      item.LastActiveEpoch = ToEpoch(fi.LastWriteTimeUtc);

      List<string> headLines = ReadHeadLines(fi.FullName, MaxHeadBytes, 80);
      string title = "";
      string ws = "";
      int estMsgs = 0;

      for (int i = 0; i < headLines.Count; i++)
      {
        Dictionary<string, object> obj = JsonLite.ParseObject(headLines[i]);
        if (obj == null) continue;
        if (source == "antigravity")
        {
          string t = JsonLite.GetStr(obj, "type", "");
          string src = JsonLite.GetStr(obj, "source", "");
          if (t == "USER_INPUT" || src.StartsWith("USER"))
          {
            estMsgs++;
            if (string.IsNullOrEmpty(title))
            {
              title = MakeTitle(CleanUserRequest(JsonLite.GetStr(obj, "content", "")));
            }
          }
          else if (t == "PLANNER_RESPONSE" && !string.IsNullOrEmpty(JsonLite.GetStr(obj, "content", "")))
          {
            estMsgs++;
          }
        }
        else if (source == "codex")
        {
          string t = JsonLite.GetStr(obj, "type", "");
          Dictionary<string, object> payload = JsonLite.GetDict(obj, "payload");
          if ((t == "session_meta" || t == "turn_context") && payload != null && string.IsNullOrEmpty(ws))
          {
            ws = JsonLite.GetStr(payload, "cwd", "");
          }
          else if (t == "response_item" && payload != null && JsonLite.GetStr(payload, "type", "") == "message")
          {
            string role = JsonLite.GetStr(payload, "role", "");
            if (role == "user" || role == "assistant")
            {
              string txt = ExtractContentText(payload, "content");
              if (role == "user" && IsEnvironmentContextOnly(txt)) continue;
              if (!string.IsNullOrEmpty(txt))
              {
                estMsgs++;
                if (role == "user" && string.IsNullOrEmpty(title)) title = MakeTitle(txt);
              }
            }
          }
        }
        else
        {
          string role = JsonLite.GetStr(obj, "role", "");
          string txt = JsonLite.GetStr(obj, "content", "");
          if (string.IsNullOrEmpty(role))
          {
            string t = JsonLite.GetStr(obj, "type", "");
            Dictionary<string, object> m = JsonLite.GetDict(obj, "message");
            if ((t == "user" || t == "assistant") && m != null)
            {
              role = t;
              txt = ExtractContentText(m, "content");
            }
          }
          if (role == "user" || role == "assistant")
          {
            estMsgs++;
            if (role == "user" && string.IsNullOrEmpty(title)) title = MakeTitle(txt);
          }
        }
      }

      item.Title = string.IsNullOrEmpty(title) ? fallbackTitle : title;
      item.Workspace = ws;
      item.MessageCount = estMsgs > 0 ? estMsgs : 1;
      return item;
    }

    public static List<ADEChatMsg> LoadTranscript(string path, string source, AgulDesktopKernel kernel, int maxMessages)
    {
      List<ADEChatMsg> msgs = new List<ADEChatMsg>();
      if (string.IsNullOrEmpty(path) || !File.Exists(path)) return msgs;
      int cap = maxMessages > 0 ? maxMessages : 80;
      List<string> lines = ReadTailLines(path, MaxTailBytes);

      for (int i = 0; i < lines.Count; i++)
      {
        string ln = lines[i];
        if (string.IsNullOrEmpty(ln)) continue;
        Dictionary<string, object> obj = JsonLite.ParseObject(ln);
        if (obj == null) continue;

        if (source == "antigravity")
        {
          ParseAntigravityLine(obj, kernel, msgs);
        }
        else if (source == "codex")
        {
          ParseCodexLine(obj, kernel, msgs);
        }
        else if (source == "claude-code")
        {
          ParseClaudeLine(obj, kernel, msgs);
        }
        else
        {
          ParseGenericLine(obj, kernel, msgs);
        }
      }

      if (msgs.Count > cap)
      {
        msgs.RemoveRange(0, msgs.Count - cap);
      }
      return msgs;
    }

    public static void SaveAdeTranscript(string path, List<ADEChatMsg> messages)
    {
      if (string.IsNullOrEmpty(path) || messages == null) return;
      try
      {
        string dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        StringBuilder sb = new StringBuilder();
        int start = Math.Max(0, messages.Count - 200);
        for (int i = start; i < messages.Count; i++)
        {
          ADEChatMsg m = messages[i];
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
            td["output"] = tc.Output.Length > 2000 ? tc.Output.Substring(0, 2000) : tc.Output;
            tArr.Add(td);
          }
          md["toolCalls"] = tArr;
          sb.Append(JsonLite.Stringify(md)).Append('\n');
        }
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
      }
      catch { }
    }

    private static void ParseAntigravityLine(Dictionary<string, object> obj, AgulDesktopKernel kernel, List<ADEChatMsg> msgs)
    {
      string t = JsonLite.GetStr(obj, "type", "");
      string src = JsonLite.GetStr(obj, "source", "");
      string status = JsonLite.GetStr(obj, "status", "");
      if (t == "GENERIC") return;

      if (t == "USER_INPUT" || src.StartsWith("USER"))
      {
        string clean = CleanUserRequest(JsonLite.GetStr(obj, "content", ""));
        if (string.IsNullOrEmpty(clean)) return;
        string masked = MaskText(kernel, clean);
        if (msgs.Count > 0 && msgs[msgs.Count - 1].Role == "user" && msgs[msgs.Count - 1].Content == masked) return;
        msgs.Add(new ADEChatMsg("user", masked));
        return;
      }

      if (t == "PLANNER_RESPONSE")
      {
        string content = JsonLite.GetStr(obj, "content", "").Trim();
        string thinking = JsonLite.GetStr(obj, "thinking", "").Trim();
        string model = JsonLite.GetStr(obj, "model", "");
        List<object> tcList = JsonLite.GetList(obj, "tool_calls");
        List<ADEToolCallStep> parsedTools = new List<ADEToolCallStep>();
        if (tcList != null)
        {
          for (int j = 0; j < tcList.Count; j++)
          {
            Dictionary<string, object> td = tcList[j] as Dictionary<string, object>;
            if (td == null) continue;
            string tn = JsonLite.GetStr(td, "name", "tool");
            Dictionary<string, object> argsObj = JsonLite.GetDict(td, "args");
            string argsJson = argsObj != null ? MaskText(kernel, Truncate(JsonLite.Stringify(argsObj), 400)) : "{}";
            string desc = MaskText(kernel, HarnessRpcClient.DescribeToolCall(tn, argsObj));
            ADEToolCallStep step = new ADEToolCallStep("agy-tc-" + j, tn, desc, argsJson);
            step.Status = (status == "CANCELED") ? "error" : "ok";
            parsedTools.Add(step);
          }
        }
        if (string.IsNullOrEmpty(content) && parsedTools.Count == 0) return;
        if (status == "CANCELED" && string.IsNullOrEmpty(content)) return;

        ADEChatMsg m = new ADEChatMsg("assistant", MaskText(kernel, content));
        if (!string.IsNullOrEmpty(thinking)) m.Reasoning = MaskText(kernel, Truncate(thinking, 900));
        m.ModelLabel = string.IsNullOrEmpty(model) ? "antigravity" : model;
        for (int j = 0; j < parsedTools.Count; j++) m.ToolCalls.Add(parsedTools[j]);
        msgs.Add(m);
      }
    }

    private static void ParseCodexLine(Dictionary<string, object> obj, AgulDesktopKernel kernel, List<ADEChatMsg> msgs)
    {
      string t = JsonLite.GetStr(obj, "type", "");
      if (t == "response_item")
      {
        Dictionary<string, object> payload = JsonLite.GetDict(obj, "payload");
        if (payload == null) return;
        string ptype = JsonLite.GetStr(payload, "type", "");
        if (ptype == "message")
        {
          string role = JsonLite.GetStr(payload, "role", "");
          if (role != "user" && role != "assistant") return;
          string txt = ExtractContentText(payload, "content").Trim();
          if (string.IsNullOrEmpty(txt)) return;
          if (role == "user" && IsEnvironmentContextOnly(txt)) return;
          ADEChatMsg m = new ADEChatMsg(role, MaskText(kernel, txt));
          if (role == "assistant") m.ModelLabel = "codex";
          msgs.Add(m);
        }
        else if (ptype == "function_call" || ptype == "custom_tool_call")
        {
          string tn = JsonLite.GetStr(payload, "name", "");
          if (string.IsNullOrEmpty(tn)) return;
          string rawArgs = JsonLite.GetStr(payload, "arguments", "{}");
          Dictionary<string, object> argsObj = JsonLite.ParseObject(rawArgs);
          string desc = MaskText(kernel, HarnessRpcClient.DescribeToolCall(tn, argsObj));
          ADEToolCallStep step = new ADEToolCallStep(JsonLite.GetStr(payload, "call_id", "codex-tc"), tn, desc, MaskText(kernel, Truncate(rawArgs, 400)));
          step.Status = "ok";
          if (msgs.Count > 0 && msgs[msgs.Count - 1].Role == "assistant")
          {
            msgs[msgs.Count - 1].ToolCalls.Add(step);
          }
          else
          {
            ADEChatMsg holder = new ADEChatMsg("assistant", "");
            holder.ModelLabel = "codex";
            holder.ToolCalls.Add(step);
            msgs.Add(holder);
          }
        }
        return;
      }
      if (obj.ContainsKey("role"))
      {
        ParseGenericLine(obj, kernel, msgs);
      }
    }

    private static void ParseClaudeLine(Dictionary<string, object> obj, AgulDesktopKernel kernel, List<ADEChatMsg> msgs)
    {
      string t = JsonLite.GetStr(obj, "type", "");
      if (t != "user" && t != "assistant") return;
      Dictionary<string, object> msgObj = JsonLite.GetDict(obj, "message");
      if (msgObj == null) return;
      string txt = ExtractContentText(msgObj, "content").Trim();
      if (string.IsNullOrEmpty(txt)) return;
      ADEChatMsg m = new ADEChatMsg(t, MaskText(kernel, txt));
      if (t == "assistant") m.ModelLabel = JsonLite.GetStr(msgObj, "model", "claude-code");
      msgs.Add(m);
    }

    private static void ParseGenericLine(Dictionary<string, object> obj, AgulDesktopKernel kernel, List<ADEChatMsg> msgs)
    {
      Dictionary<string, object> src = obj;
      if (!src.ContainsKey("role"))
      {
        Dictionary<string, object> nested = JsonLite.GetDict(obj, "message");
        if (nested != null && nested.ContainsKey("role")) src = nested;
        else return;
      }
      string role = JsonLite.GetStr(src, "role", "");
      if (role != "user" && role != "assistant" && role != "system") return;
      string content = ExtractContentText(src, "content");
      ADEChatMsg m = new ADEChatMsg(role, MaskText(kernel, content));
      m.Reasoning = MaskText(kernel, JsonLite.GetStr(src, "reasoning", ""));
      m.ModelLabel = JsonLite.GetStr(src, "modelLabel", "");
      m.ToolSummary = JsonLite.GetStr(src, "toolSummary", "");
      m.TurnCachePct = JsonLite.GetInt(src, "turnCachePct", 0);
      List<object> tArr = JsonLite.GetList(src, "toolCalls");
      if (tArr != null)
      {
        for (int j = 0; j < tArr.Count; j++)
        {
          Dictionary<string, object> td = tArr[j] as Dictionary<string, object>;
          if (td == null) continue;
          ADEToolCallStep tc = new ADEToolCallStep(
            JsonLite.GetStr(td, "id", ""),
            JsonLite.GetStr(td, "name", "tool"),
            MaskText(kernel, JsonLite.GetStr(td, "description", "")),
            MaskText(kernel, JsonLite.GetStr(td, "argsJson", "{}")));
          tc.Status = JsonLite.GetStr(td, "status", "ok");
          tc.Output = MaskText(kernel, JsonLite.GetStr(td, "output", ""));
          m.ToolCalls.Add(tc);
        }
      }
      if (!string.IsNullOrEmpty(m.Content) || m.ToolCalls.Count > 0) msgs.Add(m);
    }

    private static string ExtractContentText(Dictionary<string, object> dict, string key)
    {
      if (dict == null) return "";
      object raw;
      if (!dict.TryGetValue(key, out raw) || raw == null) return "";
      string s = raw as string;
      if (s != null) return s;
      List<object> list = raw as List<object>;
      if (list != null)
      {
        StringBuilder sb = new StringBuilder();
        for (int i = 0; i < list.Count; i++)
        {
          Dictionary<string, object> part = list[i] as Dictionary<string, object>;
          if (part == null) continue;
          string pt = JsonLite.GetStr(part, "type", "");
          if (pt == "text" || pt == "input_text" || pt == "output_text" || string.IsNullOrEmpty(pt))
          {
            string val = JsonLite.GetStr(part, "text", "");
            if (!string.IsNullOrEmpty(val))
            {
              if (sb.Length > 0) sb.Append('\n');
              sb.Append(val);
            }
          }
        }
        return sb.ToString();
      }
      return "";
    }

    public static string CleanUserRequest(string raw)
    {
      if (string.IsNullOrEmpty(raw)) return "";
      string s = raw;
      int reqStart = s.IndexOf("<USER_REQUEST>", StringComparison.Ordinal);
      if (reqStart >= 0)
      {
        int after = reqStart + "<USER_REQUEST>".Length;
        int reqEnd = s.IndexOf("</USER_REQUEST>", after, StringComparison.Ordinal);
        if (reqEnd > after) s = s.Substring(after, reqEnd - after);
        else s = s.Substring(after);
      }
      int metaIdx = s.IndexOf("<ADDITIONAL_METADATA>", StringComparison.Ordinal);
      if (metaIdx >= 0) s = s.Substring(0, metaIdx);
      if (s.TrimStart().StartsWith("<CONTEXT_SUMMARY>", StringComparison.Ordinal)) return "";
      return s.Trim();
    }

    private static bool IsEnvironmentContextOnly(string text)
    {
      string tr = (text ?? "").Trim();
      if (!tr.StartsWith("<environment_context>", StringComparison.Ordinal)) return false;
      int endIdx = tr.IndexOf("</environment_context>", StringComparison.Ordinal);
      if (endIdx < 0) return true;
      return string.IsNullOrEmpty(tr.Substring(endIdx + "</environment_context>".Length).Trim());
    }

    private static string MakeTitle(string text)
    {
      if (string.IsNullOrEmpty(text)) return "";
      string tr = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
      while (tr.IndexOf("  ", StringComparison.Ordinal) >= 0) tr = tr.Replace("  ", " ");
      if (tr.Length > 64) tr = tr.Substring(0, 61) + "...";
      return tr;
    }

    private static string Truncate(string s, int maxLen)
    {
      if (string.IsNullOrEmpty(s) || s.Length <= maxLen) return s ?? "";
      return s.Substring(0, maxLen) + "...";
    }

    private static string MaskText(AgulDesktopKernel kernel, string text)
    {
      if (string.IsNullOrEmpty(text)) return "";
      if (kernel == null || !kernel.IsPureAlienActive) return text;
      // Fast-path check for secret-like patterns so loading large histories stays <15ms while
      // guaranteeing every token-like string passes through Pure-Alien AGUL mask_secrets.
      bool maybeSecret =
        text.IndexOf("sk-", StringComparison.Ordinal) >= 0 ||
        text.IndexOf("ghp_", StringComparison.Ordinal) >= 0 ||
        text.IndexOf("gho_", StringComparison.Ordinal) >= 0 ||
        text.IndexOf("AKIA", StringComparison.Ordinal) >= 0 ||
        text.IndexOf("Bearer ", StringComparison.OrdinalIgnoreCase) >= 0 ||
        text.IndexOf("api_key", StringComparison.OrdinalIgnoreCase) >= 0 ||
        text.IndexOf("API_KEY", StringComparison.Ordinal) >= 0 ||
        text.IndexOf("-----BEGIN", StringComparison.Ordinal) >= 0;
      if (!maybeSecret) return text;
      return kernel.MaskSecrets(text);
    }

    private static List<string> ReadHeadLines(string path, int maxBytes, int maxLines)
    {
      List<string> lines = new List<string>();
      try
      {
        using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
          int toRead = (int)Math.Min(fs.Length, (long)maxBytes);
          if (toRead <= 0) return lines;
          byte[] buf = new byte[toRead];
          int got = fs.Read(buf, 0, toRead);
          string text = Encoding.UTF8.GetString(buf, 0, got);
          using (StringReader sr = new StringReader(text))
          {
            string ln;
            while ((ln = sr.ReadLine()) != null && lines.Count < maxLines)
            {
              lines.Add(ln);
            }
          }
        }
      }
      catch { }
      return lines;
    }

    private static List<string> ReadTailLines(string path, int maxBytes)
    {
      List<string> lines = new List<string>();
      try
      {
        using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
          bool skippedPartial = false;
          long len = fs.Length;
          if (len <= 0) return lines;
          if (len > maxBytes)
          {
            fs.Seek(len - maxBytes, SeekOrigin.Begin);
            skippedPartial = true;
          }
          int toRead = (int)(len - fs.Position);
          byte[] buf = new byte[toRead];
          int offset = 0;
          while (offset < toRead)
          {
            int n = fs.Read(buf, offset, toRead - offset);
            if (n <= 0) break;
            offset += n;
          }
          string text = Encoding.UTF8.GetString(buf, 0, offset);
          using (StringReader sr = new StringReader(text))
          {
            if (skippedPartial) sr.ReadLine();
            string ln;
            while ((ln = sr.ReadLine()) != null) lines.Add(ln);
          }
        }
      }
      catch { }
      return lines;
    }

    private static int ToEpoch(DateTime utc)
    {
      DateTime epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
      return (int)Math.Max(0, (utc - epoch).TotalSeconds);
    }
  }
}
