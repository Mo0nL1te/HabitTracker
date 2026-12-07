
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

    public BudgetData Data { get; }

    public ObservableCollection<InvRowVM> Assets { get; } = new();

    private string _newTicker = "";
    public string NewTicker
    {
        get => _newTicker;
        set
        {
            _newTicker = value;
            N();
        }
    }

    private string _status = "";
    public string Status
    {
        get => _status;
        set
        {
            _status = value;
            N();
        }
    }

    public string TotalText { get; private set; } = "";
    public string BuyText { get; private set; } = "";
    public string ProfitText { get; private set; } = "";
    public bool IsProfit { get; private set; }
    public bool IsLoss { get; private set; }

    // Подпись для блока десятилетней доходности.
    // Пока исторические ряды не подключены, число не рассчитываем.
    public string Profit10YText { get; } =
        "Недостаточно исторических данных для достоверного расчёта за 10 лет.";

    // Три агрегированных сектора диаграммы.
    public IReadOnlyList<PieSliceVM> Slices { get; private set; } =
        Array.Empty<PieSliceVM>();

    public event PropertyChangedEventHandler? PropertyChanged;

    private void N([CallerMemberName] string? p = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p!));

    public InvestmentsVM(BudgetData data)
    {
        Data = data;

        bool changed = false;

        foreach (var inv in data.Investments)
        {
            // Для старых записей пробуем определить направление фонда.
            if (inv.Kind == "Фонды" &&
                !inv.FundDirectionManuallySet &&
                (string.IsNullOrWhiteSpace(inv.FundDirection) ||
                 inv.FundDirection == "Не определено"))
            {
                var detected = InvestmentService.DetectFundDirection(
                    inv.Ticker, inv.Name);

                if (detected != inv.FundDirection)
                {
                    inv.FundDirection = detected;
                    changed = true;
                }
            }

            Assets.Add(new InvRowVM(this, inv));
        }

        foreach (var a in Assets)
            a.Recalc();

        RebuildTotals();

        if (changed)
            Save();
    }

    public void Save() => DataService.Save(Data);

    // Поиск бумаги по тикеру: получаем название, вид и цену с Мосбиржи.
    public async Task FindAsync()
    {
        var ticker = NewTicker.Trim().ToUpperInvariant();

        if (ticker.Length == 0)
            return;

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

            var existing = Data.Investments.FirstOrDefault(
                i => i.Ticker == ticker);

            if (existing != null)
            {
                existing.Name = q.Name;
                existing.Kind = q.Kind;
                existing.Cur = q.Price;

                if (q.Kind == "Фонды" &&
                    !existing.FundDirectionManuallySet)
                {
                    existing.FundDirection = q.FundDirection;
                }

                Save();
                RebuildAll();

                Status = $"{ticker}: цена обновлена.";
            }
            else
            {
                var inv = new Investment
                {
                    Ticker = ticker,
                    Name = q.Name,
                    Kind = q.Kind,
                    FundDirection = q.FundDirection,
                    Lots = 1,
                    Cur = q.Price
                };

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

    // Обновление котировок всего портфеля.
    public async Task RefreshPricesAsync()
    {
        if (Data.Investments.Count == 0)
        {
            Status = "Портфель пуст.";
            return;
        }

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

                    // Не затираем направление, выбранное пользователем.
                    if (q.Kind == "Фонды" &&
                        !inv.FundDirectionManuallySet)
                    {
                        inv.FundDirection = q.FundDirection;
                    }
                }

                await Task.Delay(120);
            }
            catch (Exception)
            {
                // При ошибке оставляем последнюю известную цену.
            }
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
        foreach (var a in Assets)
            a.Recalc();

        RebuildTotals();
        N(nameof(Assets));
    }

    public void RebuildTotals()
    {
        decimal buy = Data.Investments.Sum(BuySumOf);
        decimal cur = Data.Investments.Sum(CurSumOf);

        var profit = cur - buy;
        var pct = buy > 0
            ? Math.Round(profit / buy * 100, 1)
            : 0;

        TotalText = $"{cur:N0} ₽";
        BuyText = $"Вложено: {buy:N0} ₽";

        ProfitText = profit >= 0
            ? $"+{profit:N0} ₽ (+{pct.ToString("N1", Ru)} %)"
            : $"{profit:N0} ₽ ({pct.ToString("N1", Ru)} %)";

        IsProfit = profit >= 0;
        IsLoss = profit < 0;

        // Суммируем текущую рыночную стоимость по трём группам.
        decimal shares = Data.Investments
            .Where(i => i.Kind == "Акции")
            .Sum(CurSumOf);

        decimal funds = Data.Investments
            .Where(i => i.Kind == "Фонды")
            .Sum(CurSumOf);

        decimal bonds = Data.Investments
            .Where(i => i.Kind == "Облигации")
            .Sum(CurSumOf);

        decimal total = shares + funds + bonds;

        Slices = new List<PieSliceVM>
        {
            CreateSlice("Акции", shares, total, "#2C6FB5"),
            CreateSlice("Фонды", funds, total, "#57B86B"),
            CreateSlice("Облигации", bonds, total, "#8E5FB5")
        };

        N(nameof(TotalText));
        N(nameof(BuyText));
        N(nameof(ProfitText));
        N(nameof(IsProfit));
        N(nameof(IsLoss));
        N(nameof(Slices));
        N(nameof(Profit10YText));
    }

    private static PieSliceVM CreateSlice(
        string name,
        decimal value,
        decimal total,
        string color)
    {
        decimal percent = total > 0
            ? value / total * 100m
            : 0m;

        return new PieSliceVM(
            new SolidColorBrush(Color.Parse(color)),
            value,
            $"{name} — {percent.ToString("N1", Ru)} %");
    }

    // Для облигаций цена хранится в процентах от номинала 1000 ₽.
    public decimal BuySumOf(Investment i) =>
        i.Kind == "Облигации"
            ? i.Lots * 1000m * i.Buy / 100m
            : i.Lots * i.Buy;

    public decimal CurSumOf(Investment i) =>
        i.Kind == "Облигации"
            ? i.Lots * 1000m * i.Cur / 100m
            : i.Lots * i.Cur;

    public static IBrush SliceBrush(string kind)
    {
        var color = kind switch
        {
            "Облигации" => "#8E5FB5",
            "Фонды" => "#57B86B",
            _ => "#2C6FB5"
        };

        return new SolidColorBrush(Color.Parse(color));
    }
}

