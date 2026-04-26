using Microsoft.Win32;
using OxyPlot;
using OxyPlot.Axes;
using OxyPlot.Series;
using OxyPlot.Wpf;
using PcMonitor.Hardware;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace PcMonitor
{
    public partial class MainWindow : Window
    {
        private struct AnimatedSample
        {
            public double ElapsedSeconds;
            public double? TempRaw;
            public double? TempEma;
            public double FreqRaw;
            public double? FreqEma;
            public double? LoadRaw;
            public double? LoadEma;
            public double? PowerRaw;
            public double? PowerEma;
        }

        private readonly HardwareReader _hardware;
        private readonly DispatcherTimer _sampleTimer;
        private readonly DispatcherTimer _animationTimer;
        private readonly Stopwatch _sessionElapsed = new Stopwatch();

        private DateTime _sessionWallClockStart;

        private LineSeries _tempRaw, _tempEma, _tempRawTail, _tempEmaTail;
        private LineSeries _freqRaw, _freqEma, _freqRawTail, _freqEmaTail;
        private LineSeries _loadRaw, _loadEma, _loadRawTail, _loadEmaTail;
        private LineSeries _powerRaw, _powerEma, _powerRawTail, _powerEmaTail;

        private double? _emaTemp, _emaFreq, _emaLoad, _emaPower;

        private const double EmaAlpha = 0.35;
        private const double LoadAlpha = 0.25;
        private const int SampleIntervalMs = 250;
        private const int AnimationIntervalMs = 33;
        private const int SeriesPointLimit = 300;

        private double _maxTempSeen = double.MinValue;

        private bool _hasCommittedSample;
        private bool _transitionActive;

        private AnimatedSample _committedSample;
        private AnimatedSample _displaySample;
        private AnimatedSample _transitionTarget;
        private TimeSpan _transitionStartedAt;
        private TimeSpan _transitionDuration = TimeSpan.FromMilliseconds(SampleIntervalMs);
        private double _lastSensorValueUpdateSeconds;

        private readonly List<(double elapsed, double temp, double freq, double load, double power)> _log =
            new List<(double, double, double, double, double)>();

        public MainWindow()
        {
            InitializeComponent();

            _hardware = new HardwareReader();

            SetupTemperaturePlot();
            SetupFrequencyPlot();
            SetupLoadPlot();
            SetupPowerPlot();

            StartNewSession();
            RefreshHeader(_sessionElapsed.Elapsed.TotalSeconds);

            _sampleTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(SampleIntervalMs)
            };
            _sampleTimer.Tick += SampleTimer_Tick;

            _animationTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(AnimationIntervalMs)
            };
            _animationTimer.Tick += AnimationTimer_Tick;

            CaptureSample();
            _sampleTimer.Start();
            _animationTimer.Start();

            Closing += OnWindowClosing;
        }

        private void SetupTemperaturePlot()
        {
            var model = CreateBaseModel("\u00B0C", 0, 100);
            _tempRaw = CreateRawSeries();
            _tempEma = CreateEmaSeries(OxyColors.Red, 2);
            _tempRawTail = CreateRawSeries();
            _tempEmaTail = CreateEmaSeries(OxyColors.Red, 2);
            model.Series.Add(_tempRaw);
            model.Series.Add(_tempEma);
            model.Series.Add(_tempRawTail);
            model.Series.Add(_tempEmaTail);
            TempPlot.Model = model;
        }

        private void SetupFrequencyPlot()
        {
            var model = CreateBaseModel("MHz", null, null);
            _freqRaw = CreateRawSeries();
            _freqEma = CreateEmaSeries(OxyColors.DarkBlue, 2.5);
            _freqRawTail = CreateRawSeries();
            _freqEmaTail = CreateEmaSeries(OxyColors.DarkBlue, 2.5);
            model.Series.Add(_freqRaw);
            model.Series.Add(_freqEma);
            model.Series.Add(_freqRawTail);
            model.Series.Add(_freqEmaTail);
            FreqPlot.Model = model;
        }

        private void SetupLoadPlot()
        {
            var model = CreateBaseModel("%", 0, 100);
            _loadRaw = CreateRawSeries();
            _loadEma = CreateEmaSeries(OxyColors.OrangeRed, 2);
            _loadRawTail = CreateRawSeries();
            _loadEmaTail = CreateEmaSeries(OxyColors.OrangeRed, 2);
            model.Series.Add(_loadRaw);
            model.Series.Add(_loadEma);
            model.Series.Add(_loadRawTail);
            model.Series.Add(_loadEmaTail);
            LoadPlot.Model = model;
        }

        private void SetupPowerPlot()
        {
            var model = CreateBaseModel("W", null, null);
            _powerRaw = CreateRawSeries();
            _powerEma = CreateEmaSeries(OxyColors.DarkGreen, 2);
            _powerRawTail = CreateRawSeries();
            _powerEmaTail = CreateEmaSeries(OxyColors.DarkGreen, 2);
            model.Series.Add(_powerRaw);
            model.Series.Add(_powerEma);
            model.Series.Add(_powerRawTail);
            model.Series.Add(_powerEmaTail);
            PowerPlot.Model = model;
        }

        private PlotModel CreateBaseModel(string yTitle, double? min, double? max)
        {
            var model = new PlotModel
            {
                PlotMargins = new OxyThickness(40, 3, 8, 20),
                IsLegendVisible = false
            };

            var yAxis = new LinearAxis
            {
                Position = AxisPosition.Left,
                Title = yTitle,
                IsZoomEnabled = false,
                IsPanEnabled = false
            };

            if (min.HasValue)
                yAxis.Minimum = min.Value;

            if (max.HasValue)
                yAxis.Maximum = max.Value;

            var xAxis = new LinearAxis
            {
                Position = AxisPosition.Bottom,
                IsZoomEnabled = false,
                IsPanEnabled = false
            };

            model.Axes.Add(yAxis);
            model.Axes.Add(xAxis);
            return model;
        }

        private static LineSeries CreateRawSeries()
        {
            return new LineSeries
            {
                Color = OxyColors.DarkGray,
                StrokeThickness = 1,
                BrokenLineStyle = LineStyle.None
            };
        }

        private static LineSeries CreateEmaSeries(OxyColor color, double thickness)
        {
            return new LineSeries
            {
                Color = color,
                StrokeThickness = thickness,
                BrokenLineStyle = LineStyle.None,
                InterpolationAlgorithm = InterpolationAlgorithms.CanonicalSpline
            };
        }

        private void SampleTimer_Tick(object sender, EventArgs e)
        {
            CaptureSample();
        }

        private void AnimationTimer_Tick(object sender, EventArgs e)
        {
            if (_transitionActive)
            {
                double durationSeconds = Math.Max(0.001, _transitionDuration.TotalSeconds);
                double progress = (_sessionElapsed.Elapsed - _transitionStartedAt).TotalSeconds / durationSeconds;

                if (progress >= 1)
                {
                    CommitTransition();
                }
                else
                {
                    _displaySample = InterpolateSample(_committedSample, _transitionTarget, EaseInOut(progress));
                    UpdateAnimatedTail(_committedSample, _displaySample);
                    InvalidatePlots(true);
                }
            }

            RefreshHeader(_sessionElapsed.Elapsed.TotalSeconds);
        }

        private void CaptureSample()
        {
            _hardware.Refresh();

            double elapsedSeconds = _sessionElapsed.Elapsed.TotalSeconds;

            var temp = _hardware.GetCpuTemperature();
            float freq = _hardware.GetCpuAverageFrequency();
            var load = _hardware.GetCpuUsage();
            var power = _hardware.GetCpuPackagePower();

            UpdateEma(temp, freq, load, power);

            var sample = new AnimatedSample
            {
                ElapsedSeconds = elapsedSeconds,
                TempRaw = temp,
                TempEma = GetDisplayedValue(temp, _emaTemp),
                FreqRaw = freq,
                FreqEma = _emaFreq,
                LoadRaw = load,
                LoadEma = GetDisplayedValue(load, _emaLoad),
                PowerRaw = power,
                PowerEma = GetDisplayedValue(power, _emaPower)
            };

            _log.Add((elapsedSeconds, temp ?? double.NaN, freq, load ?? double.NaN, power ?? double.NaN));

            if (!_hasCommittedSample)
            {
                _committedSample = sample;
                _displaySample = sample;
                _hasCommittedSample = true;
                _lastSensorValueUpdateSeconds = elapsedSeconds;
                AppendSeriesPoint(sample);
                TrimAllSeries();
                RefreshHeader(elapsedSeconds);
                InvalidatePlots(true);
                return;
            }

            bool sensorValuesChanged = HaveSensorValuesChanged(
                _transitionActive ? _transitionTarget : _committedSample,
                sample);

            if (_transitionActive)
            {
                if (!sensorValuesChanged)
                {
                    _transitionTarget = sample;
                    return;
                }

                CommitTransition();
            }

            double transitionSeconds = sensorValuesChanged
                ? elapsedSeconds - _lastSensorValueUpdateSeconds
                : elapsedSeconds - _committedSample.ElapsedSeconds;

            if (sensorValuesChanged)
                _lastSensorValueUpdateSeconds = elapsedSeconds;

            BeginTransition(sample, TimeSpan.FromSeconds(Math.Max(0.001, transitionSeconds)));
        }

        private void BeginTransition(AnimatedSample nextSample, TimeSpan duration)
        {
            _transitionTarget = nextSample;
            _transitionStartedAt = _sessionElapsed.Elapsed;
            _transitionDuration = duration;
            _displaySample = _committedSample;
            _transitionActive = true;

            UpdateAnimatedTail(_committedSample, _displaySample);
            InvalidatePlots(true);
        }

        private void CommitTransition()
        {
            if (!_transitionActive)
                return;

            _displaySample = _transitionTarget;
            AppendSeriesPoint(_transitionTarget);
            TrimAllSeries();
            ClearAnimatedTail();
            _committedSample = _transitionTarget;
            _transitionActive = false;
            InvalidatePlots(true);
        }

        private void UpdateEma(float? temp, float freq, float? load, float? power)
        {
            if (temp != null)
            {
                _emaTemp = Blend(_emaTemp, temp.Value, EmaAlpha);
                _maxTempSeen = Math.Max(_maxTempSeen, temp.Value);
            }

            _emaFreq = Blend(_emaFreq, freq, EmaAlpha);

            if (load != null)
                _emaLoad = Blend(_emaLoad, load.Value, LoadAlpha);

            if (power != null)
                _emaPower = Blend(_emaPower, power.Value, EmaAlpha);
        }

        private static double Blend(double? previousValue, double currentValue, double alpha)
        {
            return previousValue == null
                ? currentValue
                : alpha * currentValue + ((1 - alpha) * previousValue.Value);
        }

        private void RefreshHeader(double elapsedSeconds)
        {
            if (_hasCommittedSample)
            {
                TempValueText.Text = FormatValue(_displaySample.TempEma, "F1", "\u00B0C");
                FreqValueText.Text = FormatValue(_displaySample.FreqEma, "F0", "MHz");
                LoadValueText.Text = FormatValue(_displaySample.LoadEma, "F0", "%");
                PowerValueText.Text = FormatValue(_displaySample.PowerEma, "F1", "W");
            }
            else
            {
                TempValueText.Text = "-";
                FreqValueText.Text = "-";
                LoadValueText.Text = "-";
                PowerValueText.Text = "-";
            }

            string maxTempText = _maxTempSeen > double.MinValue
                ? string.Format(CultureInfo.InvariantCulture, "{0:F1} {1}", _maxTempSeen, "\u00B0C")
                : "-";

            CpuMetaText.Text = string.Format(
                CultureInfo.InvariantCulture,
                "Session: {0}   |   Max temp: {1}",
                FormatElapsed(elapsedSeconds),
                maxTempText);
        }

        private static string FormatValue(double? value, string numberFormat, string suffix)
        {
            return value != null
                ? string.Format(CultureInfo.InvariantCulture, "{0:" + numberFormat + "} {1}", value.Value, suffix)
                : "-";
        }

        private static string FormatElapsed(double elapsedSeconds)
        {
            var elapsed = TimeSpan.FromSeconds(elapsedSeconds);
            return elapsed.TotalHours >= 1
                ? elapsed.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture)
                : elapsed.ToString(@"mm\:ss", CultureInfo.InvariantCulture);
        }

        private static double? GetDisplayedValue(float? rawValue, double? smoothedValue)
        {
            return rawValue != null
                ? smoothedValue
                : null;
        }

        private static bool HaveSensorValuesChanged(AnimatedSample previous, AnimatedSample current)
        {
            return !NullableEquals(previous.TempRaw, current.TempRaw)
                || !DoubleEquals(previous.FreqRaw, current.FreqRaw)
                || !NullableEquals(previous.LoadRaw, current.LoadRaw)
                || !NullableEquals(previous.PowerRaw, current.PowerRaw);
        }

        private static bool NullableEquals(double? left, double? right)
        {
            if (left == null || right == null)
                return left == right;

            return DoubleEquals(left.Value, right.Value);
        }

        private static bool DoubleEquals(double left, double right)
        {
            return Math.Abs(left - right) < 0.0001;
        }

        private void AppendSeriesPoint(AnimatedSample sample)
        {
            _tempRaw.Points.Add(CreatePoint(sample.ElapsedSeconds, sample.TempRaw));
            _tempEma.Points.Add(CreatePoint(sample.ElapsedSeconds, sample.TempEma));

            _freqRaw.Points.Add(new DataPoint(sample.ElapsedSeconds, sample.FreqRaw));
            _freqEma.Points.Add(CreatePoint(sample.ElapsedSeconds, sample.FreqEma));

            _loadRaw.Points.Add(CreatePoint(sample.ElapsedSeconds, sample.LoadRaw));
            _loadEma.Points.Add(CreatePoint(sample.ElapsedSeconds, sample.LoadEma));

            _powerRaw.Points.Add(CreatePoint(sample.ElapsedSeconds, sample.PowerRaw));
            _powerEma.Points.Add(CreatePoint(sample.ElapsedSeconds, sample.PowerEma));
        }

        private void UpdateAnimatedTail(AnimatedSample from, AnimatedSample to)
        {
            SetAnimatedSegment(_tempRawTail, from.ElapsedSeconds, from.TempRaw, to.ElapsedSeconds, to.TempRaw);
            SetAnimatedSegment(_tempEmaTail, from.ElapsedSeconds, from.TempEma, to.ElapsedSeconds, to.TempEma);

            SetAnimatedSegment(_freqRawTail, from.ElapsedSeconds, from.FreqRaw, to.ElapsedSeconds, to.FreqRaw);
            SetAnimatedSegment(_freqEmaTail, from.ElapsedSeconds, from.FreqEma, to.ElapsedSeconds, to.FreqEma);

            SetAnimatedSegment(_loadRawTail, from.ElapsedSeconds, from.LoadRaw, to.ElapsedSeconds, to.LoadRaw);
            SetAnimatedSegment(_loadEmaTail, from.ElapsedSeconds, from.LoadEma, to.ElapsedSeconds, to.LoadEma);

            SetAnimatedSegment(_powerRawTail, from.ElapsedSeconds, from.PowerRaw, to.ElapsedSeconds, to.PowerRaw);
            SetAnimatedSegment(_powerEmaTail, from.ElapsedSeconds, from.PowerEma, to.ElapsedSeconds, to.PowerEma);
        }

        private void ClearAnimatedTail()
        {
            _tempRawTail.Points.Clear();
            _tempEmaTail.Points.Clear();
            _freqRawTail.Points.Clear();
            _freqEmaTail.Points.Clear();
            _loadRawTail.Points.Clear();
            _loadEmaTail.Points.Clear();
            _powerRawTail.Points.Clear();
            _powerEmaTail.Points.Clear();
        }

        private static void SetAnimatedSegment(LineSeries series, double fromX, double? fromY, double toX, double? toY)
        {
            series.Points.Clear();
            series.Points.Add(CreatePoint(fromX, fromY));
            series.Points.Add(CreatePoint(toX, toY));
        }

        private static void SetAnimatedSegment(LineSeries series, double fromX, double fromY, double toX, double toY)
        {
            series.Points.Clear();
            series.Points.Add(new DataPoint(fromX, fromY));
            series.Points.Add(new DataPoint(toX, toY));
        }

        private static DataPoint CreatePoint(double elapsedSeconds, double? value)
        {
            return value != null
                ? new DataPoint(elapsedSeconds, value.Value)
                : DataPoint.Undefined;
        }

        private static double EaseInOut(double progress)
        {
            double clamped = Math.Max(0, Math.Min(1, progress));
            return clamped * clamped * (3 - (2 * clamped));
        }

        private static AnimatedSample InterpolateSample(AnimatedSample from, AnimatedSample to, double progress)
        {
            return new AnimatedSample
            {
                ElapsedSeconds = Lerp(from.ElapsedSeconds, to.ElapsedSeconds, progress),
                TempRaw = LerpNullable(from.TempRaw, to.TempRaw, progress),
                TempEma = LerpNullable(from.TempEma, to.TempEma, progress),
                FreqRaw = Lerp(from.FreqRaw, to.FreqRaw, progress),
                FreqEma = LerpNullable(from.FreqEma, to.FreqEma, progress),
                LoadRaw = LerpNullable(from.LoadRaw, to.LoadRaw, progress),
                LoadEma = LerpNullable(from.LoadEma, to.LoadEma, progress),
                PowerRaw = LerpNullable(from.PowerRaw, to.PowerRaw, progress),
                PowerEma = LerpNullable(from.PowerEma, to.PowerEma, progress)
            };
        }

        private static double Lerp(double from, double to, double progress)
        {
            return from + ((to - from) * progress);
        }

        private static double? LerpNullable(double? from, double? to, double progress)
        {
            if (from != null && to != null)
                return Lerp(from.Value, to.Value, progress);

            return progress <= 0 ? from : to;
        }

        private void TrimAllSeries()
        {
            TrimSeries(_tempRaw);
            TrimSeries(_tempEma);
            TrimSeries(_freqRaw);
            TrimSeries(_freqEma);
            TrimSeries(_loadRaw);
            TrimSeries(_loadEma);
            TrimSeries(_powerRaw);
            TrimSeries(_powerEma);
        }

        private static void TrimSeries(LineSeries series, int max = SeriesPointLimit)
        {
            int excess = series.Points.Count - max;
            if (excess > 0)
                series.Points.RemoveRange(0, excess);
        }

        private void InvalidatePlots(bool updateData)
        {
            TempPlot.InvalidatePlot(updateData);
            FreqPlot.InvalidatePlot(updateData);
            LoadPlot.InvalidatePlot(updateData);
            PowerPlot.InvalidatePlot(updateData);
        }

        private void Reset_Click(object sender, RoutedEventArgs e)
        {
            ClearPlotSeries();
            ResetPlots();

            _log.Clear();
            _emaTemp = _emaFreq = _emaLoad = _emaPower = null;
            _maxTempSeen = double.MinValue;
            _hasCommittedSample = false;
            _transitionActive = false;

            StartNewSession();
            RefreshHeader(_sessionElapsed.Elapsed.TotalSeconds);
            CaptureSample();
        }

        private async void SaveAll_Click(object sender, RoutedEventArgs e)
        {
            if (_log.Count == 0)
                return;

            var dialog = new SaveFileDialog
            {
                Filter = "CSV (*.csv)|*.csv",
                FileName = "cpu_monitor_log.csv"
            };

            if (dialog.ShowDialog() != true)
                return;

            var rows = _log.ToArray();
            var sessionWallClockStart = _sessionWallClockStart;

            try
            {
                await SaveLogAsync(dialog.FileName, sessionWallClockStart, rows);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    string.Format(
                        CultureInfo.InvariantCulture,
                        "The session data could not be saved.{0}{0}{1}",
                        Environment.NewLine,
                        ex.Message),
                    "Save Failed",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            try
            {
                var snapshot = UiImageExporter.ExportStacked(new FrameworkElement[] { TempCard, FreqCard, LoadCard, PowerCard });
                if (snapshot != null)
                {
                    snapshot.Freeze();
                    await SaveSnapshotAsync(snapshot, Path.ChangeExtension(dialog.FileName, ".png"));
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    string.Format(
                        CultureInfo.InvariantCulture,
                        "CSV saved successfully, but the graph snapshot could not be exported:{0}{0}{1}",
                        Environment.NewLine,
                        ex.Message),
                    "Snapshot Export Failed",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        private static Task SaveSnapshotAsync(BitmapSource bitmap, string pngPath)
        {
            return Task.Run(() =>
            {
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));

                using (var stream = File.Create(pngPath))
                    encoder.Save(stream);
            });
        }

        private static Task SaveLogAsync(
            string csvPath,
            DateTime sessionWallClockStart,
            (double elapsed, double temp, double freq, double load, double power)[] rows)
        {
            return Task.Run(() =>
            {
                using (var writer = new StreamWriter(csvPath, false, new UTF8Encoding(true)))
                {
                    writer.WriteLine("datetime,time_s,temp_c,avg_mhz,load_pct,cpu_pkg_power_w");
                    foreach (var row in rows)
                    {
                        var absoluteTime = sessionWallClockStart.AddSeconds(row.elapsed)
                            .ToString("yyyy-MM-dd HH:mm:ss.f", CultureInfo.InvariantCulture);

                        writer.WriteLine(string.Format(
                            CultureInfo.InvariantCulture,
                            "{0},{1:F1},{2:F1},{3:F0},{4:F0},{5:F2}",
                            absoluteTime,
                            row.elapsed,
                            row.temp,
                            row.freq,
                            row.load,
                            row.power));
                    }
                }
            });
        }

        private void ClearPlotSeries()
        {
            _tempRaw.Points.Clear();
            _tempEma.Points.Clear();
            _tempRawTail.Points.Clear();
            _tempEmaTail.Points.Clear();

            _freqRaw.Points.Clear();
            _freqEma.Points.Clear();
            _freqRawTail.Points.Clear();
            _freqEmaTail.Points.Clear();

            _loadRaw.Points.Clear();
            _loadEma.Points.Clear();
            _loadRawTail.Points.Clear();
            _loadEmaTail.Points.Clear();

            _powerRaw.Points.Clear();
            _powerEma.Points.Clear();
            _powerRawTail.Points.Clear();
            _powerEmaTail.Points.Clear();
        }

        private void ResetPlots()
        {
            ResetPlot(TempPlot);
            ResetPlot(FreqPlot);
            ResetPlot(LoadPlot);
            ResetPlot(PowerPlot);
        }

        private static void ResetPlot(PlotView plotView)
        {
            if (plotView.Model == null)
                return;

            plotView.Model.ResetAllAxes();
            plotView.InvalidatePlot(true);
        }

        private void StartNewSession()
        {
            _sessionWallClockStart = DateTime.Now;
            _sessionElapsed.Restart();
        }

        private void OnWindowClosing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            _sampleTimer.Stop();
            _animationTimer.Stop();
            _hardware.Dispose();
        }
    }
}
