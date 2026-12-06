using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Avalonia.Media;

namespace BudgetApp;

public class InvestmentsVM : INotifyPropertyChanged
{
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public BudgetData Data { get; }

    public ObservableCollection<InvRowVM> Assets { get; } = new();

    private string _newTicker = "";
    public string NewTicker { get => _newTicker; set { _newTicker = value; N(); } }

    private string _status = "";
    public string Status { get => _status; set { _status = value; N(); } }

    public string TotalText { get; private set; } = "";
    public string BuyText { get; private set; } = "";
    public string ProfitText { get; private set; } = "";
    public bool IsProfitOk { get; private set; }
    public bool IsProfitBad { get; private set; }

    // Сектора круговой диаграммы
    public IReadOnlyList<PieSliceVM> Slices { get; private set; } = Array.Empty<PieSliceVM>();

    public event PropertyChangedEventHandler? PropertyChanged;
    private void N([CallerMemberName] string? p = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p!));

    private void Notify(string p, object? value)
    {
        RebuildTotals();
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
    }

    public InvestmentsVM(BudgetData data)
    {
        Data = data;
        foreach (var inv in data.Investments)
            Assets.Add(new InvRowVM(this, inv));
        foreach (var a in Assets) a.Recalc();  // пересчёт строк при открытии
        RebuildTotals();
    }

    public void Save() => DataService.Save(Data);

    // Поиск бумаги по тикеру: тянем с Мосбиржи название, вид и цену
    public async Task FindAsync()
    {
        var ticker = NewTicker.Trim().ToUpperInvariant();
        if (ticker.Length == 0) return;
        Status = "Ищу на Мосбирже…";
        InvestmentService.LastError = "";
        try
        {
            var q = InvestmentService.FetchQuoteAsync(ticker);
            if (q is null)
            {
                Status = InvestmentService.LastError.Length > 0
                    ? $"Бумага не найдена: {InvestmentService.LastError}"
                    : $"Бумага {ticker} не найдена на Мосбирже.";
                return;
            }

            var existing = Data.Investments.FirstOrDefault(i => i.Ticker == ticker);
            if (existing != null)
            {
                existing.Name = q.Name;
                existing.Kind = q.Kind;
                existing.Cur = q.Price;
                Save();
                RebuildAll();
                Status = $"{ticker}: цена обновлена.";
            }
            else
            {
                var inv = new Investment { Ticker = ticker, Name = q.Name, Kind = q.Kind, Lots = 1, Cur = q.Price };
                Data.Investments.Add(inv);
                Assets.Add(new InvRowVM(this, inv));
                Save();
                RebuildAll();
                Status = $"{ticker} добавлен: {q.Kind}, {q.Price:N2} ₽.";
            }
            NewTicker = "";
        }
        catch (Exception)
        {
            Status = "Нет связи с Мосбиржей. Проверьте интернет.";
        }
    }

    // Обновление котировок всего портфеля
    public async Task RefreshPricesAsync()
    {
        if (Data.Investments.Count == 0) { Status = "Портфель пуст."; return; }
        Status = "Обновляю цены…";
        foreach (var inv in Data.Investments.ToList())
        {
            try
            {
                var q = InvestmentService.FetchQuoteAsync(inv.Ticker);
                if (q != null)
                {
                    inv.Name = q.Name;
                    inv.Kind = q.Kind;
                    inv.Cur = q.Price;
                }
                await Task.Delay(120); // бережём лимиты ISS
            }
            catch (Exception) { /* оставляем последнюю известную цену */ }
        }
        Save();
        RebuildAll();
        Status = "Цены обновлены.";
    }

    public void Remove(InvRowVM row)
    {
        Data.Investments.Remove(row.Model);
        Assets.Remove(row);
        Save();
        RebuildAll();
    }

    public void RebuildAll()
    {
        foreach (var a in Assets) a.Recalc();
        NotifySorted();
    }

    private void NotifySorted()
    {
        RebuildTotals();
        N(nameof(Assets));
    }

    public void RebuildTotals()
    {
        decimal buy = Data.Investments.Sum(BuySumOf);
        decimal cur = Data.Investments.Sum(CurSumOf);
        var profit = cur - buy;
        var pct = buy > 0 ? Math.Round(profit / buy * 100, 1) : 0;

        TotalText = $"{cur:N0} ₽";
        BuyText = $"Вложено: {buy:N0} ₽";
        ProfitText = profit >= 0
            ? $"+{profit:N0} ₽ (+{pct.ToString("N1", Ru)} %)"
            : $"{profit:N0} ₽ ({pct.ToString("N1", Ru)} %)";
        IsProfitOk = profit >= 0;
        IsProfitBad = profit < 0;

        Slices = Data.Investments
        .Where(i => CurSumOf(i) > 0)
        .OrderBy(i => i.Kind)
        .ThenBy(i => i.Ticker, StringComparer.OrdinalIgnoreCase)
        .Select(i => new PieSliceVM(SliceBrush(i.Kind, i.Ticker), CurSumOf(i), i.Ticker))
        .ToList();

        N(nameof(TotalText));
        N(nameof(BuyText));
        N(nameof(ProfitText));
        N(nameof(IsProfitOk));
        N(nameof(IsProfitBad));
        N(nameof(Slices));
    }

    // Облигации: цена в процентах от номинала 1000 ₽
    public decimal BuySumOf(Investment i) =>
        i.Kind == "Облигации" ? i.Lots * 1000m * i.Buy / 100m : i.Lots * i.Buy;

    public decimal CurSumOf(Investment i) =>
        i.Kind == "Облигации" ? i.Lots * 1000m * i.Cur / 100m : i.Lots * i.Cur;

    // Палитра диаграммы: по виду актива, внутри вида — по тикеру
    private static readonly string[] Palette =
    {
        "#2C6FB5", "#57B86B", "#C4A121", "#B5522F", "#8E5FB5",
        "#2BA0A8", "#E07B39", "#6B7A8F", "#A6B03C", "#B5608F"
    };

    public static IBrush SliceBrush(string kind, string ticker)
    {
        // базовый цвет по виду, оттенок слегка меняем по тикеру,
        // чтобы сектора одного вида различались, но группа была узнаваемой
        var (baseHex, shifts) = kind switch
        {
            "Облигации" => ("#8E5FB5", new[] { "#8E5FB5", "#A97FCB", "#7A4AA0" }),
            "Фонды" => ("#57B86B", new[] { "#57B86B", "#77C98A", "#3F9E56" }),
            _ => ("#2C6FB5", new[] { "#2C6FB5", "#4A87C7", "#1F5296" })
        };
        var idx = Math.Abs(ticker.GetHashCode()) % shifts.Length;
        return new SolidColorBrush(Color.Parse(shifts[idx]));
    }
}