public class InvRowVM : INotifyPropertyChanged
{
    private static readonly CultureInfo Ru =
        CultureInfo.GetCultureInfo("ru-RU");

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
    public bool IsProfit { get; private set; }
    public bool IsLoss { get; private set; }
    public string Ticker => Model.Ticker;
    public string DisplayName => Model.Name;

    public List<string> Kinds { get; } =
        new() { "Акции", "Фонды", "Облигации" };

    public List<string> FundDirections { get; } =
        new()
        {
            "Не определено",
            "Акции",
            "Облигации",
            "Золото",
            "Валюта",
            "Денежный рынок",
            "Смешанный"
        };

    public bool IsFund => Model.Kind == "Фонды";

    public string Kind
    {
        get => Model.Kind;
        set
        {
            if (Model.Kind == value)
                return;

            Model.Kind = value;

            if (value == "Фонды" &&
                !Model.FundDirectionManuallySet)
            {
                Model.FundDirection =
                    InvestmentService.DetectFundDirection(
                        Model.Ticker, Model.Name);
            }

            Parent.Save();
            N();
            N(nameof(IsFund));
            N(nameof(FundDirection));
            Recalc();
        }
    }

    public string FundDirection
    {
        get => Model.FundDirection;
        set
        {
            if (Model.FundDirection == value)
                return;

            Model.FundDirection = value;
            Model.FundDirectionManuallySet = true;

            Parent.Save();
            N();
        }
    }

    public string LotsText
    {
        get => Model.Lots.ToString();
        set
        {
            if (int.TryParse(value, out var v) && v >= 0)
            {
                Model.Lots = v;
                Parent.Save();
                Recalc();
            }
        }
    }

    public string BuyText
    {
        get => Model.Buy.ToString("N2", Ru);
        set
        {
            if (decimal.TryParse(
                value, NumberStyles.Number, Ru, out var v) && v >= 0)
            {
                Model.Buy = v;
                Parent.Save();
                Recalc();
            }
        }
    }

    public string CurText
    {
        get => Model.Cur.ToString("N2", Ru);
        set
        {
            if (decimal.TryParse(
                value, NumberStyles.Number, Ru, out var v) && v >= 0)
            {
                Model.Cur = v;
                Parent.Save();
                Recalc();
            }
        }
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
        IsProfit = profit >= 0;
        IsLoss = profit < 0;
        var pct = buy > 0
            ? Math.Round(profit / buy * 100, 1)
            : 0;

        BuySumText = $"{buy:N0} ₽";
        CurSumText = $"{cur:N0} ₽";

        ProfitText = profit >= 0
            ? $"+{profit:N0} ₽ (+{pct.ToString("N1", Ru)} %)"
            : $"{profit:N0} ₽ ({pct.ToString("N1", Ru)} %)";

        RowProfitClass = profit >= 0
            ? "inv-profit-ok"
            : "inv-profit-bad";

        N(nameof(Kind));
        N(nameof(IsFund));
        N(nameof(FundDirection));
        N(nameof(BuySumText));
        N(nameof(CurSumText));
        N(nameof(ProfitText));
        N(nameof(RowProfitClass));
        N(nameof(Ticker));
        N(nameof(DisplayName));
        N(nameof(LotsText));
        N(nameof(BuyText));
        N(nameof(CurText));
        N(nameof(IsProfit));
        N(nameof(IsLoss));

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
