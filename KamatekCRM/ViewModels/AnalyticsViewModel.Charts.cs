using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;
using KamatekCrm.ApplicationCore.DTOs.Analytics;
using KamatekCrm.Services;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using SkiaSharp;

namespace KamatekCrm.ViewModels
{
    /// <summary>
    /// Tema-duyarlı LiveChartsCore seri/eksen üreticisi (AN1B).
    /// Sabit SKColors.Black / LightGray yerine aktif ThemeService fırçalarından renk okur.
    /// </summary>
    // @anchor: analytics-vm-theme-aware-charts
    public partial class AnalyticsViewModel
    {
        private AnalyticsWorkspaceDto? _lastWorkspace;

        private static SKColor ResolveSkColor(string resourceKey, SKColor fallback)
        {
            var brush = ThemeService.ResolveBrush(resourceKey);
            if (brush is SolidColorBrush scb)
            {
                var c = scb.Color;
                return new SKColor(c.R, c.G, c.B, c.A);
            }

            if (brush is GradientBrush gb && gb.GradientStops.Count > 0)
            {
                var c = gb.GradientStops[0].Color;
                return new SKColor(c.R, c.G, c.B, c.A);
            }

            return fallback;
        }

        private void OnThemeChangedForCharts(object? sender, string themeName)
        {
            if (_disposed || _lastWorkspace is null) return;
            RebuildCharts(_lastWorkspace);
        }

