using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace Qiyao
{
    internal sealed class UsageLedger
    {
        const string FileName = "official-usage.v1.json";
        const int MaxEntries = 1000;
        const decimal MaxSafe = 9007199254740991m;
        static readonly Regex UsageKey = new Regex(@"\A[A-Za-z0-9_]{1,64}\z", RegexOptions.CultureInvariant);
        static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 };
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        readonly string path;
        readonly object gate = new object();

        internal UsageLedger(string dataDirectory)
        {
            Directory.CreateDirectory(dataDirectory);
            path = Path.Combine(dataDirectory, FileName);
        }

        internal void Append(string key, string model, IDictionary<string, object> settlement, IDictionary<string, object> usage)
        {
            if (String.IsNullOrEmpty(key)) return;
            lock (gate)
            {
                var entries = Read();
                foreach (var entry in entries)
                    if (String.Equals(GetString(entry, "key"), key, StringComparison.Ordinal)) return;
                var record = Build(key, model, settlement, usage);
                if (record == null) return;
                entries.Add(record);
                while (entries.Count > MaxEntries) entries.RemoveAt(0);
                Write(entries);
            }
        }

        internal object Public()
        {
            var entries = new List<object>();
            lock (gate)
            {
                var stored = Read();
                int start = Math.Max(0, stored.Count - MaxEntries);
                for (int index = stored.Count - 1; index >= start; index--)
                {
                    var copy = new Dictionary<string, object>();
                    foreach (var pair in stored[index])
                        if (pair.Key != "key") copy[pair.Key] = pair.Value;
                    entries.Add(copy);
                }
            }
            return new Dictionary<string, object> { { "entries", entries } };
        }

        static Dictionary<string, object> Build(string key, string model, IDictionary<string, object> settlement, IDictionary<string, object> usage)
        {
            var record = new Dictionary<string, object> {
                { "key", key },
                { "at", DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture) },
                { "model", model ?? "" }
            };
            decimal points;
            bool hasPoints = false;
            object micros;
            if (settlement != null && settlement.TryGetValue("pointsMicros", out micros) && Micros(micros, out points))
            {
                record["points"] = points;
                hasPoints = true;
            }
            var merged = new Dictionary<string, object>();
            CopyUsage(usage, merged);
            object units;
            if (settlement != null && settlement.TryGetValue("usageUnits", out units))
                CopyUsage(units as IDictionary<string, object>, merged);
            if (merged.Count > 0) record["usage"] = merged;
            string trace = settlement == null ? null : GetString(settlement, "traceId");
            if (!String.IsNullOrEmpty(trace)) record["traceId"] = trace;
            return hasPoints || merged.Count > 0 ? record : null;
        }

        static bool Micros(object value, out decimal points)
        {
            points = 0m;
            decimal number;
            if (!Number(value, true, out number) || number < 0 || number > MaxSafe) return false;
            points = number / 1000000m;
            return true;
        }

        static void CopyUsage(IDictionary<string, object> source, Dictionary<string, object> target)
        {
            if (source == null) return;
            foreach (var pair in source)
            {
                decimal number;
                if (!UsageKey.IsMatch(pair.Key) || !Number(pair.Value, false, out number) || number < 0 || number > MaxSafe) continue;
                target[pair.Key] = number;
            }
        }

        static bool Number(object value, bool allowString, out decimal number)
        {
            number = 0m;
            if (value == null || value is bool) return false;
            if (value is string)
                return allowString && Decimal.TryParse((string)value, NumberStyles.Float, CultureInfo.InvariantCulture, out number);
            if (value is decimal) { number = (decimal)value; return true; }
            if (value is double)
            {
                double d = (double)value;
                if (Double.IsNaN(d) || Double.IsInfinity(d)) return false;
                number = (decimal)d;
                return true;
            }
            if (value is float)
            {
                float f = (float)value;
                if (Single.IsNaN(f) || Single.IsInfinity(f)) return false;
                number = (decimal)f;
                return true;
            }
            if (value is int) { number = (int)value; return true; }
            if (value is long) { number = (long)value; return true; }
            if (value is short) { number = (short)value; return true; }
            if (value is byte) { number = (byte)value; return true; }
            if (value is uint) { number = (uint)value; return true; }
            if (value is ulong) { number = (ulong)value; return true; }
            return false;
        }

        List<Dictionary<string, object>> Read()
        {
            var entries = new List<Dictionary<string, object>>();
            try
            {
                if (!File.Exists(path)) return entries;
                if (new FileInfo(path).Length > 8 * 1024 * 1024) return entries;
                var raw = Json.DeserializeObject(File.ReadAllText(path, Utf8)) as IList;
                if (raw == null) return entries;
                foreach (var item in raw)
                {
                    var map = item as IDictionary<string, object>;
                    if (map != null) entries.Add(new Dictionary<string, object>(map));
                }
            }
            catch (Exception) { entries.Clear(); }
            return entries;
        }

        void Write(List<Dictionary<string, object>> entries)
        {
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            byte[] bytes = Utf8.GetBytes(Json.Serialize(entries));
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
                if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        static string GetString(IDictionary<string, object> map, string key)
        {
            object value;
            return map.TryGetValue(key, out value) ? value as string : null;
        }
    }
}
