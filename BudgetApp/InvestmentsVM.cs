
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

    public ObservableCollection<StrategyPillarVM> StrategyPillars { get; } = new();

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

    public string Profit10YText { get; } =
        "Недостаточно исторических данных для достоверного расчёта за 10 лет.";

    public IReadOnlyList<PieSliceVM> Slices { get; private set; } =
        Array.Empty<PieSliceVM>();

    public string StrategyTotalText { get; private set; } = "";
    public string StrategyRecommendationText { get; private set; } = "";

    public event PropertyChangedEventHandler? PropertyChanged;

    private void N([CallerMemberName] string? p = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p!));

    public InvestmentsVM(BudgetData data)
    {
        Data = data;

        bool changed = false;

        foreach (var inv in data.Investments)
        {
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

            // Автоматически определяем столп для старых записей.
            if (!inv.StrategyPillarManuallySet)
            {
                string pillar = DetectStrategyPillar(inv);

                if (inv.StrategyPillar != pillar)
                {
                    inv.StrategyPillar = pillar;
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

    public static string DetectStrategyPillar(Investment inv)
    {
        if (inv.Kind != "Фонды")
            return "Рублёвый";

        string direction = (inv.FundDirection ?? "").Trim().ToLowerInvariant();

        if (direction.Contains("золот"))
            return "Золото";

        if (direction.Contains("валют") ||
            direction.Contains("доллар") ||
            direction.Contains("евро"))
            return "Валютный";

        return "Рублёвый";
    }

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

                if (!existing.StrategyPillarManuallySet)
                    existing.StrategyPillar = DetectStrategyPillar(existing);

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

                inv.StrategyPillar = DetectStrategyPillar(inv);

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

                    if (q.Kind == "Фонды" &&
                        !inv.FundDirectionManuallySet)
                    {
                        inv.FundDirection = q.FundDirection;
                    }

                    if (!inv.StrategyPillarManuallySet)
                        inv.StrategyPillar = DetectStrategyPillar(inv);
                }

                await Task.Delay(120);
            }
            catch (Exception)
            {
                // При ошибке сохраняем последнюю известную цену.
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

        RebuildStrategy(cur);

        N(nameof(TotalText));
        N(nameof(BuyText));
        N(nameof(ProfitText));
        N(nameof(IsProfit));
        N(nameof(IsLoss));
        N(nameof(Slices));
        N(nameof(Profit10YText));
        N(nameof(StrategyTotalText));
        N(nameof(StrategyRecommendationText));
    }

    private void RebuildStrategy(decimal total)
    {
        StrategyPillars.Clear();

        var definitions = new[]
        {
            new { Name = "Рублёвый", Target = 50m, Color = "#2878B9" },
            new { Name = "Валютный", Target = 30m, Color = "#269B78" },
            new { Name = "Золото", Target = 20m, Color = "#C49A35" }
        };

        var values = definitions.Select(d =>
        {
            decimal value = Data.Investments
                .Where(i => i.StrategyPillar == d.Name)
                .Sum(CurSumOf);

            return new
            {
                d.Name,
                d.Target,
                d.Color,
                Value = value
            };
        }).ToList();

        // Определяем минимальную итоговую стоимость портфеля,
        // при которой ни один столп не окажется выше своей цели.
        decimal requiredTotal = 0m;

        if (total > 0)
        {
            requiredTotal = values.Max(v => v.Value / (v.Target / 100m));
        }

        decimal totalAddition = Math.Max(0m, requiredTotal - total);

        foreach (var v in values)
        {
            decimal percent = total > 0
                ? v.Value / total * 100m
                : 0m;

            decimal targetValue = requiredTotal * v.Target / 100m;

            decimal addition = Math.Max(0m, targetValue - v.Value);

            StrategyPillars.Add(new StrategyPillarVM(
                v.Name,
                v.Value,
                percent,
                v.Target,
                addition,
                v.Color));
        }

        StrategyTotalText = $"Стоимость портфеля: {total:N0} ₽";

        if (total <= 0)
        {
            StrategyRecommendationText =
                "Добавьте активы, чтобы получить рекомендацию по распределению.";
        }
        else if (totalAddition <= 0.01m)
        {
            StrategyRecommendationText =
                "Текущая структура портфеля соответствует целевым пропорциям.";
        }
        else
        {
            StrategyRecommendationText =
                $"Для достижения пропорции 50/30/20 необходимо пополнить портфель на {totalAddition:N0} ₽.";
        }

        N(nameof(StrategyPillars));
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

    public List<string> StrategyPillarOptions { get; } =
        new() { "Рублёвый", "Валютный", "Золото" };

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

            if (!Model.StrategyPillarManuallySet)
                Model.StrategyPillar =
                    InvestmentsVM.DetectStrategyPillar(Model);

            Parent.Save();

            N();
            N(nameof(IsFund));
            N(nameof(FundDirection));
            N(nameof(StrategyPillar));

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

            if (!Model.StrategyPillarManuallySet)
            {
                Model.StrategyPillar =
                    InvestmentsVM.DetectStrategyPillar(Model);

                N(nameof(StrategyPillar));
            }

            Parent.Save();
            N();
            Parent.RebuildAll();
        }
    }

    public string StrategyPillar
    {
        get => Model.StrategyPillar;
        set
        {
            if (Model.StrategyPillar == value)
                return;

            Model.StrategyPillar = value;
            Model.StrategyPillarManuallySet = true;

            Parent.Save();
            N();
            Parent.RebuildAll();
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
        N(nameof(StrategyPillar));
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

public class StrategyPillarVM
{
    public string Name { get; }
    public string ValueText { get; }
    public string PercentText { get; }
    public string TargetText { get; }
    public string AdditionText { get; }
    public string RecommendationText { get; }

    public double Percent { get; }
    public IBrush Brush { get; }

    public StrategyPillarVM(
        string name,
        decimal value,
        decimal percent,
        decimal target,
        decimal addition,
        string color)
    {
        Name = name;
        ValueText = $"{value:N0} ₽";
        PercentText = $"{percent.ToString("N1", Ru)} %";
        TargetText = $"Цель: {target:N0} %";
        AdditionText = $"{addition:N0} ₽";
        RecommendationText = addition > 0
            ? $"Пополнить на {addition:N0} ₽"
            : "Пополнение не требуется";

        Percent = (double)Math.Clamp(percent, 0m, 100m);
        Brush = new SolidColorBrush(Color.Parse(color));
    }

    private static readonly CultureInfo Ru =
        CultureInfo.GetCultureInfo("ru-RU");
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