        private void RebuildCharts(AnalyticsWorkspaceDto data)
        {
            var textPrimary = ResolveSkColor("TextPrimaryBrush", new SKColor(30, 41, 59));
            var textSecondary = ResolveSkColor("TextSecondaryBrush", new SKColor(100, 116, 139));
            var separator = ResolveSkColor("BorderSubtleBrush", new SKColor(148, 163, 184, 70));
            var primary = ResolveSkColor("ThemePrimary", new SKColor(37, 99, 235));
            var success = ResolveSkColor("ThemeSuccess", new SKColor(22, 163, 74));
            var warning = ResolveSkColor("ThemeWarning", new SKColor(217, 119, 6));

            var legendPaint = new SolidColorPaint(textSecondary);
            LegendTextPaint = legendPaint;

            // 1. Arıza Kategorisi Dağılımı (Donut)
            var palette = new[]
            {
                primary,
                success,
                warning,
                primary.WithAlpha(190),
                success.WithAlpha(190),
                warning.WithAlpha(190),
                textSecondary
            };

            if (data.JobCategoryBreakdown.Count > 0)
            {
                JobDistributionSeries = data.JobCategoryBreakdown
                    .Select((x, idx) => new PieSeries<int>
                    {
                        Values = new[] { x.Count },
                        Name = x.Label,
                        InnerRadius = 48,
                        Fill = new SolidColorPaint(palette[idx % palette.Length]),
                        DataLabelsPaint = new SolidColorPaint(textPrimary),
                        DataLabelsPosition = LiveChartsCore.Measure.PolarLabelsPosition.Middle,
                        DataLabelsSize = 11,
                        DataLabelsFormatter = p => $"{p.Coordinate.PrimaryValue:N0}"
                    })
                    .ToArray();
            }
            else
            {
                JobDistributionSeries = new ISeries[]
                {
                    new PieSeries<int>
                    {
                        Values = new[] { 1 },
                        Name = "Veri Yok",
                        InnerRadius = 48,
                        Fill = new SolidColorPaint(separator.WithAlpha(120)),
                        DataLabelsPaint = new SolidColorPaint(textSecondary),
                        DataLabelsFormatter = _ => "0"
                    }
                };
            }

            // 2. Teknisyen Performansı (Column)
            if (data.TopTechnicians.Count > 0)
            {
                TechPerformanceSeries = new ISeries[]
                {
                    new ColumnSeries<int>
                    {
                        Values = data.TopTechnicians.Select(x => x.Count).ToArray(),
                        Name = "Tamamlanan İş",
                        Fill = new SolidColorPaint(success),
                        MaxBarWidth = 34
                    }
                };

                TechXAxes = new Axis[]
                {
                    new Axis
                    {
                        Labels = data.TopTechnicians.Select(x => x.Label).ToList(),
                        LabelsPaint = new SolidColorPaint(textSecondary),
                        TextSize = 11,
                        SeparatorsPaint = null
                    }
                };
            }
            else
            {
                TechPerformanceSeries = Array.Empty<ISeries>();
                TechXAxes = new Axis[]
                {
                    new Axis
                    {
                        Labels = Array.Empty<string>(),
                        LabelsPaint = new SolidColorPaint(textSecondary)
                    }
                };
            }

            TechYAxes = new Axis[]
            {
                new Axis
                {
                    MinLimit = 0,
                    MinStep = 1,
                    LabelsPaint = new SolidColorPaint(textSecondary),
                    SeparatorsPaint = new SolidColorPaint(separator) { StrokeThickness = 1 },
                    TextSize = 11
                }
            };

            // 3. Son 6 Ay Tamamlanan Servis Trendi (Line — UI etiketi ile birebir uyumlu)
            TrendSeries = new ISeries[]
            {
                new LineSeries<decimal>
                {
                    Values = data.CompletedJobsTrend.Select(x => x.Value).ToArray(),
                    Name = "Tamamlanan İş",
                    Fill = new SolidColorPaint(warning.WithAlpha(55)),
                    Stroke = new SolidColorPaint(warning) { StrokeThickness = 2.5f },
                    GeometrySize = 7,
                    GeometryStroke = new SolidColorPaint(warning) { StrokeThickness = 2 },
                    GeometryFill = new SolidColorPaint(ResolveSkColor("CardBackgroundFillColorDefaultBrush", primary)),
                    LineSmoothness = 0.65
                }
            };

            TrendXAxes = new Axis[]
            {
                new Axis
                {
                    Labels = data.CompletedJobsTrend.Select(x => x.Label).ToArray(),
                    LabelsPaint = new SolidColorPaint(textSecondary),
                    TextSize = 11,
                    SeparatorsPaint = null
                }
            };

            TrendYAxes = new Axis[]
            {
                new Axis
                {
                    MinLimit = 0,
                    MinStep = 1,
                    LabelsPaint = new SolidColorPaint(textSecondary),
                    SeparatorsPaint = new SolidColorPaint(separator) { StrokeThickness = 1 },
                    TextSize = 11
                }
            };

            // 4. Son 6 Ay Net Satış Trendi (Line)
            SalesTrendSeries = new ISeries[]
            {
                new LineSeries<decimal>
                {
                    Values = data.NetSalesTrend.Select(x => x.Value).ToArray(),
                    Name = "Net Satış (₺)",
                    Fill = new SolidColorPaint(primary.WithAlpha(50)),
                    Stroke = new SolidColorPaint(primary) { StrokeThickness = 2.5f },
                    GeometrySize = 7,
                    GeometryStroke = new SolidColorPaint(primary) { StrokeThickness = 2 },
                    GeometryFill = new SolidColorPaint(ResolveSkColor("CardBackgroundFillColorDefaultBrush", primary)),
                    LineSmoothness = 0.65
                }
            };

            SalesTrendXAxes = new Axis[]
            {
                new Axis
                {
                    Labels = data.NetSalesTrend.Select(x => x.Label).ToArray(),
                    LabelsPaint = new SolidColorPaint(textSecondary),
                    TextSize = 11,
                    SeparatorsPaint = null
                }
            };

            SalesTrendYAxes = new Axis[]
            {
                new Axis
                {
                    MinLimit = 0,
                    LabelsPaint = new SolidColorPaint(textSecondary),
                    SeparatorsPaint = new SolidColorPaint(separator) { StrokeThickness = 1 },
                    TextSize = 11,
                    Labeler = v => v >= 1000 ? $"{v / 1000:N0}k" : $"{v:N0}"
                }
            };
        }
    }
}