public class InvRowVM : INotifyPropertyChanged
{
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    public InvestmentsVM Parent { get; }
    public Investment Model { get; }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void N([CallerMemberName] string? p = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p!));

    public InvRowVM(InvestmentsVM parent, Investment model)
    {
        Parent = parent;
        Model = model;
    }

    public string Ticker => Model.Ticker;
    public string DisplayName => Model.Name;
    public List<string> Kinds { get; } = new() { "Акции", "Фонды", "Облигации" };

    public string Kind
    {
        get => Model.Kind;
        set { Model.Kind = value; Parent.Save(); Recalc(); N(); N(nameof(RowProfitClass)); }
    }

    public string LotsText
    {
        get => Model.Lots.ToString();
        set { if (int.TryParse(value, out var v) && v >= 0) { Model.Lots = v; Parent.Save(); Recalc(); } }
    }

    public string BuyText
    {
        get => Model.Buy.ToString("N2", Ru);
        set { if (decimal.TryParse(value, NumberStyles.Number, Ru, out var v) && v >= 0) { Model.Buy = v; Parent.Save(); Recalc(); } }
    }

    public string CurText
    {
        get => Model.Cur.ToString("N2", Ru);
        set { if (decimal.TryParse(value, NumberStyles.Number, Ru, out var v) && v >= 0) { Model.Cur = v; Parent.Save(); Recalc(); } }
    }

    public string BuySumText { get; private set; } = "";
    public string CurSumText { get; private set; } = "";
    public string ProfitText { get; private set; } = "";
    public string RowProfitClass { get; private set; } = "";

    public void Recalc()
    {
        decimal buy = Parent.BuySumOf(Model);
        decimal cur = Parent.CurSumOf(Model);
        var profit = cur - buy;
        var pct = buy > 0 ? Math.Round(profit / buy * 100, 1) : 0;

        BuySumText = $"{buy:N0} ₽";
        CurSumText = $"{cur:N0} ₽";
        ProfitText = profit >= 0
            ? $"+{profit:N0} ₽ (+{pct.ToString("N1", Ru)} %)"
            : $"{profit:N0} ₽ ({pct.ToString("N1", Ru)} %)";
        RowProfitClass = profit >= 0 ? "inv-profit-ok" : "inv-profit-bad";

        N(nameof(Kind));
        N(nameof(BuySumText));
        N(nameof(CurSumText));
        N(nameof(ProfitText));
        N(nameof(RowProfitClass));
        N(nameof(Ticker));
        N(nameof(DisplayName));
        N(nameof(LotsText));
        N(nameof(BuyText));
        N(nameof(CurText));
        Parent.RebuildTotals();
    }
}

public class PieSliceVM
{
    public IBrush Brush { get; }
    public double Fraction { get; }
    public string Label { get; }

    public PieSliceVM(IBrush brush, decimal value, string label)
    {
        Brush = brush;
        Fraction = (double)value;
        Label = label;
    }
}