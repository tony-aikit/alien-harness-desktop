// windows/AlienHarnessADE/JsonLite.cs -- Zero-dependency strict ASCII JSON parser/serializer (C# 5).
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace AlienHarnessADE
{
  public static class JsonLite
  {
    public static object Parse(string text)
    {
      if (string.IsNullOrEmpty(text)) return null;
      int pos = 0;
      object val = ParseValue(text, ref pos);
      SkipWs(text, ref pos);
      return val;
    }

    public static Dictionary<string, object> ParseObject(string text)
    {
      return Parse(text) as Dictionary<string, object>;
    }

    public static string Stringify(object value)
    {
      StringBuilder sb = new StringBuilder(128);
      WriteValue(sb, value);
      return sb.ToString();
    }

    public static string GetStr(Dictionary<string, object> obj, string key, string fallback)
    {
      if (obj == null) return fallback;
      object v;
      if (!obj.TryGetValue(key, out v) || v == null) return fallback;
      string s = v as string;
      return s != null ? s : Convert.ToString(v, CultureInfo.InvariantCulture);
    }

    public static bool GetBool(Dictionary<string, object> obj, string key, bool fallback)
    {
      if (obj == null) return fallback;
      object v;
      if (!obj.TryGetValue(key, out v) || v == null) return fallback;
      if (v is bool) return (bool)v;
      string s = v as string;
      if (s != null)
      {
        if (string.Equals(s, "true", StringComparison.OrdinalIgnoreCase)) return true;
        if (string.Equals(s, "false", StringComparison.OrdinalIgnoreCase)) return false;
      }
      return fallback;
    }

    public static int GetInt(Dictionary<string, object> obj, string key, int fallback)
    {
      if (obj == null) return fallback;
      object v;
      if (!obj.TryGetValue(key, out v) || v == null) return fallback;
      if (v is int) return (int)v;
      if (v is long) return (int)(long)v;
      if (v is double) return (int)(double)v;
      int parsed;
      if (int.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed))
        return parsed;
      return fallback;
    }

    public static double GetDouble(Dictionary<string, object> obj, string key, double fallback)
    {
      if (obj == null) return fallback;
      object v;
      if (!obj.TryGetValue(key, out v) || v == null) return fallback;
      if (v is double) return (double)v;
      if (v is long) return (double)(long)v;
      if (v is int) return (double)(int)v;
      double parsed;
      if (double.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out parsed))
        return parsed;
      return fallback;
    }

    public static Dictionary<string, object> GetDict(Dictionary<string, object> obj, string key)
    {
      if (obj == null) return null;
      object v;
      if (!obj.TryGetValue(key, out v)) return null;
      return v as Dictionary<string, object>;
    }

    public static List<object> GetList(Dictionary<string, object> obj, string key)
    {
      if (obj == null) return null;
      object v;
      if (!obj.TryGetValue(key, out v)) return null;
      return v as List<object>;
    }

    private static void SkipWs(string s, ref int pos)
    {
      while (pos < s.Length)
      {
        char c = s[pos];
        if (c == ' ' || c == '\t' || c == '\r' || c == '\n') pos++;
        else break;
      }
    }

    private static object ParseValue(string s, ref int pos)
    {
      SkipWs(s, ref pos);
      if (pos >= s.Length) return null;
      char c = s[pos];
      if (c == '{') return ParseObj(s, ref pos);
      if (c == '[') return ParseArr(s, ref pos);
      if (c == '"') return ParseStr(s, ref pos);
      if (c == 't' && pos + 4 <= s.Length && s.Substring(pos, 4) == "true") { pos += 4; return true; }
      if (c == 'f' && pos + 5 <= s.Length && s.Substring(pos, 5) == "false") { pos += 5; return false; }
      if (c == 'n' && pos + 4 <= s.Length && s.Substring(pos, 4) == "null") { pos += 4; return null; }
      if (c == '-' || (c >= '0' && c <= '9')) return ParseNum(s, ref pos);
      return null;
    }

    private static Dictionary<string, object> ParseObj(string s, ref int pos)
    {
      Dictionary<string, object> dict = new Dictionary<string, object>(StringComparer.Ordinal);
      pos++; // '{'
      SkipWs(s, ref pos);
      if (pos < s.Length && s[pos] == '}') { pos++; return dict; }
      while (pos < s.Length)
      {
        SkipWs(s, ref pos);
        if (pos >= s.Length || s[pos] != '"') break;
        string key = ParseStr(s, ref pos);
        SkipWs(s, ref pos);
        if (pos >= s.Length || s[pos] != ':') break;
        pos++;
        object val = ParseValue(s, ref pos);
        dict[key] = val;
        SkipWs(s, ref pos);
        if (pos < s.Length && s[pos] == ',') { pos++; continue; }
        if (pos < s.Length && s[pos] == '}') { pos++; break; }
        break;
      }
      return dict;
    }

    private static List<object> ParseArr(string s, ref int pos)
    {
      List<object> list = new List<object>();
      pos++; // '['
      SkipWs(s, ref pos);
      if (pos < s.Length && s[pos] == ']') { pos++; return list; }
      while (pos < s.Length)
      {
        object val = ParseValue(s, ref pos);
        list.Add(val);
        SkipWs(s, ref pos);
        if (pos < s.Length && s[pos] == ',') { pos++; continue; }
        if (pos < s.Length && s[pos] == ']') { pos++; break; }
        break;
      }
      return list;
    }

    private static string ParseStr(string s, ref int pos)
    {
      StringBuilder sb = new StringBuilder();
      pos++; // '"'
      while (pos < s.Length)
      {
        char c = s[pos++];
        if (c == '"') return sb.ToString();
        if (c == '\\' && pos < s.Length)
        {
          char e = s[pos++];
          switch (e)
          {
            case '"': sb.Append('"'); break;
            case '\\': sb.Append('\\'); break;
            case '/': sb.Append('/'); break;
            case 'b': sb.Append('\b'); break;
            case 'f': sb.Append('\f'); break;
            case 'n': sb.Append('\n'); break;
            case 'r': sb.Append('\r'); break;
            case 't': sb.Append('\t'); break;
            case 'u':
              if (pos + 4 <= s.Length)
              {
                int cp;
                if (int.TryParse(s.Substring(pos, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out cp))
                  sb.Append((char)cp);
                pos += 4;
              }
              break;
            default: sb.Append(e); break;
          }
        }
        else
        {
          sb.Append(c);
        }
      }
      return sb.ToString();
    }

    private static object ParseNum(string s, ref int pos)
    {
      int start = pos;
      bool isFloat = false;
      if (s[pos] == '-') pos++;
      while (pos < s.Length && s[pos] >= '0' && s[pos] <= '9') pos++;
      if (pos < s.Length && s[pos] == '.') { isFloat = true; pos++; while (pos < s.Length && s[pos] >= '0' && s[pos] <= '9') pos++; }
      if (pos < s.Length && (s[pos] == 'e' || s[pos] == 'E'))
      {
        isFloat = true; pos++;
        if (pos < s.Length && (s[pos] == '+' || s[pos] == '-')) pos++;
        while (pos < s.Length && s[pos] >= '0' && s[pos] <= '9') pos++;
      }
      string tok = s.Substring(start, pos - start);
      if (!isFloat)
      {
        long lv;
        if (long.TryParse(tok, NumberStyles.Integer, CultureInfo.InvariantCulture, out lv)) return lv;
      }
      double dv;
      if (double.TryParse(tok, NumberStyles.Float, CultureInfo.InvariantCulture, out dv)) return dv;
      return 0L;
    }

    private static void WriteValue(StringBuilder sb, object v)
    {
      if (v == null) { sb.Append("null"); return; }
      string s = v as string;
      if (s != null) { WriteStr(sb, s); return; }
      if (v is bool) { sb.Append(((bool)v) ? "true" : "false"); return; }
      if (v is int || v is long || v is short || v is byte)
      {
        sb.Append(Convert.ToString(v, CultureInfo.InvariantCulture));
        return;
      }
      if (v is double || v is float || v is decimal)
      {
        sb.Append(Convert.ToString(v, CultureInfo.InvariantCulture));
        return;
      }
      IDictionary dict = v as IDictionary;
      if (dict != null)
      {
        sb.Append('{');
        bool first = true;
        foreach (DictionaryEntry de in dict)
        {
          if (!first) sb.Append(',');
          first = false;
          WriteStr(sb, Convert.ToString(de.Key, CultureInfo.InvariantCulture));
          sb.Append(':');
          WriteValue(sb, de.Value);
        }
        sb.Append('}');
        return;
      }
      IEnumerable seq = v as IEnumerable;
      if (seq != null)
      {
        sb.Append('[');
        bool first = true;
        foreach (object item in seq)
        {
          if (!first) sb.Append(',');
          first = false;
          WriteValue(sb, item);
        }
        sb.Append(']');
        return;
      }
      WriteStr(sb, Convert.ToString(v, CultureInfo.InvariantCulture));
    }

    private static void WriteStr(StringBuilder sb, string s)
    {
      sb.Append('"');
      for (int i = 0; i < s.Length; i++)
      {
        char c = s[i];
        switch (c)
        {
          case '"': sb.Append("\\\""); break;
          case '\\': sb.Append("\\\\"); break;
          case '\b': sb.Append("\\b"); break;
          case '\f': sb.Append("\\f"); break;
          case '\n': sb.Append("\\n"); break;
          case '\r': sb.Append("\\r"); break;
          case '\t': sb.Append("\\t"); break;
          default:
            if (c < 32) sb.AppendFormat(CultureInfo.InvariantCulture, "\\u{0:x4}", (int)c);
            else sb.Append(c);
            break;
        }
      }
      sb.Append('"');
    }
  }
}
