// windows/AlienHarnessADE/DynamicUiEngine.cs -- Native Win64 WPF AGUL Dynamic Interactive UI
// parser, Pure-Alien validator bridge, hot-reload store (.alien-harness/ui/*.json), and
// deep interactive widget renderer with 2-way [UI_EVENT] feedback to the LLM (C# 5, zero WebView).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace AlienHarnessADE
{
  public sealed class DynamicUiPendingAction
  {
    public string ActionId;
    public string Label;
    public string ActionKind;
    public string Payload;
    public string PromptTemplate;
    public string SlashCmd;
  }

  public sealed class DynamicUiSurface
  {
    public string Id;
    public string Title;
    public string Subtitle;
    public string Slot; // "inline", "right-dock", "both"
    public string SourcePath;
    public string RawJson;
    public List<object> Components;
    public Dictionary<string, object> State;
    public bool Valid;
    public string ValidationCode;
    public string MaxRisk;
    public bool RequiresConfirm;
    public bool ShowRawJson;
    public string LastStatusNote;
    public DynamicUiPendingAction PendingConfirm;
    public DateTime UpdatedAt;

    public DynamicUiSurface()
    {
      Id = "";
      Title = "";
      Subtitle = "";
      Slot = "inline";
      SourcePath = "";
      RawJson = "";
      Components = new List<object>();
      State = new Dictionary<string, object>(StringComparer.Ordinal);
      ValidationCode = "";
      MaxRisk = "low";
      LastStatusNote = "";
      UpdatedAt = DateTime.Now;
    }
  }

  public sealed class InlineUiExtraction
  {
    public string CleanText;
    public List<string> UiBlocks;
    public InlineUiExtraction() { CleanText = ""; UiBlocks = new List<string>(); }
  }

  public static class DynamicUiEngine
  {
    public static InlineUiExtraction ExtractInlineBlocks(string text)
    {
      InlineUiExtraction res = new InlineUiExtraction();
      if (string.IsNullOrEmpty(text)) return res;

      StringBuilder clean = new StringBuilder();
      int pos = 0;
      int n = text.Length;
      while (pos < n)
      {
        int fenceStart = FindFenceStart(text, pos);
        if (fenceStart < 0)
        {
          clean.Append(text.Substring(pos));
          break;
        }
        clean.Append(text.Substring(pos, fenceStart - pos));
        int nl = text.IndexOf('\n', fenceStart);
        if (nl < 0)
        {
          clean.Append(text.Substring(fenceStart));
          break;
        }
        int closeIdx = text.IndexOf("\n```", nl, StringComparison.Ordinal);
        if (closeIdx < 0)
        {
          // Still streaming an unclosed agul-ui fence: hold raw block out of prose cleanly.
          string partial = text.Substring(nl + 1).Trim();
          if (partial.EndsWith("}")) res.UiBlocks.Add(partial);
          break;
        }
        string body = text.Substring(nl + 1, closeIdx - (nl + 1)).Trim();
        if (!string.IsNullOrEmpty(body)) res.UiBlocks.Add(body);
        int afterFence = closeIdx + 4;
        while (afterFence < n && (text[afterFence] == '`' || text[afterFence] == '\r')) afterFence++;
        if (afterFence < n && text[afterFence] == '\n') afterFence++;
        pos = afterFence;
      }

      res.CleanText = clean.ToString().Trim();
      return res;
    }

    private static int FindFenceStart(string text, int from)
    {
      int best = -1;
      string[] tags = new string[] { "```agul-ui", "```agul_ui" };
      for (int i = 0; i < tags.Length; i++)
      {
        int idx = text.IndexOf(tags[i], from, StringComparison.OrdinalIgnoreCase);
        if (idx >= 0 && (best < 0 || idx < best)) best = idx;
      }
      return best;
    }

    public static DynamicUiSurface ParseAndValidateSurface(
      string rawJson, string sourcePath, AgulDesktopKernel kernel, Dictionary<string, object> existingState)
    {
      DynamicUiSurface surf = new DynamicUiSurface();
      surf.RawJson = rawJson ?? "";
      surf.SourcePath = sourcePath ?? "";
      if (existingState != null)
      {
        foreach (KeyValuePair<string, object> kv in existingState) surf.State[kv.Key] = kv.Value;
      }

      Dictionary<string, object> root = JsonLite.ParseObject(rawJson);
      if (root == null)
      {
        surf.Valid = false;
        surf.ValidationCode = "invalid-json";
        surf.Title = "Invalid AGUL UI JSON";
        return surf;
      }

      surf.Id = JsonLite.GetStr(root, "id", "").Trim().ToLowerInvariant();
      surf.Title = JsonLite.GetStr(root, "title", "").Trim();
      surf.Subtitle = JsonLite.GetStr(root, "subtitle", "").Trim();
      surf.Slot = JsonLite.GetStr(root, "slot", "inline").Trim().ToLowerInvariant();
      List<object> comps = JsonLite.GetList(root, "components");
      if (comps != null) surf.Components = comps;

      int totalCount = 0;
      int maxDepth = 0;
      bool hasExec = false;
      string invalidKind = "";
      InspectComponents(surf.Components, 1, kernel, ref totalCount, ref maxDepth, ref hasExec, ref invalidKind, surf.State);

      if (!string.IsNullOrEmpty(invalidKind))
      {
        surf.Valid = false;
        surf.ValidationCode = "unsupported-component:" + invalidKind;
        surf.MaxRisk = "high";
        surf.RequiresConfirm = true;
        return surf;
      }

      AgulUiSurfaceVerdict verdict = kernel != null
        ? kernel.UiValidateSurface(surf.Id, surf.Title, surf.Slot, totalCount, maxDepth, hasExec)
        : FallbackVerdict(surf.Id, surf.Title, surf.Slot, totalCount, maxDepth, hasExec);

      surf.Valid = verdict.Valid;
      surf.ValidationCode = verdict.Code;
      surf.MaxRisk = verdict.MaxRisk;
      surf.RequiresConfirm = verdict.RequiresConfirm;
      return surf;
    }

    private static AgulUiSurfaceVerdict FallbackVerdict(string id, string title, string slot, int count, int depth, bool hasExec)
    {
      AgulUiSurfaceVerdict v = new AgulUiSurfaceVerdict();
      v.Valid = !string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(title) && count >= 1 && count <= 64 && depth >= 1 && depth <= 6;
      v.Code = v.Valid ? "surface-ok" : "invalid-surface";
      v.MaxRisk = hasExec ? "high" : "low";
      v.RequiresConfirm = hasExec;
      return v;
    }

    private static void InspectComponents(
      List<object> list, int depth, AgulDesktopKernel kernel,
      ref int count, ref int maxDepth, ref bool hasExec, ref string invalidKind,
      Dictionary<string, object> state)
    {
      if (list == null) return;
      for (int i = 0; i < list.Count; i++)
      {
        Dictionary<string, object> c = list[i] as Dictionary<string, object>;
        if (c == null) continue;
        count++;
        if (depth > maxDepth) maxDepth = depth;

        string kind = JsonLite.GetStr(c, "kind", "");
        if (IsShorthandFieldKind(kind))
        {
          c["fieldType"] = kind;
          c["kind"] = "field";
          kind = "field";
        }
        string ftype = kind == "field" ? JsonLite.GetStr(c, "fieldType", JsonLite.GetStr(c, "type", "text")) : "";
        bool kindOk = kernel != null ? kernel.UiValidateKind(kind, ftype) : !string.IsNullOrEmpty(kind);
        if (!kindOk && string.IsNullOrEmpty(invalidKind))
        {
          invalidKind = string.IsNullOrEmpty(ftype) ? kind : (kind + ":" + ftype);
        }

        if (kind == "field")
        {
          string fid = JsonLite.GetStr(c, "id", "");
          if (!string.IsNullOrEmpty(fid) && !state.ContainsKey(fid))
          {
            object defVal;
            if (c.TryGetValue("default", out defVal) && defVal != null) state[fid] = defVal;
            else if (ftype == "checkbox") state[fid] = false;
            else if (ftype == "slider" || ftype == "number") state[fid] = JsonLite.GetDouble(c, "min", 0.0);
            else state[fid] = "";
          }
        }
        else if (kind == "checklist")
        {
          List<object> items = JsonLite.GetList(c, "items");
          if (items != null)
          {
            for (int k = 0; k < items.Count; k++)
            {
              Dictionary<string, object> it = items[k] as Dictionary<string, object>;
              if (it == null) continue;
              string iid = JsonLite.GetStr(it, "id", "item_" + k);
              string sk = "check_" + iid;
              if (!state.ContainsKey(sk)) state[sk] = JsonLite.GetBool(it, "checked", false);
            }
          }
        }
        else if (kind == "action_bar")
        {
          List<object> acts = JsonLite.GetList(c, "actions") ?? JsonLite.GetList(c, "buttons");
          if (acts != null)
          {
            for (int k = 0; k < acts.Count; k++)
            {
              Dictionary<string, object> a = acts[k] as Dictionary<string, object>;
              if (a != null && ResolveActionKind(a) == "exec_command") hasExec = true;
            }
          }
        }

        List<object> children = JsonLite.GetList(c, "components");
        if (children != null) InspectComponents(children, depth + 1, kernel, ref count, ref maxDepth, ref hasExec, ref invalidKind, state);

        List<object> fields = JsonLite.GetList(c, "fields");
        if (fields != null) InspectComponents(fields, depth + 1, kernel, ref count, ref maxDepth, ref hasExec, ref invalidKind, state);

        List<object> tabs = JsonLite.GetList(c, "tabs");
        if (tabs != null)
        {
          for (int t = 0; t < tabs.Count; t++)
          {
            Dictionary<string, object> td = tabs[t] as Dictionary<string, object>;
            if (td != null)
            {
              List<object> tComps = JsonLite.GetList(td, "components");
              if (tComps != null) InspectComponents(tComps, depth + 1, kernel, ref count, ref maxDepth, ref hasExec, ref invalidKind, state);
            }
          }
        }
      }
    }

    public static bool IsShorthandFieldKind(string kind)
    {
      return kind == "text" || kind == "textarea" || kind == "number" ||
             kind == "select" || kind == "checkbox" || kind == "slider";
    }

    public static string ResolveActionKind(Dictionary<string, object> a)
    {
      string ak = JsonLite.GetStr(a, "actionKind", "");
      if (!string.IsNullOrEmpty(ak)) return ak;
      string k = JsonLite.GetStr(a, "kind", JsonLite.GetStr(a, "type", ""));
      if (k == "emit_event" || k == "send_prompt" || k == "slash_cmd" || k == "exec_command") return k;
      return "emit_event";
    }

    public static string InterpolateTemplate(string template, Dictionary<string, object> state)
    {
      if (string.IsNullOrEmpty(template) || state == null) return template ?? "";
      string res = template;
      foreach (KeyValuePair<string, object> kv in state)
      {
        if (kv.Key.StartsWith("__", StringComparison.Ordinal)) continue;
        string val = kv.Value == null ? "" : Convert.ToString(kv.Value, CultureInfo.InvariantCulture);
        res = res.Replace("{{" + kv.Key + "}}", val);
      }
      return res;
    }

    public static Dictionary<string, object> PublicStateSnapshot(Dictionary<string, object> state)
    {
      Dictionary<string, object> clean = new Dictionary<string, object>(StringComparer.Ordinal);
      if (state == null) return clean;
      foreach (KeyValuePair<string, object> kv in state)
      {
        if (kv.Key.StartsWith("__", StringComparison.Ordinal)) continue;
        clean[kv.Key] = kv.Value;
      }
      return clean;
    }

    public static string DemoSurfaceJson()
    {
      return
        "{" +
        "\"version\":1," +
        "\"id\":\"repo-control-center\"," +
        "\"title\":\"AGUL Interactive Repo Control Center\"," +
        "\"subtitle\":\"Zero-rebuild native WPF surface validated by Pure-Alien AGUL kernel\"," +
        "\"slot\":\"both\"," +
        "\"components\":[" +
        "  {\"kind\":\"kpi_row\",\"items\":[" +
        "    {\"label\":\"Vitals\",\"value\":\"10.00 / 10\",\"delta\":\"PASS\",\"tone\":\"success\"}," +
        "    {\"label\":\"Leaf Plugins\",\"value\":\"15 / 15\",\"delta\":\"PIT >= 90%\",\"tone\":\"info\"}," +
        "    {\"label\":\"AGUL Ops\",\"value\":\"31 / 31\",\"delta\":\"Pure-Alien\",\"tone\":\"info\"}" +
        "  ]}," +
        "  {\"kind\":\"tabs\",\"id\":\"main_tabs\",\"tabs\":[" +
        "    {\"id\":\"t_cfg\",\"label\":\"Audit Config\",\"components\":[" +
        "      {\"kind\":\"form\",\"id\":\"audit_form\",\"title\":\"Self-Dogfood Audit Options\",\"fields\":[" +
        "        {\"kind\":\"field\",\"id\":\"target_module\",\"label\":\"Target Module\",\"fieldType\":\"select\",\"options\":[\"all\",\"dynamic_ui\",\"repo_maintainer\",\"dev_gate\",\"automation_scheduler\"],\"default\":\"dynamic_ui\"}," +
        "        {\"kind\":\"field\",\"id\":\"pit_threshold\",\"label\":\"Min PIT Score (bps)\",\"fieldType\":\"slider\",\"min\":9000,\"max\":10000,\"step\":100,\"default\":9500}," +
        "        {\"kind\":\"field\",\"id\":\"strict_caps\",\"label\":\"Enforce --strict-types --caps none\",\"fieldType\":\"checkbox\",\"default\":true}," +
        "        {\"kind\":\"field\",\"id\":\"focus_note\",\"label\":\"Focus Note\",\"fieldType\":\"text\",\"default\":\"Verify boundary mutants and zero-C hygiene\"}" +
        "      ]}," +
        "      {\"kind\":\"action_bar\",\"actions\":[" +
        "        {\"id\":\"run_audit\",\"label\":\"Send Config to Agent\",\"actionKind\":\"emit_event\",\"style\":\"primary\"}," +
        "        {\"id\":\"slash_verify\",\"label\":\"Run /verify\",\"actionKind\":\"slash_cmd\",\"slashCmd\":\"/verify\",\"style\":\"success\"}," +
        "        {\"id\":\"exec_pit\",\"label\":\"Run PIT (Confirm)\",\"actionKind\":\"exec_command\",\"command\":\"python scripts/run_pit.py --plugins {{target_module}}\",\"confirm\":true,\"style\":\"warn\"}" +
        "      ]}" +
        "    ]}," +
        "    {\"id\":\"t_tbl\",\"label\":\"Modules Table\",\"components\":[" +
        "      {\"kind\":\"table\",\"id\":\"mod_tbl\",\"title\":\"Core AGUL & Plugin Modules\",\"filterable\":true,\"columns\":[\"Module\",\"Layer\",\"Gate\"],\"rows\":[" +
        "        [\"dynamic_ui.aln\",\"Leaf Plugin\",\"caps=none + PIT >= 9000\"]," +
        "        [\"repo_maintainer.aln\",\"Leaf Plugin\",\"caps=none + PIT >= 9000\"]," +
        "        [\"dev_gate.aln\",\"Leaf Plugin\",\"caps=none + PIT >= 9000\"]," +
        "        [\"agul_kernel.aln\",\"AGUL Kernel\",\"31/31 JSONL ops\"]," +
        "        [\"win_touch_emit.aln\",\"AGUL Codegen\",\"WPF C# 5 emitter\"]" +
        "      ]}" +
        "    ]}," +
        "    {\"id\":\"t_chk\",\"label\":\"Release Checklist\",\"components\":[" +
        "      {\"kind\":\"progress\",\"label\":\"Dogfood Readiness\",\"value\":92,\"tone\":\"success\"}," +
        "      {\"kind\":\"checklist\",\"id\":\"rel_chk\",\"title\":\"Pre-Push Gates\",\"items\":[" +
        "        {\"id\":\"fmt\",\"label\":\"alien-fmt --check (100% pass)\",\"checked\":true}," +
        "        {\"id\":\"dual\",\"label\":\"Dual -O2 + gc64k tests pass\",\"checked\":true}," +
        "        {\"id\":\"pit\",\"label\":\"All leaf plugins PIT >= 9000 bps (0 unviable)\",\"checked\":true}," +
        "        {\"id\":\"ui\",\"label\":\"Visual WPF snapshot verified\",\"checked\":false}" +
        "      ]}" +
        "    ]}" +
        "  ]}" +
        "]" +
        "}";
    }
  }

  public sealed class DynamicUiStore : IDisposable
  {
    private readonly string _workspace;
    private readonly string _uiDir;
    private readonly AgulDesktopKernel _kernel;
    private readonly Action<Action> _dispatchUi;
    private FileSystemWatcher _watcher;
    public readonly List<DynamicUiSurface> Surfaces;
    public string SelectedSurfaceId;
    public event Action Changed;

    public DynamicUiStore(string workspace, AgulDesktopKernel kernel, Action<Action> dispatchUi)
    {
      _workspace = workspace ?? "";
      _uiDir = Path.Combine(Path.Combine(_workspace, ".alien-harness"), "ui");
      _kernel = kernel;
      _dispatchUi = dispatchUi ?? delegate(Action a) { a(); };
      Surfaces = new List<DynamicUiSurface>();
      SelectedSurfaceId = "";
      ReloadWorkspaceDir();
      TryStartWatcher();
    }

    public string UiDir { get { return _uiDir; } }

    public DynamicUiSurface FindById(string id)
    {
      for (int i = 0; i < Surfaces.Count; i++)
      {
        if (Surfaces[i].Id == id) return Surfaces[i];
      }
      return null;
    }

    public DynamicUiSurface UpsertFromJson(string rawJson, string sourcePath, bool selectIt)
    {
      Dictionary<string, object> prevState = null;
      Dictionary<string, object> probe = JsonLite.ParseObject(rawJson);
      string probeId = probe != null ? JsonLite.GetStr(probe, "id", "").Trim().ToLowerInvariant() : "";
      if (!string.IsNullOrEmpty(probeId))
      {
        DynamicUiSurface old = FindById(probeId);
        if (old != null) prevState = old.State;
      }

      DynamicUiSurface surf = DynamicUiEngine.ParseAndValidateSurface(rawJson, sourcePath, _kernel, prevState);
      if (string.IsNullOrEmpty(surf.Id)) surf.Id = "ui-" + Guid.NewGuid().ToString("N").Substring(0, 6);

      int existingIdx = -1;
      for (int i = 0; i < Surfaces.Count; i++)
      {
        if (Surfaces[i].Id == surf.Id) { existingIdx = i; break; }
      }
      if (existingIdx >= 0) Surfaces[existingIdx] = surf;
      else Surfaces.Insert(0, surf);

      if (selectIt || string.IsNullOrEmpty(SelectedSurfaceId)) SelectedSurfaceId = surf.Id;
      Notify();
      return surf;
    }

    public int ReloadWorkspaceDir()
    {
      if (string.IsNullOrEmpty(_uiDir) || !Directory.Exists(_uiDir)) return 0;
      TryStartWatcher();
      int loaded = 0;
      try
      {
        string[] files = Directory.GetFiles(_uiDir, "*.json");
        Array.Sort(files);
        for (int i = 0; i < files.Length; i++)
        {
          try
          {
            string raw = ReadSharedText(files[i]);
            if (string.IsNullOrWhiteSpace(raw)) continue;
            UpsertFromJson(raw, files[i], false);
            loaded++;
          }
          catch { }
        }
      }
      catch { }
      return loaded;
    }

    public DynamicUiSurface LoadDemoSurface()
    {
      return UpsertFromJson(DynamicUiEngine.DemoSurfaceJson(), "builtin:demo", true);
    }

    public bool RemoveSurface(string id)
    {
      for (int i = 0; i < Surfaces.Count; i++)
      {
        if (Surfaces[i].Id == id)
        {
          Surfaces.RemoveAt(i);
          if (SelectedSurfaceId == id) SelectedSurfaceId = Surfaces.Count > 0 ? Surfaces[0].Id : "";
          Notify();
          return true;
        }
      }
      return false;
    }

    private void TryStartWatcher()
    {
      if (_watcher != null || string.IsNullOrEmpty(_uiDir) || !Directory.Exists(_uiDir)) return;
      try
      {
        FileSystemWatcher w = new FileSystemWatcher(_uiDir, "*.json");
        w.NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.CreationTime;
        FileSystemEventHandler onEv = delegate { _dispatchUi(delegate { ReloadWorkspaceDir(); }); };
        w.Changed += onEv;
        w.Created += onEv;
        w.Renamed += delegate { _dispatchUi(delegate { ReloadWorkspaceDir(); }); };
        w.EnableRaisingEvents = true;
        _watcher = w;
      }
      catch { }
    }

    private static string ReadSharedText(string path)
    {
      using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
      using (StreamReader sr = new StreamReader(fs, Encoding.UTF8))
      {
        return sr.ReadToEnd();
      }
    }

    private void Notify() { Action cb = Changed; if (cb != null) cb(); }

    public void Dispose()
    {
      if (_watcher != null)
      {
        try { _watcher.EnableRaisingEvents = false; _watcher.Dispose(); } catch { }
        _watcher = null;
      }
    }
  }

  public static class DynamicUiRenderer
  {
    private static readonly SolidColorBrush BgSurface = MkBrush(0x1E, 0x22, 0x2C);
    private static readonly SolidColorBrush BgCard = MkBrush(0x25, 0x2A, 0x36);
    private static readonly SolidColorBrush BgInput = MkBrush(0x18, 0x1A, 0x21);
    private static readonly SolidColorBrush BgHeader = MkBrush(0x2C, 0x33, 0x44);
    private static readonly SolidColorBrush BgRowAlt = MkBrush(0x21, 0x25, 0x30);
    private static readonly SolidColorBrush BgRowSel = MkBrush(0x1C, 0x3A, 0x5E);
    private static readonly SolidColorBrush BgAccent = MkBrush(0x0A, 0x84, 0xFF);
    private static readonly SolidColorBrush BgGreen = MkBrush(0x1F, 0x8B, 0x4C);
    private static readonly SolidColorBrush BgAmber = MkBrush(0xB4, 0x69, 0x0E);
    private static readonly SolidColorBrush BgRed = MkBrush(0xC0, 0x39, 0x2B);
    private static readonly SolidColorBrush FgPrimary = MkBrush(0xF3, 0xF5, 0xF8);
    private static readonly SolidColorBrush FgMuted = MkBrush(0x9A, 0xA4, 0xB2);
    private static readonly SolidColorBrush BorderSubtle = MkBrush(0x36, 0x3C, 0x4A);

    public static Border BuildSurfaceVisual(
      DynamicUiSurface surface, AgulDesktopKernel kernel,
      Action<string> onDispatchToAgent, Action onRerender)
    {
      StackPanel root = new StackPanel();

      // Header row
      DockPanel hdr = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
      Button jsonBtn = MkBtn(surface.ShowRawJson ? "Hide JSON" : "JSON", BgCard, delegate
      {
        surface.ShowRawJson = !surface.ShowRawJson;
        if (onRerender != null) onRerender();
      });
      jsonBtn.Padding = new Thickness(6, 2, 6, 2);
      DockPanel.SetDock(jsonBtn, Dock.Right);
      hdr.Children.Add(jsonBtn);

      Button cpBtn = MkBtn("Copy", BgCard, delegate { SafeCopy(surface.RawJson); });
      cpBtn.Padding = new Thickness(6, 2, 6, 2);
      DockPanel.SetDock(cpBtn, Dock.Right);
      hdr.Children.Add(cpBtn);

      Border badge = new Border
      {
        Background = surface.Valid ? BgGreen : BgRed,
        CornerRadius = new CornerRadius(4),
        Padding = new Thickness(6, 2, 6, 2),
        Margin = new Thickness(0, 0, 6, 0),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock
        {
          Text = surface.Valid ? "AGUL UI" : "BLOCKED",
          FontSize = 9, FontWeight = FontWeights.Bold, Foreground = FgPrimary
        }
      };
      DockPanel.SetDock(badge, Dock.Left);
      hdr.Children.Add(badge);

      StackPanel titleCol = new StackPanel();
      titleCol.Children.Add(new TextBlock
      {
        Text = string.IsNullOrEmpty(surface.Title) ? surface.Id : surface.Title,
        FontSize = 13, FontWeight = FontWeights.Bold, Foreground = FgPrimary, TextWrapping = TextWrapping.Wrap
      });
      if (!string.IsNullOrEmpty(surface.Subtitle))
      {
        titleCol.Children.Add(new TextBlock
        {
          Text = surface.Subtitle, FontSize = 10, Foreground = FgMuted, TextWrapping = TextWrapping.Wrap
        });
      }
      hdr.Children.Add(titleCol);
      root.Children.Add(hdr);

      if (!surface.Valid)
      {
        root.Children.Add(MkSelectableText("AGUL fail-closed validation rejected this surface: " + surface.ValidationCode, FgPrimary, 11, null));
        return WrapSurface(root, BgRed);
      }

      if (surface.PendingConfirm != null)
      {
        DynamicUiPendingAction pa = surface.PendingConfirm;
        StackPanel confSp = new StackPanel();
        confSp.Children.Add(new TextBlock
        {
          Text = "Confirm High-Risk Action: " + pa.Label + " (" + pa.ActionKind + ")",
          FontSize = 11, FontWeight = FontWeights.Bold, Foreground = FgPrimary, TextWrapping = TextWrapping.Wrap
        });
        confSp.Children.Add(MkSelectableText(pa.Payload, FgPrimary, 10, new FontFamily("Consolas")));
        WrapPanel cBtns = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        cBtns.Children.Add(MkBtn("Confirm & Dispatch", BgGreen, delegate
        {
          surface.PendingConfirm = null;
          ExecuteAction(surface, pa.ActionId, pa.Label, pa.ActionKind, pa.PromptTemplate, pa.SlashCmd, pa.Payload, true, kernel, onDispatchToAgent, onRerender);
        }));
        cBtns.Children.Add(MkBtn("Cancel", BgCard, delegate
        {
          surface.PendingConfirm = null;
          surface.LastStatusNote = "Cancelled: " + pa.Label;
          if (onRerender != null) onRerender();
        }));
        confSp.Children.Add(cBtns);
        root.Children.Add(new Border
        {
          Background = BgAmber, CornerRadius = new CornerRadius(6), Padding = new Thickness(8),
          Margin = new Thickness(0, 0, 0, 8), Child = confSp
        });
      }

      RenderComponentList(root, surface.Components, surface, kernel, onDispatchToAgent, onRerender);

      if (!string.IsNullOrEmpty(surface.LastStatusNote))
      {
        root.Children.Add(new TextBlock
        {
          Text = surface.LastStatusNote, FontSize = 10, Foreground = FgMuted,
          Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap
        });
      }

      if (surface.ShowRawJson)
      {
        TextBox rawBox = MkSelectableText(surface.RawJson, FgMuted, 10, new FontFamily("Consolas"));
        rawBox.Margin = new Thickness(0, 6, 0, 0);
        root.Children.Add(new Border
        {
          Background = BgInput, BorderBrush = BorderSubtle, BorderThickness = new Thickness(1),
          CornerRadius = new CornerRadius(6), Padding = new Thickness(6), Margin = new Thickness(0, 4, 0, 0), Child = rawBox
        });
      }

      return WrapSurface(root, BgAccent);
    }

    private static void RenderComponentList(
      StackPanel parent, List<object> comps, DynamicUiSurface surface,
      AgulDesktopKernel kernel, Action<string> onDispatchToAgent, Action onRerender)
    {
      if (comps == null) return;
      for (int i = 0; i < comps.Count; i++)
      {
        Dictionary<string, object> c = comps[i] as Dictionary<string, object>;
        if (c == null) continue;
        UIElement el = BuildComponent(c, surface, kernel, onDispatchToAgent, onRerender, i);
        if (el != null) parent.Children.Add(el);
      }
    }

    private static UIElement BuildComponent(
      Dictionary<string, object> c, DynamicUiSurface surface,
      AgulDesktopKernel kernel, Action<string> onDispatchToAgent, Action onRerender, int idx)
    {
      string kind = JsonLite.GetStr(c, "kind", "");
      if (kind == "markdown")
      {
        string txt = JsonLite.GetStr(c, "text", JsonLite.GetStr(c, "content", JsonLite.GetStr(c, "body", "")));
        string tone = JsonLite.GetStr(c, "tone", "");
        Border b = new Border
        {
          Background = BgCard,
          BorderBrush = ToneBrush(tone),
          BorderThickness = new Thickness(string.IsNullOrEmpty(tone) ? 1 : 3, 1, 1, 1),
          CornerRadius = new CornerRadius(6),
          Padding = new Thickness(8, 6, 8, 6),
          Margin = new Thickness(0, 0, 0, 6),
          Child = MkSelectableText(txt, FgPrimary, 12, null)
        };
        return b;
      }
      if (kind == "kpi_row")
      {
        WrapPanel wp = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        List<object> items = JsonLite.GetList(c, "items") ?? JsonLite.GetList(c, "metrics");
        if (items != null)
        {
          for (int i = 0; i < items.Count; i++)
          {
            Dictionary<string, object> it = items[i] as Dictionary<string, object>;
            if (it == null) continue;
            StackPanel kp = new StackPanel();
            string kLbl = JsonLite.GetStr(it, "label", JsonLite.GetStr(it, "name", JsonLite.GetStr(it, "title", "")));
            kp.Children.Add(new TextBlock { Text = kLbl, FontSize = 10, Foreground = FgMuted });
            kp.Children.Add(new TextBlock { Text = JsonLite.GetStr(it, "value", ""), FontSize = 15, FontWeight = FontWeights.Bold, Foreground = FgPrimary });
            string delta = JsonLite.GetStr(it, "delta", "");
            if (!string.IsNullOrEmpty(delta))
            {
              kp.Children.Add(new TextBlock { Text = delta, FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = ToneBrush(JsonLite.GetStr(it, "tone", "info")) });
            }
            wp.Children.Add(new Border
            {
              Background = BgCard, BorderBrush = ToneBrush(JsonLite.GetStr(it, "tone", "")),
              BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
              Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 0, 6, 6), MinWidth = 100, Child = kp
            });
          }
        }
        return wp;
      }
      if (kind == "progress")
      {
        string lbl = JsonLite.GetStr(c, "label", "Progress");
        int val = Math.Max(0, Math.Min(100, JsonLite.GetInt(c, "value", 0)));
        Brush barBrush = ToneBrush(JsonLite.GetStr(c, "tone", "info"));
        StackPanel sp = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
        DockPanel row = new DockPanel();
        TextBlock pct = new TextBlock { Text = val + "%", FontSize = 11, FontWeight = FontWeights.Bold, Foreground = FgPrimary };
        DockPanel.SetDock(pct, Dock.Right);
        row.Children.Add(pct);
        row.Children.Add(new TextBlock { Text = lbl, FontSize = 11, Foreground = FgPrimary });
        sp.Children.Add(row);

        Grid track = new Grid { Height = 8, Margin = new Thickness(0, 4, 0, 0), Background = BgInput };
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(val, GridUnitType.Star) });
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100 - val, GridUnitType.Star) });
        Border fill = new Border { Background = barBrush, CornerRadius = new CornerRadius(4) };
        Grid.SetColumn(fill, 0);
        track.Children.Add(fill);
        sp.Children.Add(new Border { CornerRadius = new CornerRadius(4), ClipToBounds = true, Child = track });
        return sp;
      }
      if (kind == "tabs")
      {
        string tid = JsonLite.GetStr(c, "id", "tabs_" + idx);
        string sk = "__tab_" + tid;
        List<object> tabs = JsonLite.GetList(c, "tabs");
        if (tabs == null || tabs.Count == 0) return null;
        int activeIdx = 0;
        object curObj;
        if (surface.State.TryGetValue(sk, out curObj))
        {
          try { activeIdx = Convert.ToInt32(curObj, CultureInfo.InvariantCulture); } catch { activeIdx = 0; }
        }
        if (activeIdx < 0 || activeIdx >= tabs.Count) activeIdx = 0;

        StackPanel sp = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
        WrapPanel bar = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        for (int t = 0; t < tabs.Count; t++)
        {
          Dictionary<string, object> td = tabs[t] as Dictionary<string, object>;
          if (td == null) continue;
          int capturedT = t;
          string tLbl = JsonLite.GetStr(td, "label", "Tab " + (t + 1));
          bar.Children.Add(MkBtn(tLbl, t == activeIdx ? BgAccent : BgCard, delegate
          {
            surface.State[sk] = capturedT;
            if (onRerender != null) onRerender();
          }));
        }
        sp.Children.Add(bar);

        Dictionary<string, object> activeTab = tabs[activeIdx] as Dictionary<string, object>;
        if (activeTab != null)
        {
          StackPanel inner = new StackPanel();
          RenderComponentList(inner, JsonLite.GetList(activeTab, "components"), surface, kernel, onDispatchToAgent, onRerender);
          sp.Children.Add(inner);
        }
        return sp;
      }
      if (kind == "table")
      {
        return BuildTableComponent(c, surface, onRerender, idx);
      }
      if (kind == "checklist")
      {
        return BuildChecklistComponent(c, surface, onRerender, idx);
      }
      if (kind == "card" || kind == "form")
      {
        StackPanel inner = new StackPanel();
        string title = JsonLite.GetStr(c, "title", "");
        if (!string.IsNullOrEmpty(title))
        {
          inner.Children.Add(new TextBlock { Text = title, FontSize = 12, FontWeight = FontWeights.Bold, Foreground = FgPrimary, Margin = new Thickness(0, 0, 0, 6) });
        }
        RenderComponentList(inner, JsonLite.GetList(c, "fields"), surface, kernel, onDispatchToAgent, onRerender);
        RenderComponentList(inner, JsonLite.GetList(c, "components"), surface, kernel, onDispatchToAgent, onRerender);
        return new Border
        {
          Background = BgCard, BorderBrush = BorderSubtle, BorderThickness = new Thickness(1),
          CornerRadius = new CornerRadius(6), Padding = new Thickness(8), Margin = new Thickness(0, 0, 0, 6), Child = inner
        };
      }
      if (kind == "field")
      {
        return BuildFieldComponent(c, surface, idx);
      }
      if (kind == "code")
      {
        string title = JsonLite.GetStr(c, "title", JsonLite.GetStr(c, "language", "code"));
        string code = JsonLite.GetStr(c, "code", JsonLite.GetStr(c, "content", ""));
        StackPanel sp = new StackPanel();
        DockPanel hd = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        Button cp = MkBtn("Copy", BgCard, delegate { SafeCopy(code); });
        cp.Padding = new Thickness(6, 1, 6, 1);
        DockPanel.SetDock(cp, Dock.Right);
        hd.Children.Add(cp);
        hd.Children.Add(new TextBlock { Text = title, FontSize = 10, FontWeight = FontWeights.Bold, Foreground = FgMuted, VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(hd);
        sp.Children.Add(MkSelectableText(code, FgPrimary, 10, new FontFamily("Consolas")));
        return new Border
        {
          Background = BgInput, BorderBrush = BorderSubtle, BorderThickness = new Thickness(1),
          CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0, 0, 0, 6), Child = sp
        };
      }
      if (kind == "action_bar")
      {
        WrapPanel wp = new WrapPanel { Margin = new Thickness(0, 2, 0, 4) };
        List<object> acts = JsonLite.GetList(c, "actions") ?? JsonLite.GetList(c, "buttons");
        if (acts != null)
        {
          for (int i = 0; i < acts.Count; i++)
          {
            Dictionary<string, object> a = acts[i] as Dictionary<string, object>;
            if (a == null) continue;
            string aid = JsonLite.GetStr(a, "id", "act_" + i).Trim().ToLowerInvariant();
            string lbl = JsonLite.GetStr(a, "label", JsonLite.GetStr(a, "title", aid));
            string akind = DynamicUiEngine.ResolveActionKind(a);
            string ptmpl = JsonLite.GetStr(a, "promptTemplate", "");
            string scmd = JsonLite.GetStr(a, "slashCmd", "");
            string cmdTxt = JsonLite.GetStr(a, "command", "");
            bool reqConf = JsonLite.GetBool(a, "confirm", false) || akind == "exec_command";
            Brush bg = StyleBrush(JsonLite.GetStr(a, "style", "primary"));

            wp.Children.Add(MkBtn(lbl, bg, delegate
            {
              string payload;
              if (akind == "exec_command")
                payload = DynamicUiEngine.InterpolateTemplate(cmdTxt, surface.State);
              else if (akind == "slash_cmd")
                payload = scmd;
              else if (akind == "send_prompt")
                payload = DynamicUiEngine.InterpolateTemplate(ptmpl, surface.State);
              else
                payload = JsonLite.Stringify(DynamicUiEngine.PublicStateSnapshot(surface.State));

              if (reqConf)
              {
                DynamicUiPendingAction pa = new DynamicUiPendingAction();
                pa.ActionId = aid;
                pa.Label = lbl;
                pa.ActionKind = akind;
                pa.Payload = payload;
                pa.PromptTemplate = ptmpl;
                pa.SlashCmd = scmd;
                surface.PendingConfirm = pa;
                if (onRerender != null) onRerender();
                return;
              }
              ExecuteAction(surface, aid, lbl, akind, ptmpl, scmd, payload, false, kernel, onDispatchToAgent, onRerender);
            }));
          }
        }
        return wp;
      }
      return null;
    }

    private static UIElement BuildTableComponent(Dictionary<string, object> c, DynamicUiSurface surface, Action onRerender, int idx)
    {
      string tid = JsonLite.GetStr(c, "id", "tbl_" + idx);
      string title = JsonLite.GetStr(c, "title", "");
      bool filterable = JsonLite.GetBool(c, "filterable", true);
      List<object> colsObj = JsonLite.GetList(c, "columns") ?? new List<object>();
      List<object> rowsObj = JsonLite.GetList(c, "rows") ?? new List<object>();

      List<string> cols = new List<string>();
      for (int i = 0; i < colsObj.Count; i++) cols.Add(Convert.ToString(colsObj[i], CultureInfo.InvariantCulture));
      if (cols.Count == 0) return null;

      string filterKey = "__tbl_filter_" + tid;
      string sortColKey = "__tbl_sortcol_" + tid;
      string sortAscKey = "__tbl_sortasc_" + tid;
      string selKey = tid + "_selected";

      string query = surface.State.ContainsKey(filterKey) ? Convert.ToString(surface.State[filterKey], CultureInfo.InvariantCulture) : "";
      int sortCol = surface.State.ContainsKey(sortColKey) ? Convert.ToInt32(surface.State[sortColKey], CultureInfo.InvariantCulture) : -1;
      bool sortAsc = !surface.State.ContainsKey(sortAscKey) || Convert.ToBoolean(surface.State[sortAscKey], CultureInfo.InvariantCulture);

      List<List<string>> rows = new List<List<string>>();
      for (int r = 0; r < rowsObj.Count; r++)
      {
        List<object> rList = rowsObj[r] as List<object>;
        Dictionary<string, object> rDict = rowsObj[r] as Dictionary<string, object>;
        if (rList == null && rDict == null) continue;
        List<string> cells = new List<string>();
        bool match = string.IsNullOrEmpty(query);
        for (int k = 0; k < cols.Count; k++)
        {
          string val = "";
          if (rList != null)
            val = k < rList.Count && rList[k] != null ? Convert.ToString(rList[k], CultureInfo.InvariantCulture) : "";
          else if (rDict != null)
            val = JsonLite.GetStr(rDict, cols[k], "");
          cells.Add(val);
          if (!match && val.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0) match = true;
        }
        if (match) rows.Add(cells);
      }

      if (sortCol >= 0 && sortCol < cols.Count)
      {
        int sc = sortCol;
        bool asc = sortAsc;
        rows.Sort(delegate(List<string> a, List<string> b)
        {
          int cmp = string.Compare(a[sc], b[sc], StringComparison.OrdinalIgnoreCase);
          return asc ? cmp : -cmp;
        });
      }

      StackPanel sp = new StackPanel();
      DockPanel top = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
      Button csvBtn = MkBtn("Copy CSV", BgCard, delegate
      {
        StringBuilder sb = new StringBuilder();
        sb.Append(string.Join(",", cols.ToArray())).Append('\n');
        for (int r = 0; r < rows.Count; r++) sb.Append(string.Join(",", rows[r].ToArray())).Append('\n');
        SafeCopy(sb.ToString());
      });
      csvBtn.Padding = new Thickness(6, 1, 6, 1);
      DockPanel.SetDock(csvBtn, Dock.Right);
      top.Children.Add(csvBtn);
      top.Children.Add(new TextBlock
      {
        Text = (string.IsNullOrEmpty(title) ? "Table" : title) + " (" + rows.Count + "/" + rowsObj.Count + ")",
        FontSize = 11, FontWeight = FontWeights.Bold, Foreground = FgPrimary, VerticalAlignment = VerticalAlignment.Center
      });
      sp.Children.Add(top);

      if (filterable)
      {
        TextBox fb = new TextBox
        {
          Text = query, Background = BgInput, Foreground = FgPrimary, CaretBrush = FgPrimary,
          BorderBrush = BorderSubtle, BorderThickness = new Thickness(1), Padding = new Thickness(6, 3, 6, 3),
          FontSize = 11, Margin = new Thickness(0, 0, 0, 6)
        };
        fb.KeyDown += delegate(object s, KeyEventArgs e)
        {
          if (e.Key == Key.Enter)
          {
            surface.State[filterKey] = fb.Text ?? "";
            if (onRerender != null) onRerender();
            e.Handled = true;
          }
        };
        fb.LostFocus += delegate
        {
          if ((fb.Text ?? "") != query)
          {
            surface.State[filterKey] = fb.Text ?? "";
            if (onRerender != null) onRerender();
          }
        };
        sp.Children.Add(fb);
      }

      Grid grid = new Grid();
      for (int k = 0; k < cols.Count; k++)
      {
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
      }
      grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
      for (int k = 0; k < cols.Count; k++)
      {
        int capK = k;
        string hdrTxt = cols[k] + (sortCol == k ? (sortAsc ? " ^" : " v") : "");
        Button hb = MkBtn(hdrTxt, BgHeader, delegate
        {
          if (sortCol == capK) surface.State[sortAscKey] = !sortAsc;
          else { surface.State[sortColKey] = capK; surface.State[sortAscKey] = true; }
          if (onRerender != null) onRerender();
        });
        hb.HorizontalAlignment = HorizontalAlignment.Stretch;
        hb.HorizontalContentAlignment = HorizontalAlignment.Left;
        hb.Margin = new Thickness(0, 0, 1, 1);
        hb.Padding = new Thickness(6, 4, 6, 4);
        Grid.SetRow(hb, 0);
        Grid.SetColumn(hb, k);
        grid.Children.Add(hb);
      }

      string curSel = surface.State.ContainsKey(selKey) ? Convert.ToString(surface.State[selKey], CultureInfo.InvariantCulture) : "";
      int maxRows = Math.Min(rows.Count, 40);
      for (int r = 0; r < maxRows; r++)
      {
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        List<string> cells = rows[r];
        string rowKey = cells.Count > 0 ? cells[0] : ("row_" + r);
        bool isSel = rowKey == curSel && !string.IsNullOrEmpty(curSel);
        Brush rBg = isSel ? BgRowSel : ((r % 2 == 1) ? BgRowAlt : BgCard);
        for (int k = 0; k < cols.Count; k++)
        {
          Border cellBd = new Border
          {
            Background = rBg, BorderBrush = BorderSubtle, BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(6, 4, 6, 4), Cursor = Cursors.Hand,
            Child = new TextBlock { Text = cells[k], FontSize = 11, Foreground = FgPrimary, TextWrapping = TextWrapping.Wrap }
          };
          string capRowKey = rowKey;
          List<string> capCells = cells;
          cellBd.MouseLeftButtonUp += delegate
          {
            surface.State[selKey] = capRowKey;
            surface.State["selected_row"] = string.Join(" | ", capCells.ToArray());
            surface.LastStatusNote = "Selected row: " + capRowKey;
            if (onRerender != null) onRerender();
          };
          Grid.SetRow(cellBd, r + 1);
          Grid.SetColumn(cellBd, k);
          grid.Children.Add(cellBd);
        }
      }

      sp.Children.Add(grid);
      return new Border
      {
        Background = BgCard, BorderBrush = BorderSubtle, BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(6), Padding = new Thickness(8), Margin = new Thickness(0, 0, 0, 6), Child = sp
      };
    }

    private static UIElement BuildChecklistComponent(Dictionary<string, object> c, DynamicUiSurface surface, Action onRerender, int idx)
    {
      string title = JsonLite.GetStr(c, "title", "Checklist");
      List<object> items = JsonLite.GetList(c, "items") ?? new List<object>();
      int done = 0;
      for (int i = 0; i < items.Count; i++)
      {
        Dictionary<string, object> it = items[i] as Dictionary<string, object>;
        if (it == null) continue;
        string sk = "check_" + JsonLite.GetStr(it, "id", "item_" + i);
        if (surface.State.ContainsKey(sk) && Convert.ToBoolean(surface.State[sk], CultureInfo.InvariantCulture)) done++;
      }

      StackPanel sp = new StackPanel();
      sp.Children.Add(new TextBlock
      {
        Text = title + " (" + done + " / " + items.Count + " done)",
        FontSize = 11, FontWeight = FontWeights.Bold, Foreground = FgPrimary, Margin = new Thickness(0, 0, 0, 4)
      });
      for (int i = 0; i < items.Count; i++)
      {
        Dictionary<string, object> it = items[i] as Dictionary<string, object>;
        if (it == null) continue;
        string iid = JsonLite.GetStr(it, "id", "item_" + i);
        string sk = "check_" + iid;
        bool isChk = surface.State.ContainsKey(sk) && Convert.ToBoolean(surface.State[sk], CultureInfo.InvariantCulture);
        CheckBox cb = new CheckBox
        {
          Content = JsonLite.GetStr(it, "label", iid),
          IsChecked = isChk,
          Foreground = FgPrimary,
          FontSize = 11,
          Margin = new Thickness(0, 2, 0, 2)
        };
        cb.Checked += delegate { surface.State[sk] = true; if (onRerender != null) onRerender(); };
        cb.Unchecked += delegate { surface.State[sk] = false; if (onRerender != null) onRerender(); };
        sp.Children.Add(cb);
      }
      return new Border
      {
        Background = BgCard, BorderBrush = BorderSubtle, BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(6), Padding = new Thickness(8), Margin = new Thickness(0, 0, 0, 6), Child = sp
      };
    }

    private static UIElement BuildFieldComponent(Dictionary<string, object> c, DynamicUiSurface surface, int idx)
    {
      string fid = JsonLite.GetStr(c, "id", "field_" + idx);
      string lbl = JsonLite.GetStr(c, "label", JsonLite.GetStr(c, "title", JsonLite.GetStr(c, "name", fid)));
      string ftype = JsonLite.GetStr(c, "fieldType", JsonLite.GetStr(c, "type", "text"));
      StackPanel sp = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };

      if (ftype == "checkbox")
      {
        bool cur = surface.State.ContainsKey(fid) && Convert.ToBoolean(surface.State[fid], CultureInfo.InvariantCulture);
        CheckBox cb = new CheckBox { Content = lbl, IsChecked = cur, Foreground = FgPrimary, FontSize = 11 };
        cb.Checked += delegate { surface.State[fid] = true; };
        cb.Unchecked += delegate { surface.State[fid] = false; };
        sp.Children.Add(cb);
        return sp;
      }

      if (ftype == "slider")
      {
        double min = JsonLite.GetDouble(c, "min", 0.0);
        double max = JsonLite.GetDouble(c, "max", 100.0);
        double step = JsonLite.GetDouble(c, "step", 1.0);
        double cur = surface.State.ContainsKey(fid) ? Convert.ToDouble(surface.State[fid], CultureInfo.InvariantCulture) : min;
        DockPanel hd = new DockPanel();
        TextBlock valLbl = new TextBlock { Text = cur.ToString("0.##", CultureInfo.InvariantCulture), FontSize = 11, FontWeight = FontWeights.Bold, Foreground = BgAccent };
        DockPanel.SetDock(valLbl, Dock.Right);
        hd.Children.Add(valLbl);
        hd.Children.Add(new TextBlock { Text = lbl, FontSize = 11, Foreground = FgMuted });
        sp.Children.Add(hd);

        Slider sl = new Slider { Minimum = min, Maximum = max, Value = cur, TickFrequency = step, IsSnapToTickEnabled = step > 0 };
        sl.ValueChanged += delegate
        {
          surface.State[fid] = sl.Value;
          valLbl.Text = sl.Value.ToString("0.##", CultureInfo.InvariantCulture);
        };
        sp.Children.Add(sl);
        return sp;
      }

      sp.Children.Add(new TextBlock { Text = lbl, FontSize = 11, Foreground = FgMuted, Margin = new Thickness(0, 0, 0, 2) });

      if (ftype == "select")
      {
        ComboBox box = new ComboBox { FontSize = 11 };
        List<object> opts = JsonLite.GetList(c, "options") ?? new List<object>();
        string cur = surface.State.ContainsKey(fid) ? Convert.ToString(surface.State[fid], CultureInfo.InvariantCulture) : "";
        int selIdx = 0;
        for (int i = 0; i < opts.Count; i++)
        {
          string opt = Convert.ToString(opts[i], CultureInfo.InvariantCulture);
          box.Items.Add(opt);
          if (opt == cur) selIdx = i;
        }
        if (box.Items.Count > 0) box.SelectedIndex = selIdx;
        box.SelectionChanged += delegate
        {
          if (box.SelectedItem != null) surface.State[fid] = box.SelectedItem.ToString();
        };
        sp.Children.Add(box);
        return sp;
      }

      string curTxt = surface.State.ContainsKey(fid) ? Convert.ToString(surface.State[fid], CultureInfo.InvariantCulture) : "";
      TextBox tb = new TextBox
      {
        Text = curTxt, Background = BgInput, Foreground = FgPrimary, CaretBrush = FgPrimary,
        BorderBrush = BorderSubtle, BorderThickness = new Thickness(1), Padding = new Thickness(6, 4, 6, 4),
        FontSize = 11, AcceptsReturn = (ftype == "textarea"),
        TextWrapping = (ftype == "textarea") ? TextWrapping.Wrap : TextWrapping.NoWrap,
        MinHeight = (ftype == "textarea") ? 54 : 24
      };
      tb.TextChanged += delegate { surface.State[fid] = tb.Text ?? ""; };
      sp.Children.Add(tb);
      return sp;
    }

    public static void ExecuteAction(
      DynamicUiSurface surface, string actionId, string label, string actionKind,
      string promptTemplate, string slashCmd, string payload, bool confirmed,
      AgulDesktopKernel kernel, Action<string> onDispatchToAgent, Action onRerender)
    {
      AgulUiActionCheck chk = kernel != null
        ? kernel.UiFormatEvent(surface.Id, actionId, actionKind, confirmed, payload)
        : new AgulUiActionCheck { Allowed = true, Code = "action-allowed", Risk = "low", Envelope = payload };

      if (!chk.Allowed)
      {
        surface.LastStatusNote = "[BLOCKED] " + chk.Code + " (" + chk.Risk + ")";
        if (onRerender != null) onRerender();
        return;
      }

      string outbound = chk.Envelope;
      if (actionKind == "slash_cmd" && !string.IsNullOrEmpty(slashCmd)) outbound = slashCmd;
      else if (actionKind == "send_prompt" && !string.IsNullOrEmpty(payload)) outbound = payload;

      surface.LastStatusNote = "Dispatched '" + label + "' (" + actionKind + ")";
      if (onDispatchToAgent != null && !string.IsNullOrEmpty(outbound)) onDispatchToAgent(outbound);
      if (onRerender != null) onRerender();
    }

    private static Border WrapSurface(UIElement child, Brush border)
    {
      return new Border
      {
        Background = BgSurface, BorderBrush = border, BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(8), Padding = new Thickness(10),
        Margin = new Thickness(0, 6, 0, 8), Child = child
      };
    }

    private static Brush ToneBrush(string tone)
    {
      if (tone == "success") return BgGreen;
      if (tone == "warn") return BgAmber;
      if (tone == "danger") return BgRed;
      if (tone == "info") return BgAccent;
      return BorderSubtle;
    }

    private static Brush StyleBrush(string style)
    {
      if (style == "success") return BgGreen;
      if (style == "warn") return BgAmber;
      if (style == "danger") return BgRed;
      if (style == "secondary") return BgCard;
      return BgAccent;
    }

    private static TextBox MkSelectableText(string text, Brush fg, double fontSize, FontFamily font)
    {
      TextBox tb = new TextBox();
      tb.Text = text ?? "";
      tb.Foreground = fg;
      tb.Background = Brushes.Transparent;
      tb.BorderThickness = new Thickness(0);
      tb.Padding = new Thickness(0);
      tb.FontSize = fontSize;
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

    private static Button MkBtn(string label, Brush bg, Action onClick)
    {
      Button b = new Button
      {
        Content = label, Background = bg, Foreground = FgPrimary,
        BorderThickness = new Thickness(0), Padding = new Thickness(8, 4, 8, 4),
        Margin = new Thickness(0, 0, 5, 4), FontSize = 11, FontWeight = FontWeights.SemiBold, Cursor = Cursors.Hand
      };
      b.Click += delegate { if (onClick != null) onClick(); };
      return b;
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
  }
}
