using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Qiyao;

internal static class UsageLedgerChecks
{
    static void Check(bool condition, string what)
    {
        if (!condition) throw new Exception("FAILED: " + what);
    }

    static Dictionary<string, object> Obj(params object[] pairs)
    {
        var result = new Dictionary<string, object>();
        for (int index = 0; index < pairs.Length; index += 2) result[(string)pairs[index]] = pairs[index + 1];
        return result;
    }

    static List<Dictionary<string, object>> Entries(UsageLedger ledger)
    {
        var pub = (Dictionary<string, object>)ledger.Public();
        var result = new List<Dictionary<string, object>>();
        foreach (var item in (IList)pub["entries"]) result.Add((Dictionary<string, object>)item);
        return result;
    }

    static void TestBasic(string directory)
    {
        var ledger = new UsageLedger(directory);
        ledger.Append("first", "shared", Obj("pointsMicros", 1500000, "traceId", "trace-a", "currency", "CNY"),
            Obj("prompt_tokens", 125, "completion_tokens", 9));
        ledger.Append("second", "alternate", Obj("pointsMicros", 500000), Obj("input_tokens", 20, "output_tokens", 2));
        var entries = Entries(ledger);
        Check(entries.Count == 2, "two records are stored");
        Check((string)entries[0]["model"] == "alternate", "newest record is first");
        Check(Convert.ToDecimal(entries[0]["points"]) == 0.5m, "second record points");
        Check(Convert.ToDecimal(entries[1]["points"]) == 1.5m, "pointsMicros converts to points");
        Check((string)entries[1]["traceId"] == "trace-a", "traceId is kept");
        Check(!entries[1].ContainsKey("currency"), "unlisted settlement fields are dropped");
        Check(!entries[0].ContainsKey("key") && !entries[1].ContainsKey("key"), "internal key is not public");
        Check(Regex.IsMatch((string)entries[1]["at"], @"\A\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}Z\z"), "timestamp is UTC seconds");
        var usage = (Dictionary<string, object>)entries[1]["usage"];
        Check(Convert.ToDecimal(usage["prompt_tokens"]) == 125m && Convert.ToDecimal(usage["completion_tokens"]) == 9m,
            "usage values are copied");

        ledger.Append("first", "changed", Obj("pointsMicros", 9000000), null);
        entries = Entries(ledger);
        Check(entries.Count == 2 && (string)entries[1]["model"] == "shared", "duplicate key is ignored");
        Check(!File.ReadAllText(Path.Combine(directory, "official-usage.v1.json")).Contains("currency"),
            "unlisted settlement fields never reach the file");
    }

    static void TestUsage(string directory)
    {
        var ledger = new UsageLedger(directory);
        ledger.Append("merge", "model", Obj("usageUnits", Obj("output_tokens", 7, "bad-key", 1, "negative_tokens", -2)),
            Obj("input_tokens", 5, "output_tokens", 3, "bad key", 3, "negative", -1, "text_value", "12"));
        var entry = Entries(ledger)[0];
        var usage = (Dictionary<string, object>)entry["usage"];
        Check(usage.Count == 2, "usage keeps only valid entries");
        Check(Convert.ToDecimal(usage["input_tokens"]) == 5m, "direct usage is copied");
        Check(Convert.ToDecimal(usage["output_tokens"]) == 7m, "settlement usageUnits overrides direct usage");

        ledger.Append("negative-points", "model", Obj("pointsMicros", -5), Obj("call", 1));
        entry = Entries(ledger)[0];
        Check(!entry.ContainsKey("points"), "negative points are ignored");
        Check((Dictionary<string, object>)entry["usage"] != null, "record still stored when usage exists");

        ledger.Append("string-points", "model", Obj("pointsMicros", "2500000"), null);
        entry = Entries(ledger)[0];
        Check(Convert.ToDecimal(entry["points"]) == 2.5m, "numeric string micros are accepted");
    }

    static void TestRecovery(string directory)
    {
        var ledger = new UsageLedger(directory);
        File.WriteAllText(Path.Combine(directory, "official-usage.v1.json"), "{broken", new System.Text.UTF8Encoding(false));
        ledger.Append("after-corrupt", "model", Obj("pointsMicros", 2000000), null);
        var entries = Entries(ledger);
        Check(entries.Count == 1 && (string)entries[0]["model"] == "model", "corrupt ledger recovers with one record");
    }

    static void TestLimit(string directory)
    {
        var ledger = new UsageLedger(directory);
        for (int index = 0; index < 1005; index++)
            ledger.Append("key-" + index, "model", Obj("pointsMicros", 1000000, "traceId", "trace-" + index), null);
        var entries = Entries(ledger);
        Check(entries.Count == 1000, "ledger keeps at most 1000 entries");
        Check((string)entries[0]["traceId"] == "trace-1004", "newest entry is kept first");
        Check((string)entries[999]["traceId"] == "trace-5", "oldest entries are trimmed");
    }

    internal static void Run(string directory)
    {
        Directory.CreateDirectory(directory);
        TestBasic(Path.Combine(directory, "basic"));
        TestUsage(Path.Combine(directory, "usage"));
        TestRecovery(Path.Combine(directory, "recovery"));
        TestLimit(Path.Combine(directory, "limit"));
    }
}
