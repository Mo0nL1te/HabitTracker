using System;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

namespace BudgetApp;

public static class InvestmentService
{
    private static readonly HttpClient Http = CreateHttp();

    private static HttpClient CreateHttp()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 " +
            "(KHTML, like Gecko) Chrome/126.0 Safari/537.36");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        return http;
    }

    public static string LastError = "";

    public sealed class Quote
    {
        public string Name = "";
        public string Kind = "Акции";
        public decimal Price;
    }

    private static string DetectKind(string secType, string board, string name)
    {
        var t = secType.ToLowerInvariant();
        if (t.Contains("bond") || t.Contains("ofz")) return "Облигации";
        if (t.Contains("etf") || t.Contains("fund") || t.Contains("pf")) return "Фонды";

        var n = name.ToLowerInvariant();
        if (n.Contains("фонд") || n.Contains("пиф") || n.Contains("бпиф") || n.Contains("etf")) return "Фонды";
        if (n.Contains("облигац") || n.Contains("офз")) return "Облигации";
        if (board.StartsWith("TQTF") || board.StartsWith("TQIF") ||
            board.StartsWith("TQFD") || board.StartsWith("TQDE")) return "Фонды";
        if (board.StartsWith("TQCB") || board.StartsWith("TQOB") ||
            board.StartsWith("TQOB")) return "Облигации";
        return "Акции";
    }

    private static string Str(JsonElement row, int i) =>
        i >= 0 && row[i].ValueKind == JsonValueKind.String ? row[i].GetString()! : "";

    private static decimal Dec(JsonElement row, int i) =>
        i >= 0 && row[i].ValueKind == JsonValueKind.Number ? row[i].GetDecimal() : 0m;

    // table[0] — колонки, дальше — строки данных
    private static (int sec, int board, int price, int name, int shortName, int type)?
        Columns(JsonElement table)
    {
        var cols = table[0].EnumerateArray().Select(c => c.GetString() ?? "").ToArray();
        int Col(string n) => Array.FindIndex(cols, c =>
            string.Equals(c, n, StringComparison.OrdinalIgnoreCase));
        var tuple = (Col("secid"), Col("boardid"), Col("prevprice"),
                     Col("secname"), Col("shortname"), Col("sectype"));
        if (tuple.Item1 < 0 || tuple.Item3 < 0) return null;
        return tuple;
    }

    private static Quote? Best(JsonElement[] rows, string[] cols)
    {
        int Col(string n) => Array.FindIndex(cols, c =>
            string.Equals(c, n, StringComparison.OrdinalIgnoreCase));
        int iBoard = Col("boardid"), iPrice = Col("prevprice"),
            iName = Col("secname"), iShort = Col("shortname"),
            iType = Col("sectype");
        if (iPrice < 0) return null;

        // Приоритет боевых режимов торгов
        int Score(string b) => b switch
        {
            "TQBR" => 4,
            "TQTF" or "TQIF" or "TQFD" or "TQDE" => 4,
            "TQOB" or "TQCB" => 4,
            var x when x.StartsWith("TQ") => 2,
            _ => 1
        };

        JsonElement? best = null;
        int bestScore = 0;
        foreach (var r in rows)
        {
            if (Dec(r, iPrice) <= 0) continue;
            var board = Str(r, iBoard);
            var score = Score(board);
            if (score > bestScore)
            {
                best = r;
                bestScore = score;
            }
        }
        if (best is null) return null;
        var m = best.Value;

        var name = Str(m, iName);
        if (name.Length == 0) name = Str(m, iShort);
        var type = Str(m, iType);
        if (type.Length == 0) type = Str(m, iBoard);

        return new Quote
        {
            Name = name,
            Kind = DetectKind(type, Str(m, iBoard), name),
            Price = Dec(m, iPrice)
        };
    }

    private static (JsonElement[] rows, string[] cols)? GetTable(string url, string table)
    {
        try
        {
            var json = Http.GetStringAsync(url).GetAwaiter().GetResult();
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement.Clone();
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty(table, out var t) ||
                t.ValueKind != JsonValueKind.Object ||
                !t.TryGetProperty("columns", out var colsEl) ||
                !t.TryGetProperty("data", out var dataEl) ||
                dataEl.GetArrayLength() == 0)
            {
                LastError += $"[{url}: нет таблицы {table}] ";
                return null;
            }

            var cols = colsEl.EnumerateArray().Select(c => c.GetString() ?? "").ToArray();
            var rows = dataEl.EnumerateArray().ToArray();
            return (rows, cols);
        }
        catch (Exception ex)
        {
            LastError += $"[{ex.GetType().Name}: {ex.Message}] ";
            return null;
        }
    }

    public static Quote? FetchQuoteAsync(string ticker)
    {
        LastError = "";
        var t = Uri.EscapeDataString(ticker);

        // 1) Рынок акций
        if (GetTable(
                "http://iss.moex.com/iss/engines/stock/markets/shares/securities/" +
                t + ".json?iss.meta=off&iss.only=securities", "securities") is { } sh)
        {
            var q = Best(sh.rows, sh.cols);
            if (q != null)
            {
                if (GetLastPrice(
                        "http://iss.moex.com/iss/engines/stock/markets/shares/securities/" +
                        t + ".json?iss.meta=off&iss.only=marketdata") is { } last && last > 0)
                    q.Price = last;
                return q;
            }
            LastError += "[акции: цена не найдена] ";
        }

        // 2) Рынок облигаций
        if (GetTable(
                "http://iss.moex.com/iss/engines/stock/markets/bonds/securities/" +
                t + ".json?iss.meta=off&iss.only=securities", "securities") is { } bo)
        {
            var q = Best(bo.rows, bo.cols);
            if (q != null)
            {
                if (GetLastPrice(
                        "http://iss.moex.com/iss/engines/stock/markets/bonds/securities/" +
                        t + ".json?iss.meta=off&iss.only=marketdata") is { } last && last > 0)
                    q.Price = last;
                return q;
            }
            LastError += "[облигации: цена не найдена] ";
        }

        return null;
    }

    // Последняя цена сделки (marketdata.LAST); 0 — если сделок сегодня нет
    private static decimal GetLastPrice(string url)
    {
        try
        {
            var json = Http.GetStringAsync(url).GetAwaiter().GetResult();
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement.Clone();
            if (!root.TryGetProperty("marketdata", out var md) ||
                md.ValueKind != JsonValueKind.Object) return 0m;

            var cols = md.GetProperty("columns").EnumerateArray()
                         .Select(c => c.GetString() ?? "").ToArray();
            var iLast = Array.FindIndex(cols, c =>
                string.Equals(c, "last", StringComparison.OrdinalIgnoreCase));
            if (iLast < 0) return 0m;

            foreach (var r in md.GetProperty("data").EnumerateArray())
                if (iLast < r.GetArrayLength() &&
                    r[iLast].ValueKind == JsonValueKind.Number &&
                    r[iLast].GetDecimal() > 0)
                    return r[iLast].GetDecimal();
        }
        catch (Exception) { LastError += "[marketdata: не получили] "; }
        return 0m;
    }
}