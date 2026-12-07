
using System;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;

namespace BudgetApp;

public partial class InvestmentWindow : Window
{
    private InvestmentsVM? _vm;

    public InvestmentWindow()
    {
        InitializeComponent();

        DataContextChanged += OnDataContextChanged;

        DetachedFromVisualTree += (_, _) =>
        {
            if (_vm != null)
                _vm.PropertyChanged -= OnVmChanged;
        };
    }

    public InvestmentWindow(InvestmentsVM vm) : this()
    {
        DataContext = vm;
    }

    private void InitializeComponent() =>
        AvaloniaXamlLoader.Load(this);

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_vm != null)
            _vm.PropertyChanged -= OnVmChanged;

        _vm = DataContext as InvestmentsVM;

        if (_vm != null)
        {
            _vm.PropertyChanged += OnVmChanged;
            Draw();
        }
    }

    private void OnVmChanged(
        object? sender,
        PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(InvestmentsVM.Slices))
            Draw();
    }

    // Отрисовка круговой диаграммы.
    private void Draw()
    {
        var canvas = this.FindControl<Canvas>("PieCanvas");
        var vm = _vm;

        if (canvas is null || vm is null)
            return;

        canvas.Children.Clear();

        var slices = vm.Slices;

        double total = 0;

        foreach (var s in slices)
            total += s.Fraction;

        if (total <= 0)
            return;

        const double cx = 120;
        const double cy = 120;
        const double r = 108;

        double a0 = -90.0;

        foreach (var s in slices)
        {
            // Нулевые группы остаются в легенде,
            // но не рисуются на диаграмме.
            if (s.Fraction <= 0)
                continue;

            double share = s.Fraction / total;
            double sweep = share * 360.0;
            double a1 = a0 + sweep;

            if (sweep >= 359.999)
            {
                var full = new Ellipse
                {
                    Width = 2 * r,
                    Height = 2 * r,
                    Fill = s.Brush
                };

                Canvas.SetLeft(full, cx - r);
                Canvas.SetTop(full, cy - r);

                canvas.Children.Add(full);
            }
            else
            {
                var p1 = Pt(cx, cy, r, a0);
                var p2 = Pt(cx, cy, r, a1);

                var pathData = FormattableString.Invariant($"M {cx} {cy} L {p1.X} {p1.Y} A {r} {r} 0 {(sweep > 180 ? 1 : 0)} 1 {p2.X} {p2.Y} Z");

                var geo = Geometry.Parse(pathData);

                canvas.Children.Add(
                    new Path
                    {
                        Data = geo,
                        Fill = s.Brush
                    });
            }

            a0 = a1;
        }
    }

    private static Point Pt(
        double cx,
        double cy,
        double r,
        double angleDeg)
    {
        var a = angleDeg * Math.PI / 180.0;

        return new Point(
            cx + r * Math.Cos(a),
            cy + r * Math.Sin(a));
    }

    // Обработчики кнопок.

    private async void OnFind(
        object? sender,
        RoutedEventArgs e)
    {
        if (_vm != null)
            await _vm.FindAsync();
    }

    private async void OnRefreshPrices(
        object? sender,
        RoutedEventArgs e)
    {
        if (_vm != null)
            await _vm.RefreshPricesAsync();
    }

    private void OnRemoveAsset(
        object? sender,
        RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is InvRowVM row)
            _vm?.Remove(row);
    }
}
